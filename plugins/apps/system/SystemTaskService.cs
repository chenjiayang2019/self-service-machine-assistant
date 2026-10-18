using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.SysMgr
{
    /// <summary>
    /// 系统命令任务服务（插件侧）：周期性向后台拉取系统命令（restart-program 重启程序 /
    /// reboot 系统重启 / shutdown 关机），仅在自助机「无人使用」（宿主空闲判定）时执行并上报结果。
    /// 拉取模型与远程升级/nginx 一致：终端主动轮询后台 /api/terminal/system/tasks。
    ///
    /// 中断类命令（重启程序/系统重启/关机）会终止当前进程，无法在同一任务内回传最终结果，
    /// 故采用「执行前写 pending.json 并上报 pending，下次启动首轮补报 verify/success」的约定。
    /// </summary>
    public sealed class SystemTaskService : IDisposable
    {
        private const string SystemTasksCheck = "/api/terminal/system/tasks";
        private const string SystemReport = "/api/terminal/system/report";
        private const string PendingFile = "pending.json";

        private const string ActionRestartProgram = "restart-program";
        private const string ActionReboot = "reboot";
        private const string ActionShutdown = "shutdown";

        // 直连控制中心，禁用系统代理（与 StatusReportService 同理：绝对 URI 形式会被部分服务端误判为页面路径）
        private static readonly HttpClient HttpClient = new(PluginTerminalAuth.CreateHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        private readonly SystemConfig _config;
        private readonly IPluginLogger _logger;
        private readonly IPluginContext _ctx;

        private CancellationTokenSource _cts;
        private Task _loop;
        private readonly object _stateLock = new();
        // 执行失败的任务记录：避免因上报失败等导致同一任务被无限重试
        private readonly HashSet<string> _failedTasks = new();
        private string _phase = "idle";
        private string _message = "";
        private string _currentTaskId;
        private string _lastAction = "";

        /// <summary>
        /// 已执行任务的**持久化**记录。系统命令会让进程中断重启，进程内集合醒来就丢；
        /// 若执行结果上报又没到达控制中心，后台会继续下发同一任务 → 终端会反复重启/关机。
        /// 故此记录必须落盘（见 TaskCompletionStore 注释）。
        /// </summary>
        private readonly TaskCompletionStore _completedTasks;

        public SystemTaskService(SystemConfig config, IPluginLogger logger, IPluginContext ctx)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _completedTasks = new TaskCompletionStore(
                Path.Combine(_ctx.PluginDirectory, "completed-tasks.json"));
        }

        public void Start()
        {
            if (_loop != null) return;

            // 循环恒启动：是否拉取任务由 _config.Enabled 门控，便于运行时热开启（修改 config.json 即生效）
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _logger.Info($"[SystemTaskService] 已启动（检测周期={_config.CheckIntervalSec}s，空闲阈值={_config.IdleMinutes}min，启用={_config.Enabled}）");
        }

        public SystemStatusSnapshot GetStatus()
        {
            lock (_stateLock)
            {
                return new SystemStatusSnapshot
                {
                    Enabled = _config.Enabled,
                    Phase = _phase,
                    Message = _message,
                    CurrentTaskId = _currentTaskId,
                    IsIdle = _ctx.IsUserIdle(_config.IdleMinutes),
                    IdleMinutesElapsed = _ctx.IdleMinutesElapsed(),
                    LastAction = _lastAction
                };
            }
        }

        private void SetState(string phase, string message = null, string taskId = null)
        {
            lock (_stateLock)
            {
                _phase = phase;
                if (message != null) _message = message;
                if (taskId != null) _currentTaskId = taskId;
            }
        }

        private void MarkFailed(string taskId)
        {
            lock (_stateLock)
            {
                _failedTasks.Add(taskId);
            }
        }

        private async Task RunLoop(CancellationToken token)
        {
            var firstLoop = true;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 每轮重新读取私有配置：settings.html 保存后无需重启即可生效
                    ReloadConfig();

                    // 首轮先补报上一次中断类命令的执行结果（重启/关机后由本次启动确认）
                    if (firstLoop)
                    {
                        firstLoop = false;
                        ProcessPendingVerification();
                    }

                    if (_config.Enabled)
                    {
                        await CheckAndProcessAsync(token);
                    }
                    else
                    {
                        SetState("idle", "插件未启用");
                    }

                    var intervalMs = Math.Max(5, _config.CheckIntervalSec) * 1000;
                    await Task.Delay(intervalMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("[SystemTaskService] 循环异常", ex);
                    SetState("idle", $"循环异常：{ex.Message}");
                    try { await Task.Delay(10_000, token); } catch { }
                }
            }
        }

        private void ReloadConfig()
        {
            try
            {
                _config.ApplyJson(_ctx.GetConfigJson());
            }
            catch (Exception ex)
            {
                _logger.Debug($"[SystemTaskService] 读取私有配置失败：{ex.Message}");
            }
        }

        // ---------- 中断类命令的「启动补报」 ----------

        /// <summary>启动后检查 pending.json：存在则说明上次命令已触发并使进程中断，补报 verify/success</summary>
        private void ProcessPendingVerification()
        {
            var path = PendingPath;
            if (!File.Exists(path)) return;

            try
            {
                var text = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var taskId = root.TryGetProperty("taskId", out var t) ? t.GetString() : null;
                var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;

                if (!string.IsNullOrEmpty(taskId))
                {
                    var baseUrl = _ctx.ServerBaseUrl;
                    Report(baseUrl, _ctx.DeviceId, taskId, "command", "verify", "success",
                        $"已{ActionText(action)}（终端已重新启动）");
                    // 补报成功即视为已完成（重启后内存状态已丢，靠落盘记录兜住后续重复下发）
                    _completedTasks.MarkCompleted(taskId);
                    lock (_stateLock) { _lastAction = action ?? _lastAction; }
                    SetState("idle", $"已确认上次{ActionText(action)}完成", taskId);
                    _logger.Info($"[SystemTaskService] 已补报任务 {taskId}（{ActionText(action)}）执行成功");
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"[SystemTaskService] 解析 pending.json 失败：{ex.Message}");
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        private string PendingPath => Path.Combine(_ctx.PluginDirectory, PendingFile);

        private void WritePending(string taskId, string action)
        {
            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    taskId,
                    action,
                    ts = DateTimeOffset.Now.ToUnixTimeSeconds()
                }, JsonOptions);
                File.WriteAllText(PendingPath, json);
            }
            catch (Exception ex)
            {
                _logger.Warning($"[SystemTaskService] 写入 pending.json 失败：{ex.Message}");
            }
        }

        private void DeletePending()
        {
            try
            {
                if (File.Exists(PendingPath)) File.Delete(PendingPath);
            }
            catch { }
        }

        private static string ActionText(string action) => (action ?? "").Trim().ToLowerInvariant() switch
        {
            ActionRestartProgram => "重启程序",
            ActionReboot => "系统重启",
            ActionShutdown => "关机",
            _ => "系统命令"
        };

        // ---------- 任务拉取与执行 ----------

        private async Task CheckAndProcessAsync(CancellationToken token)
        {
            var baseUrl = _ctx.ServerBaseUrl;
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetState("idle", "未配置服务器地址");
                return;
            }

            var deviceId = _ctx.DeviceId;
            var task = await FetchTaskAsync(baseUrl, deviceId, token);
            if (task == null)
            {
                SetState("idle", "无待执行任务");
                return;
            }

            // 已执行失败的任务不再重试（等待后台取消或重新发布新任务）
            lock (_stateLock)
            {
                if (_failedTasks.Contains(task.Id))
                {
                    SetState("failed", $"任务 {task.Id} 已失败，等待后台处理", task.Id);
                    return;
                }
            }

            // 已执行成功的任务不再重复执行（跨进程也生效）：即使上报没到达后台、
            // 后台继续下发同一任务，也不会把 reboot/shutdown 再执行一遍
            if (_completedTasks.IsCompleted(task.Id))
            {
                SetState("idle", $"任务 {task.Id} 已执行完成，跳过重复下发", task.Id);
                _logger.Info($"[SystemTaskService] 任务 {task.Id} 已执行完成，跳过后台的重复下发（上报未到达时属预期）");
                return;
            }

            // 仅无人使用时执行（系统命令会中断业务，必须等待空闲）
            if (!_ctx.IsUserIdle(_config.IdleMinutes))
            {
                SetState("waiting", $"存在待执行任务 {task.Id}，等待自助机空闲（已空闲 {_ctx.IdleMinutesElapsed()} 分钟）", task.Id);
                _logger.Info($"[SystemTaskService] 任务 {task.Id} 等待空闲（当前已空闲 {_ctx.IdleMinutesElapsed()} 分钟 < 阈值 {_config.IdleMinutes}）");
                return;
            }

            ExecuteCommandTask(baseUrl, deviceId, task);
        }

        private void ExecuteCommandTask(string baseUrl, string deviceId, SystemTaskDto task)
        {
            var action = (task.Action ?? "").Trim().ToLowerInvariant();
            lock (_stateLock) { _lastAction = action; }

            if (!string.Equals(task.Type, "command", StringComparison.OrdinalIgnoreCase))
            {
                _logger.Warning($"[SystemTaskService] 未知任务类型：{task.Type}");
                SetState("idle", $"未知任务类型：{task.Type}", task.Id);
                return;
            }

            if (action == ActionShutdown && !_config.AllowShutdown)
            {
                var disabledMsg = "关机命令已被插件配置禁用（allowShutdown=false）";
                _logger.Warning($"[SystemTaskService] {disabledMsg}（任务 {task.Id}）");
                SetState("failed", disabledMsg, task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "command", "fail", disabledMsg);
                return;
            }

            switch (action)
            {
                case ActionRestartProgram:
                    ExecuteRestartProgram(baseUrl, deviceId, task);
                    break;
                case ActionReboot:
                    ExecuteShutdownCommand(baseUrl, deviceId, task, reboot: true);
                    break;
                case ActionShutdown:
                    ExecuteShutdownCommand(baseUrl, deviceId, task, reboot: false);
                    break;
                default:
                    var unknownMsg = $"不支持的系统命令：{action}";
                    _logger.Warning($"[SystemTaskService] {unknownMsg}（任务 {task.Id}）");
                    SetState("failed", unknownMsg, task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "command", "fail", unknownMsg);
                    break;
            }
        }

        private void ExecuteRestartProgram(string baseUrl, string deviceId, SystemTaskDto task)
        {
            try
            {
                SetState("executing", "正在重启自助机程序", task.Id);
                _logger.Info($"[SystemTaskService] 执行系统命令 {task.Id}：重启程序");

                WritePending(task.Id, ActionRestartProgram);
                // 先登记再动作：进程一旦退出，内存状态全丢，只有落盘记录能拦住重复执行
                _completedTasks.MarkCompleted(task.Id);
                Report(baseUrl, deviceId, task, "command", "pending", "已下发重启程序，正在重启…");

                // 请求宿主延时拉起新实例并退出当前进程；正常不会返回
                _ctx.RequestRestart("system-plugin-restart");

                _logger.Warning($"[SystemTaskService] 重启程序请求已发出但进程未退出（任务 {task.Id}）");
                DeletePending();
                SetState("failed", "重启程序请求已发出但进程未退出", task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "command", "fail", "重启程序请求已发出但进程未退出");
            }
            catch (Exception ex)
            {
                DeletePending();
                _logger.Error($"[SystemTaskService] 重启程序失败（任务 {task.Id}）", ex);
                SetState("failed", $"重启程序失败：{ex.Message}", task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "command", "fail", $"重启程序失败：{ex.Message}");
            }
        }

        private void ExecuteShutdownCommand(string baseUrl, string deviceId, SystemTaskDto task, bool reboot)
        {
            var actionText = reboot ? "系统重启" : "关机";
            var delaySec = Math.Max(1, reboot ? _config.RebootDelaySec : _config.ShutdownDelaySec);
            var args = reboot
                ? $"/r /t {delaySec} /c \"系统管理远程重启\""
                : $"/s /t {delaySec} /c \"系统管理远程关机\"";

            try
            {
                SetState("executing", $"正在执行{actionText}（{delaySec} 秒后）", task.Id);
                _logger.Info($"[SystemTaskService] 执行系统命令 {task.Id}：{actionText}（延时 {delaySec}s）");

                WritePending(task.Id, reboot ? ActionReboot : ActionShutdown);
                // 先登记再动作：关机/重启会让进程消失，只有落盘记录能拦住重复执行
                _completedTasks.MarkCompleted(task.Id);
                Report(baseUrl, deviceId, task, "command", "pending", $"已下发{actionText}命令，{delaySec} 秒后执行…");

                var exe = "shutdown.exe";
                try
                {
                    var sys32 = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
                    if (File.Exists(sys32)) exe = sys32;
                }
                catch (Exception ex)
                {
                    // 退化为按 PATH 查找 shutdown.exe；留痕便于排查「关机命令找不到」
                    _logger.Debug($"[SystemTaskService] 解析系统 shutdown.exe 路径失败，退回 PATH 查找：{ex.Message}");
                }

                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                int exitCode;
                using (var proc = Process.Start(psi))
                {
                    exitCode = proc != null && proc.WaitForExit(10_000) ? proc.ExitCode : -1;
                }

                if (exitCode != 0)
                {
                    DeletePending();
                    var failMsg = $"shutdown.exe 执行失败（退出码 {exitCode}）";
                    _logger.Error($"[SystemTaskService] {actionText}失败（任务 {task.Id}）：{failMsg}");
                    SetState("failed", failMsg, task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "command", "fail", failMsg);
                    return;
                }

                _logger.Info($"[SystemTaskService] 已触发{actionText}，等待系统完成；结果将在下次启动时补报");
                SetState("executing", $"已触发{actionText}，等待系统完成", task.Id);
            }
            catch (Exception ex)
            {
                DeletePending();
                _logger.Error($"[SystemTaskService] {actionText}异常（任务 {task.Id}）", ex);
                SetState("failed", $"{actionText}异常：{ex.Message}", task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "command", "fail", $"{actionText}异常：{ex.Message}");
            }
        }

        private async Task<SystemTaskDto> FetchTaskAsync(string baseUrl, string deviceId, CancellationToken token)
        {
            try
            {
                var url = $"{baseUrl}{SystemTasksCheck}?deviceId={Uri.EscapeDataString(deviceId)}";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(10_000);
                using var resp = await HttpClient.GetAsync(url, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;
                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data)) return null;
                if (!(data.TryGetProperty("hasTask", out var has) && has.GetBoolean())) return null;

                var taskEl = data.GetProperty("task");
                return new SystemTaskDto
                {
                    Id = taskEl.GetProperty("id").GetString(),
                    Type = taskEl.TryGetProperty("type", out var t) ? t.GetString() : "command",
                    Action = taskEl.TryGetProperty("action", out var a) ? a.GetString() : ""
                };
            }
            catch (Exception ex)
            {
                _logger.Debug($"[SystemTaskService] 拉取任务失败：{ex.Message}");
                return null;
            }
        }

        // ---------- 结果上报 ----------

        private void Report(string baseUrl, string deviceId, SystemTaskDto task, string stage, string result, string message = null)
            => Report(baseUrl, deviceId, task?.Id, task?.Type ?? "command", stage, result, message);

        private void Report(string baseUrl, string deviceId, string taskId, string type, string stage, string result, string message = null)
        {
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(taskId)) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var payload = JsonSerializer.Serialize(new
                    {
                        deviceId,
                        taskId,
                        type,
                        version = "",
                        stage,
                        result,
                        message
                    }, JsonOptions);
                    using var cts = new CancellationTokenSource(5000);
                    using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                    await HttpClient.PostAsync($"{baseUrl}{SystemReport}", content, cts.Token);
                }
                catch (Exception ex)
                {
                    _logger.Debug($"[SystemTaskService] 结果上报失败（{stage}/{result}）：{ex.Message}");
                }
            });
        }

        public void Dispose()
        {
            try
            {
                _cts?.Cancel();
                _loop?.Wait(2000);
                _cts?.Dispose();
            }
            catch { }
        }
    }

    public sealed class SystemStatusSnapshot
    {
        public bool Enabled { get; set; }
        public string Phase { get; set; } = "idle";
        public string Message { get; set; } = "";
        public string CurrentTaskId { get; set; }
        public bool IsIdle { get; set; }
        public int IdleMinutesElapsed { get; set; }
        public string LastAction { get; set; } = "";
    }

    internal sealed class SystemTaskDto
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Action { get; set; }
    }
}
