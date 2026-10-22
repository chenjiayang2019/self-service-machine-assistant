using System;
using System.Threading;
using System.Threading.Tasks;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>空闲门控的判定结果</summary>
    public enum IdleGateResult
    {
        /// <summary>当前已空闲，可以执行任务</summary>
        Execute,

        /// <summary>等待期间刚达标：外层应立即重跑一轮（重新拉任务 + 重走守卫），本轮不执行</summary>
        Rerun,

        /// <summary>等待被取消（插件停止 / 程序退出），本轮结束</summary>
        Cancelled
    }

    /// <summary>
    /// 任务服务的公共骨架：检测循环 + 空闲门控。
    ///
    /// 背景：system（系统命令）与 nginx（前端包/配置/进程控制）两个插件的 TaskService
    /// 原本各写了一份**几乎逐行相同**的循环与等待逻辑——检测周期、空闲判定、等待文案、
    /// 等待日志节流、异常退避全各写一份。复制两份的后果是必然漂移：日志节流阈值、
    /// 「空闲刚达标立即重跑一轮」这类关键语义只要有一边漏改，就是现场难查的时序 bug
    /// （表现为「任务一直不执行」或「日志刷屏」）。
    ///
    /// 这里把骨架收进基类，插件只负责「怎么拉任务、怎么执行、怎么报状态」；
    /// 两个插件的私有配置各读各的，通过抽象成员暴露给基类。
    ///
    /// 注意：本类**不是**「空闲达标后主动触发执行」的边沿触发模型。
    /// 那种模型会漏掉「机器一直空闲、任务在空闲期间才下发」的场景（永远等不到新的达标瞬间），
    /// 因此判定仍然必须是「每次检查都看当前是否空闲」的电平语义。
    /// </summary>
    public abstract class IdleGatedTaskService
    {
        // ---------- 由插件实现的部分 ----------

        /// <summary>检测周期（秒）</summary>
        protected abstract int CheckIntervalSec { get; }

        /// <summary>是否启用。关闭时循环照跑，只是不拉任务（便于运行时热开启）</summary>
        protected abstract bool Enabled { get; }

        /// <summary>日志前缀，如 [SystemTaskService]</summary>
        protected abstract string LogPrefix { get; }

        /// <summary>每轮重新读取私有配置（改 config.json 即生效，不用重启）</summary>
        protected abstract void ReloadConfig();

        /// <summary>
        /// 检查并处理一轮任务。
        /// 返回 true 表示「空闲刚达标，应立刻再跑一轮」（本轮不要执行任务）。
        /// </summary>
        protected abstract Task<bool> CheckAndProcessAsync(CancellationToken token);

        /// <summary>更新对外状态（阶段 / 文案 / 当前任务）</summary>
        protected abstract void SetState(string phase, string message = null, string taskId = null);

        /// <summary>普通日志</summary>
        protected abstract void LogInfo(string message);

        /// <summary>错误日志</summary>
        protected abstract void LogError(string message, Exception ex);

        /// <summary>首轮做的事：system 补报上次中断命令的结果，nginx 首次拉起服务</summary>
        protected virtual Task OnFirstLoopAsync(CancellationToken token) => Task.CompletedTask;

        /// <summary>循环异常后的退避间隔（毫秒）</summary>
        protected virtual int ErrorBackoffMs => 10_000;

        /// <summary>空闲判定的本地轮询间隔（毫秒），测试可调小</summary>
        protected virtual int IdlePollMs => IdleWait.DefaultPollMs;

        // ---------- 空闲门控的依赖（由插件在构造函数里注入） ----------

        private Func<bool> _isIdle;
        private Func<int> _elapsedMinutes;
        private Func<int> _idleThresholdMinutes;
        private Action<string, string> _setWaitingState;
        private Action<string> _logInfo;

        // 等待空闲日志的节流状态（仅循环线程访问，无需加锁）
        private DateTime _lastWaitLogAt = DateTime.MinValue;
        private string _lastWaitLogTaskId;

        /// <summary>
        /// 注入空闲门控依赖。**必须在插件构造函数里调用**（基类构造函数不能引用 this，
        /// 只能用 lambda 的话编译不过）。
        /// </summary>
        protected void InitIdleGate(
            Func<bool> isIdle,
            Func<int> elapsedMinutes,
            Func<int> idleThresholdMinutes,
            Action<string, string> setWaitingState,
            Action<string> logInfo)
        {
            _isIdle = isIdle ?? throw new ArgumentNullException(nameof(isIdle));
            _elapsedMinutes = elapsedMinutes ?? throw new ArgumentNullException(nameof(elapsedMinutes));
            _idleThresholdMinutes = idleThresholdMinutes ?? throw new ArgumentNullException(nameof(idleThresholdMinutes));
            _setWaitingState = setWaitingState ?? throw new ArgumentNullException(nameof(setWaitingState));
            _logInfo = logInfo ?? throw new ArgumentNullException(nameof(logInfo));
        }

        /// <summary>
        /// 主循环：每轮重新读配置 → 检查处理 → 等待。
        /// 「空闲刚达标」时不等一个完整周期，立刻再来一轮（重新拉任务 + 重走守卫）。
        /// </summary>
        protected async Task RunLoopAsync(CancellationToken token)
        {
            var firstLoop = true;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 每轮重新读取私有配置：settings.html / config.json 保存后无需重启即可生效
                    ReloadConfig();

                    if (firstLoop)
                    {
                        firstLoop = false;
                        await OnFirstLoopAsync(token);
                    }

                    var rerunNow = false;
                    if (Enabled)
                    {
                        rerunNow = await CheckAndProcessAsync(token);
                    }
                    else
                    {
                        SetState("idle", "插件未启用");
                    }

                    // 空闲刚达标时立即重跑一轮（重新拉任务并走完整校验），不再多等一个检测周期
                    var intervalMs = rerunNow ? 0 : Math.Max(5, CheckIntervalSec) * 1000;
                    await Task.Delay(intervalMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogError($"{LogPrefix} 循环异常", ex);
                    SetState("idle", $"循环异常：{ex.Message}");
                    try { await Task.Delay(ErrorBackoffMs, token); } catch { }
                }
            }
        }

        /// <summary>
        /// 空闲门控：已空闲就放行执行；不空闲则等待，达标后交给外层「立即重跑一轮」。
        ///
        /// 等待期间每 <see cref="IdleWait.DefaultPollMs"/> 毫秒查一次（纯本地判定、不发请求），
        /// 状态文案按 30 秒节奏刷新，否则页面上的「已空闲 X 分钟」会停在进入等待那一刻。
        /// </summary>
        protected async Task<IdleGateResult> GateOnIdleAsync(string taskId, CancellationToken token)
        {
            if (_isIdle == null) throw new InvalidOperationException("未调用 InitIdleGate，空闲门控不可用");
            if (_isIdle()) return IdleGateResult.Execute;

            _setWaitingState(taskId, WaitingMessage(taskId));
            LogWaitingThrottled(taskId);

            var reached = await IdleWait.WaitUntilAsync(
                () => _isIdle(),
                token,
                pollMs: IdlePollMs,
                onProgress: () => _setWaitingState(taskId, WaitingMessage(taskId)));

            return reached ? IdleGateResult.Rerun : IdleGateResult.Cancelled;
        }

        /// <summary>等待期间的对外文案（两个插件口径一致，收到这里）</summary>
        private string WaitingMessage(string taskId) =>
            $"存在待执行任务 {taskId}，等待自助机空闲（已空闲 {_elapsedMinutes()} 分钟）";

        /// <summary>
        /// 等待空闲的日志节流：同一任务只在首次进入等待时、以及其后每 5 分钟打一条。
        /// 原先是每个检测周期（30 秒）一条，无人值守一晚能刷出上千行，把真正有用的信息埋掉。
        /// </summary>
        private void LogWaitingThrottled(string taskId)
        {
            var now = DateTime.Now;
            if (string.Equals(_lastWaitLogTaskId, taskId, StringComparison.Ordinal)
                && (now - _lastWaitLogAt).TotalMinutes < 5)
            {
                return;
            }

            _lastWaitLogTaskId = taskId;
            _lastWaitLogAt = now;
            _logInfo($"{LogPrefix} 任务 {taskId} 等待空闲（当前已空闲 {_elapsedMinutes()} 分钟 < 阈值 {_idleThresholdMinutes()}）");
        }
    }
}
