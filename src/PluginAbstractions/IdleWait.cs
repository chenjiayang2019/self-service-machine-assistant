using System;
using System.Threading;
using System.Threading.Tasks;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 空闲等待：把「等自助机空闲」从「30 秒一轮的检测周期」里拆出来。
    ///
    /// 为什么需要：
    /// 插件原先是「每 30 秒拉一次任务 → 发现有待办任务但机器不空闲 → 记一条日志、等下一个周期」。
    /// 一旦空闲达标的时间点刚好错开那 30 秒的窗口，任务就要再多等一整轮；
    /// 且等待期间每轮都打一条日志，无人值守时能把日志刷满。
    ///
    /// 这里改成**本地短间隔轮询**（默认 2 秒，只调 IPluginContext.IsUserIdle，**不发任何网络请求**），
    /// 达标就立刻返回，由调用方重新走一轮完整检查（重新拉任务、重新校验是否已被取消）。
    ///
    /// 注意：本类**不是**「空闲达标后主动触发执行」的边沿触发模型。
    /// 那种模型会漏掉「机器一直空闲、任务在空闲期间才下发」的场景（永远等不到新的达标瞬间），
    /// 因此判定仍然必须是「每次检查都看当前是否空闲」的电平语义。
    /// </summary>
    public static class IdleWait
    {
        /// <summary>默认本地轮询间隔（毫秒）：够快（体感近乎即时），又不至于空转烧 CPU</summary>
        public const int DefaultPollMs = 2000;

        /// <summary>
        /// 等待到「已空闲超过阈值」为止。
        /// 返回 true 表示已空闲（调用方应立刻重跑一轮检查）；
        /// 返回 false 表示被取消（程序退出/插件停止），调用方应结束本轮。
        /// </summary>
        public static Task<bool> WaitForIdleAsync(
            IPluginContext ctx, int thresholdMinutes, CancellationToken token, int pollMs = DefaultPollMs)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (thresholdMinutes <= 0) return Task.FromResult(true);

            return WaitUntilAsync(() => ctx.IsUserIdle(thresholdMinutes), token, pollMs);
        }

        /// <summary>
        /// 通用条件等待（单独抽出来是为了能单测：不必伪造整个 IPluginContext）。
        /// <paramref name="onProgress"/> 会按 <paramref name="progressMs"/> 的节奏被回调，
        /// 供调用方刷新「已空闲 X 分钟」这类展示文案——否则等待期间状态文本会停在进入等待的那一刻。
        /// </summary>
        public static async Task<bool> WaitUntilAsync(
            Func<bool> condition, CancellationToken token, int pollMs = DefaultPollMs,
            Action onProgress = null, int progressMs = 30_000)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));

            // 先判一次：已经满足条件就不必等第一轮间隔
            if (condition()) return true;

            var delay = Math.Max(200, pollMs);
            var lastProgressMs = Environment.TickCount64;

            while (true)
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }

                if (token.IsCancellationRequested) return false;
                if (condition()) return true;

                if (onProgress != null && Environment.TickCount64 - lastProgressMs >= Math.Max(1000, progressMs))
                {
                    lastProgressMs = Environment.TickCount64;
                    try { onProgress(); }
                    catch { /* 刷新展示文案失败不得影响等待本身 */ }
                }
            }
        }
    }
}
