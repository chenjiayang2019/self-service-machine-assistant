using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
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
    public sealed class SystemTaskService : IdleGatedTaskService, IDisposable
    {
        private const string SystemTasksCheck = "/api/terminal/plugin-tasks";
        private const string SystemReport = "/api/terminal/system/report";
        private const string PendingFile = "pending.json";

        private const string ActionRestartProgram = "restart-program";
        private const string ActionReboot = "reboot";
        private const string ActionShutdown = "shutdown";
        private const string ActionScreenshot = "screenshot";

        /// <summary>截图上传端点（PNG 原始字节，terminal-key 鉴权）</summary>
        private const string ScreenshotUpload = "/api/terminal/system/screenshots";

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

            // 空闲门控的依赖交给共享骨架（基类构造函数不能引用 this，只能构造后注入）
            InitIdleGate(
                isIdle: () => _ctx.IsUserIdle(_config.IdleMinutes),
                elapsedMinutes: () => _ctx.IdleMinutesElapsed(),
                idleThresholdMinutes: () => _config.IdleMinutes,
                setWaitingState: (taskId, message) => SetState("waiting", message, taskId),
                logInfo: message => _logger.Info(message));
        }

        public void Start()
        {
            if (_loop != null) return;

            // 循环恒启动：是否拉取任务由 _config.Enabled 门控，便于运行时热开启（修改 config.json 即生效）
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoopAsync(_cts.Token));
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

        protected override void SetState(string phase, string message = null, string taskId = null)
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

        // ---------- 共享骨架（IdleGatedTaskService）要的实现 ----------

        protected override int CheckIntervalSec => _config.CheckIntervalSec;

        protected override bool Enabled => _config.Enabled;

        protected override string LogPrefix => "[SystemTaskService]";

        protected override void LogInfo(string message) => _logger.Info(message);

        protected override void LogError(string message, Exception ex) => _logger.Error(message, ex);

        /// <summary>首轮补报上次中断类命令（重启/关机）的执行结果</summary>
        protected override Task OnFirstLoopAsync(CancellationToken token)
        {
            ProcessPendingVerification();
            return Task.CompletedTask;
        }

        protected override void ReloadConfig()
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

        protected override async Task<bool> CheckAndProcessAsync(CancellationToken token)
        {
            var baseUrl = _ctx.ServerBaseUrl;
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetState("idle", "未配置服务器地址");
                return false;
            }

            var deviceId = _ctx.DeviceId;
            var task = await FetchTaskAsync(baseUrl, deviceId, token);
            if (task == null)
            {
                SetState("idle", "无待执行任务");
                return false;
            }

            // 已执行失败的任务不再重试（等待后台取消或重新发布新任务）
            lock (_stateLock)
            {
                if (_failedTasks.Contains(task.Id))
                {
                    SetState("failed", $"任务 {task.Id} 已失败，等待后台处理", task.Id);
                    return false;
                }
            }

            // 已执行成功的任务不再重复执行（跨进程也生效）：即使上报没到达后台、
            // 后台继续下发同一任务，也不会把 reboot/shutdown 再执行一遍
            if (_completedTasks.IsCompleted(task.Id))
            {
                SetState("idle", $"任务 {task.Id} 已执行完成，跳过重复下发", task.Id);
                _logger.Info($"[SystemTaskService] 任务 {task.Id} 已执行完成，跳过后台的重复下发（上报未到达时属预期）");
                return false;
            }

            // 截图任务**立即执行、跳过空闲门控**：运维要看的就是当前画面，等空闲反而失去意义；
            // 只读、不中断业务、无窗口确认（与关机/重启的语义相反）。
            if (string.Equals(task.Action, ActionScreenshot, StringComparison.OrdinalIgnoreCase))
            {
                await ExecuteScreenshotAsync(baseUrl, deviceId, task, token);
                return false;
            }

            // 仅无人使用时执行（系统命令会中断业务，必须等待空闲）。
            // 门控逻辑在共享骨架里：等待期间本地 2 秒查一次、不发请求；空闲刚达标返回 Rerun，
            // 由外层立即重跑一轮（重新拉任务 + 重走上面的失败/已完成守卫），
            // 避免执行「等待期间已被后台取消」的指令。
            var gate = await GateOnIdleAsync(task.Id, token);
            if (gate == IdleGateResult.Rerun) return true;
            if (gate == IdleGateResult.Cancelled) return false;

            await ExecuteCommandTask(baseUrl, deviceId, task);
            return false;
        }

        private async Task ExecuteCommandTask(string baseUrl, string deviceId, SystemTaskDto task)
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
                case ActionScreenshot:
                    await ExecuteScreenshotAsync(baseUrl, deviceId, task, CancellationToken.None);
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

                // 请求宿主延时拉起新实例并退出当前进程。宿主是**延时退出**，本方法会立刻返回——
                // 绝不能把"进程还没退出"当成失败：那会误报 fail、删掉 pending.json，
                // 导致重启后无法补报 → 后台任务永远 active → 每个空闲窗口都重启一次（实测死循环）。
                // 正确做法：保持 pending 落盘，由新实例启动时的 ProcessPendingVerification 补报 verify/success。
                _ctx.RequestRestart("system-plugin-restart");
                _logger.Info($"[SystemTaskService] 重启请求已受理，等待宿主退出进程（任务 {task.Id}）");
                SetState("executing", "重启请求已受理，等待进程退出", task.Id);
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

            // 确认窗倒计时用**独立配置**（默认 30 秒），不再复用它上面那个 shutdown 延时：
            // 现场把 rebootDelaySec 配成 15 是为了让 shutdown.exe 早点动作，
            // 但「留给人反应的时间」和「留给终端上报的时间」是两回事。
            var countdownSec = _config.ConfirmCountdownSec > 0 ? _config.ConfirmCountdownSec : delaySec;

            // 现场确认：右下角倒计时 + 取消按钮。
            // 「无人操作」不等于「现场没人」——值守人员可能正站在机器前，原实现是直接
            // shutdown /t 15 盲等，看到提示时已经来不及。这里把这段等待变成可取消的倒计时。
            // 宿主不提供该能力（旧版本/无 UI 形态）时保持原行为：shutdown 自带延时。
            var effectiveDelaySec = delaySec;
            var confirmer = _ctx as IDangerousActionConfirmer;
            if (confirmer != null)
            {
                SetState("confirming", $"{actionText}待现场确认（{countdownSec} 秒内可取消）", task.Id);
                _logger.Info($"[SystemTaskService] {actionText}等待现场确认（任务 {task.Id}，{countdownSec}s 倒计时）");

                var confirmToken = _cts?.Token ?? CancellationToken.None;
                // 弹窗第二行显示「哪条任务、从哪来」：现场值守看到异常执行时，
                // 只有动作名（"系统重启"）没法向后台核对，带上任务号才能查。
                var taskInfo = $"任务 {task.Id} · 后台下发";
                if (!confirmer.ConfirmDangerousAction(actionText, taskInfo, countdownSec, confirmToken))
                {
                    // 现场取消必须上报失败：否则后台会一直显示 active，
                    // 且下一轮检测会再次命中同一任务（_failedTasks 拦不住跨进程场景）
                    var cancelMsg = $"现场用户取消了{actionText}命令";
                    _logger.Warning($"[SystemTaskService] {cancelMsg}（任务 {task.Id}）");
                    SetState("failed", cancelMsg, task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "command", "fail", cancelMsg);
                    return;
                }

                // 倒计时已经消耗掉了等待时间，shutdown 本身立即执行
                effectiveDelaySec = 0;
            }

            var args = reboot
                ? $"/r /t {effectiveDelaySec} /c \"系统管理远程重启\""
                : $"/s /t {effectiveDelaySec} /c \"系统管理远程关机\"";

            try
            {
                SetState("executing", $"正在执行{actionText}（{effectiveDelaySec} 秒后）", task.Id);
                _logger.Info($"[SystemTaskService] 执行系统命令 {task.Id}：{actionText}（延时 {effectiveDelaySec}s）");

                WritePending(task.Id, reboot ? ActionReboot : ActionShutdown);
                // 先登记再动作：关机/重启会让进程消失，只有落盘记录能拦住重复执行
                _completedTasks.MarkCompleted(task.Id);
                Report(baseUrl, deviceId, task, "command", "pending",
                    effectiveDelaySec > 0
                        ? $"已下发{actionText}命令，{effectiveDelaySec} 秒后执行…"
                        : $"现场已确认执行{actionText}命令…");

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

        /// <summary>
        /// 远程截屏：截主屏 → PNG → 上传后台 → 上报。
        ///
        /// 与关机/重启的关键差异：**立即执行**（跳过空闲门控，运维要看的就是当前画面）、
        /// 不需要现场确认（只读、无窗口）、上传成功即终态（stage=screenshot）。
        /// 截图用主屏物理分辨率：SystemAware 下 Bounds 是物理像素，CopyFromScreen 直接可用。
        /// </summary>
        private async Task ExecuteScreenshotAsync(string baseUrl, string deviceId, SystemTaskDto task, CancellationToken token)
        {
            SetState("executing", "正在截取屏幕画面", task.Id);
            _logger.Info($"[SystemTaskService] 执行远程截屏（任务 {task.Id}）");

            try
            {
                var bounds = Screen.PrimaryScreen.Bounds;
                using var bmp = new Bitmap(bounds.Width, bounds.Height);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size);
                }

                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                var png = ms.ToArray();

                SetState("uploading", "正在上传截图", task.Id);

                var url = $"{baseUrl}{ScreenshotUpload}" +
                          $"?deviceId={Uri.EscapeDataString(deviceId)}&taskId={Uri.EscapeDataString(task.Id)}";
                using var content = new ByteArrayContent(png);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(30_000);
                using var resp = await HttpClient.PostAsync(url, content, cts.Token);
                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new Exception($"上传失败 HTTP {(int)resp.StatusCode}：{body}");
                }

                _logger.Info($"[SystemTaskService] 截图已上传（任务 {task.Id}，{png.Length / 1024}KB）");
                SetState("executing", "截图已上传", task.Id);
                // 先登记再上报：上报是 fire-and-forget，若丢失，本机记录能拦住后台的重复下发
                _completedTasks.MarkCompleted(task.Id);
                Report(baseUrl, deviceId, task, "screenshot", "success", $"截图已上传（{png.Length / 1024}KB）");
            }
            catch (Exception ex)
            {
                var failMsg = $"远程截屏失败：{ex.Message}";
                _logger.Error($"[SystemTaskService] 截屏失败（任务 {task.Id}）", ex);
                SetState("failed", failMsg, task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "screenshot", "fail", failMsg);
            }
        }

        private async Task<SystemTaskDto> FetchTaskAsync(string baseUrl, string deviceId, CancellationToken token)
        {
            try
            {
                var url = $"{baseUrl}{SystemTasksCheck}?kind=system&deviceId={Uri.EscapeDataString(deviceId)}";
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

            // 传输层走公共实现，载荷（stage/result 约定）仍由本服务决定
            PluginTaskReporter.Post(
                HttpClient,
                $"{baseUrl}{SystemReport}",
                new { deviceId, taskId, type, version = "", stage, result, message },
                // 上报失败=后台永远看不到这条结果（任务停在执行中），必须是 Warning 而非 Debug
                err => _logger.Warning($"[SystemTaskService] 结果上报失败（{stage}/{result}）：{err}"));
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
