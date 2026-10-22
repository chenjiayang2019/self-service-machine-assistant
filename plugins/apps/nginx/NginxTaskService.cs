using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// nginx 任务服务（插件侧）：周期性向后台拉取可执行的 nginx 任务（web 差分部署 / config 下发 / 进程控制），
    /// 仅在自助机「无人使用」（宿主空闲判定）时执行，完成后通知全屏页面刷新并上报结果。
    /// 拉取模型与远程升级一致：终端主动轮询后台 /api/terminal/nginx/tasks。
    /// </summary>
    public sealed class NginxTaskService : IDisposable
    {
        private const string NginxTasksCheck = "/api/terminal/plugin-tasks";
        private const string NginxReport = "/api/terminal/nginx/report";
        private const string NginxPackageDir = "nginx-packages";
        private const int DownloadMaxAttempts = 3;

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

        private readonly NginxConfig _config;
        private readonly IPluginLogger _logger;
        private readonly IPluginContext _ctx;
        private readonly NginxManager _nginxManager;

        private CancellationTokenSource _cts;
        private Task _loop;
        private readonly object _stateLock = new();
        // 执行失败的任务记录：避免因上报失败等导致同一任务被无限重试
        private readonly HashSet<string> _failedTasks = new();
        // 执行成功的任务记录：去重不能只依赖「上报是否到达后台」——上报失败时后台仍会持续下发同一任务，
        // 若本机不复核就会每个检测周期重复执行一次（restart/stop 属高危）。同一任务 id 只执行一次。
        // 用落盘实现而非 HashSet：进程意外退出/升级重启后，已执行过的 restart/stop 不应再来一次。
        private readonly TaskCompletionStore _completedTasks;
        private string _phase = "idle";
        private string _message = "";
        private string _currentTaskId;

        // 等待空闲日志的节流状态（仅循环线程访问，无需加锁）
        private DateTime _lastWaitLogAt = DateTime.MinValue;
        private string _lastWaitLogTaskId;

        public NginxTaskService(NginxConfig config, IPluginLogger logger, IPluginContext ctx, NginxManager nginxManager)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _nginxManager = nginxManager ?? throw new ArgumentNullException(nameof(nginxManager));
            _completedTasks = new TaskCompletionStore(
                Path.Combine(_ctx.PluginDirectory, "completed-tasks.json"));
        }

        public void Start()
        {
            if (_loop != null) return;

            // 循环恒启动：是否拉取任务由 _config.Enabled 门控，便于运行时热开启（修改 config.json 即生效）
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _logger.Info($"[NginxTaskService] 已启动（检测周期={_config.CheckIntervalSec}s，空闲阈值={_config.IdleMinutes}min，启用={_config.Enabled}）");
        }

        public NginxStatusSnapshot GetStatus()
        {
            lock (_stateLock)
            {
                return new NginxStatusSnapshot
                {
                    Enabled = _config.Enabled,
                    Phase = _phase,
                    Message = _message,
                    CurrentTaskId = _currentTaskId,
                    IsIdle = _ctx.IsUserIdle(_config.IdleMinutes),
                    IdleMinutesElapsed = _ctx.IdleMinutesElapsed(),
                    NginxRunning = _nginxManager.IsRunning(),
                    WebRoot = _nginxManager.RootDir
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

        private async Task RunLoop(CancellationToken token)
        {
            var firstStart = true;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 每轮重新读取私有配置：settings.html 保存后无需重启即可生效
                    ReloadConfig();

                    var rerunNow = false;
                    if (_config.Enabled)
                    {
                        // 首次进入启用态即拉起 nginx 并立即检查一次任务（不等一个完整周期）
                        if (firstStart)
                        {
                            firstStart = false;
                            try
                            {
                                if (!_nginxManager.Start())
                                {
                                    _logger.Warning("[NginxTaskService] nginx 初始启动失败（详见日志），将在任务执行时重试");
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.Error("[NginxTaskService] nginx 初始启动异常", ex);
                            }
                        }

                        rerunNow = await CheckAndProcessAsync(token);
                    }
                    else
                    {
                        SetState("idle", "插件未启用");
                    }

                    // rerunNow：空闲刚达标，立即重跑一轮（重新拉任务 + 完整校验），不再等一个检测周期
                    var intervalMs = rerunNow ? 0 : Math.Max(5, _config.CheckIntervalSec) * 1000;
                    await Task.Delay(intervalMs, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("[NginxTaskService] 循环异常", ex);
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
                _logger.Debug($"[NginxTaskService] 读取私有配置失败：{ex.Message}");
            }
        }

        private async Task<bool> CheckAndProcessAsync(CancellationToken token)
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

            // 已处理过的任务不再重复执行：失败任务等待后台取消或重新发布；
            // 成功任务若因上报未到达而被后台重复下发，本机直接跳过（否则每个检测周期都会重跑一次）
            lock (_stateLock)
            {
                if (_failedTasks.Contains(task.Id))
                {
                    SetState("failed", $"任务 {task.Id} 已失败，等待后台处理", task.Id);
                    return false;
                }
                if (_completedTasks.IsCompleted(task.Id))
                {
                    SetState("idle", $"任务 {task.Id} 已执行完成，跳过重复下发", task.Id);
                    _logger.Info($"[NginxTaskService] 任务 {task.Id} 已在本进程执行完成，跳过后台的重复下发（上报未到达时属预期）");
                    return false;
                }
            }

            // 仅无人使用时执行
            if (!_ctx.IsUserIdle(_config.IdleMinutes))
            {
                SetState("waiting", $"存在待执行任务 {task.Id}，等待自助机空闲（已空闲 {_ctx.IdleMinutesElapsed()} 分钟）", task.Id);
                LogWaitingThrottled(task.Id);

                // 本地每 2 秒查一次空闲（纯本地判定、不发请求），达标立刻返回 true，
                // 由外层立即重跑一轮：重新拉任务并重走上面「已失败 / 已完成」两道守卫，
                // 避免执行「等待期间已被后台取消」的任务。
                // onProgress 每 30 秒刷新一次状态文案，否则页面上的「已空闲 X 分钟」会停在进入等待那一刻。
                return await IdleWait.WaitUntilAsync(
                    () => _ctx.IsUserIdle(_config.IdleMinutes),
                    token,
                    onProgress: () => SetState("waiting",
                        $"存在待执行任务 {task.Id}，等待自助机空闲（已空闲 {_ctx.IdleMinutesElapsed()} 分钟）", task.Id));
            }

            SetState("executing", $"开始执行任务 {task.Id}（{task.Type}）", task.Id);
            _logger.Info($"[NginxTaskService] 开始执行任务 {task.Id}（类型={task.Type}）");
            if (string.Equals(task.Type, "web", StringComparison.OrdinalIgnoreCase))
            {
                await ExecuteWebTaskAsync(baseUrl, deviceId, task, token);
            }
            else if (string.Equals(task.Type, "config", StringComparison.OrdinalIgnoreCase))
            {
                ExecuteConfigTask(deviceId, task);
            }
            else if (string.Equals(task.Type, "command", StringComparison.OrdinalIgnoreCase))
            {
                ExecuteCommandTask(deviceId, task);
            }
            else
            {
                _logger.Warning($"[NginxTaskService] 未知任务类型：{task.Type}");
                SetState("idle", $"未知任务类型：{task.Type}");
            }

            return false;
        }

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
            _logger.Info($"[NginxTaskService] 任务 {taskId} 等待空闲（当前已空闲 {_ctx.IdleMinutesElapsed()} 分钟 < 阈值 {_config.IdleMinutes}）");
        }

        private void MarkFailed(string taskId)
        {
            lock (_stateLock)
            {
                _failedTasks.Add(taskId);
            }
        }

        /// <summary>记录任务已成功执行：后台未去重（上报未到达）时本机自行拦截，避免重复执行</summary>
        private void MarkCompleted(string taskId)
        {
            _completedTasks.MarkCompleted(taskId);
        }

        // ---------- web 差分部署 ----------

        private async Task ExecuteWebTaskAsync(string baseUrl, string deviceId, NginxTaskDto task, CancellationToken token)
        {
            try
            {
                SetState("downloading", $"下载前端包 {task.Version}", task.Id);
                var pkgPath = await DownloadPackageAsync(baseUrl, task, token);
                if (pkgPath == null)
                {
                    _logger.Error($"[NginxTaskService] 前端包下载/校验失败，任务 {task.Id} 标记失败");
                    SetState("failed", "前端包下载失败", task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "download", "fail", "下载或校验失败");
                    return;
                }

                SetState("deploying", "差异化部署前端内容", task.Id);
                var deployer = new WebContentDeployer();
                var diff = deployer.Deploy(pkgPath, _nginxManager.RootDir, _logger);
                _logger.Info($"[NginxTaskService] web 部署差异：+{diff.Added} ~{diff.Changed} -{diff.Removed}");

                // 文件已就绪后：未运行则拉起，运行中则热加载（静态文件变更无需重启）
                bool applied;
                string appliedMsg;
                if (!_nginxManager.IsRunning())
                {
                    applied = _nginxManager.Start();
                    appliedMsg = applied ? "nginx 已启动" : "nginx 启动失败（内容已部署，服务未起）";
                }
                else
                {
                    var (reloadOk, reloadErr) = _nginxManager.Reload();
                    applied = reloadOk;
                    appliedMsg = reloadOk ? "nginx 已热加载" : $"nginx 热加载失败：{reloadErr}";
                }

                var summary = $"部署完成 +{diff.Added} ~{diff.Changed} -{diff.Removed}；{appliedMsg}";
                if (applied)
                {
                    MarkCompleted(task.Id);
                    Report(baseUrl, deviceId, task, "install", "success", summary);

                    // 通知全屏页面刷新
                    if (_config.AutoReloadPage)
                    {
                        try { _ctx.ReloadKioskPage(); } catch (Exception ex) { _logger.Warning($"[NginxTaskService] 刷新页面失败：{ex.Message}"); }
                    }

                    SetState("idle", $"web 更新完成 v{task.Version}", task.Id);
                }
                else
                {
                    _logger.Error($"[NginxTaskService] {summary}");
                    SetState("failed", summary, task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "install", "fail", summary);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"[NginxTaskService] web 任务执行异常：{task.Id}", ex);
                SetState("failed", ex.Message, task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "install", "fail", ex.Message);
            }
        }

        // ---------- config 下发 ----------

        private void ExecuteConfigTask(string deviceId, NginxTaskDto task)
        {
            try
            {
                SetState("configuring", "下发并校验 nginx 配置", task.Id);
                var (success, error) = _nginxManager.ApplyConfig(task.ConfigText ?? "");
                if (!success)
                {
                    _logger.Error($"[NginxTaskService] 配置下发失败（任务 {task.Id}）：{error}");
                    SetState("failed", $"配置下发失败：{error}", task.Id);
                    MarkFailed(task.Id);
                    Report(_ctx.ServerBaseUrl, deviceId, task, "install", "fail", error);
                    return;
                }

                MarkCompleted(task.Id);
                Report(_ctx.ServerBaseUrl, deviceId, task, "install", "success", "配置已应用");
                if (_config.AutoReloadPage)
                {
                    try { _ctx.ReloadKioskPage(); } catch (Exception ex) { _logger.Warning($"[NginxTaskService] 刷新页面失败：{ex.Message}"); }
                }

                SetState("idle", "nginx 配置更新完成", task.Id);
            }
            catch (Exception ex)
            {
                _logger.Error($"[NginxTaskService] config 任务执行异常：{task.Id}", ex);
                SetState("failed", ex.Message, task.Id);
                MarkFailed(task.Id);
                Report(_ctx.ServerBaseUrl, deviceId, task, "install", "fail", ex.Message);
            }
        }

        // ---------- command 控制 ----------

        private void ExecuteCommandTask(string deviceId, NginxTaskDto task)
        {
            var baseUrl = _ctx.ServerBaseUrl;
            var action = (task.Action ?? "").Trim().ToLowerInvariant();
            try
            {
                SetState("executing", $"执行 nginx 控制命令：{action}", task.Id);
                string resultMessage;
                bool ok;

                switch (action)
                {
                    case "start":
                        ok = _nginxManager.Start();
                        resultMessage = ok ? "nginx 已启动" : FailureMessage("nginx 启动失败");
                        break;
                    case "stop":
                        _nginxManager.Stop();
                        ok = !_nginxManager.IsRunning();
                        resultMessage = ok ? "nginx 已停止" : "nginx 停止后仍在运行";
                        break;
                    case "restart":
                        ok = _nginxManager.Restart();
                        resultMessage = ok ? "nginx 已重启" : FailureMessage("nginx 重启失败");
                        break;
                    case "reload":
                    default:
                        var (rOk, rErr) = _nginxManager.Reload();
                        ok = rOk;
                        resultMessage = rOk ? "nginx 已热加载" : $"nginx 热加载失败：{rErr}";
                        break;
                }

                if (!ok)
                {
                    _logger.Error($"[NginxTaskService] 控制命令执行失败（任务 {task.Id}，action={action}）：{resultMessage}");
                    SetState("failed", resultMessage, task.Id);
                    MarkFailed(task.Id);
                    Report(baseUrl, deviceId, task, "command", "fail", resultMessage);
                    return;
                }

                MarkCompleted(task.Id);
                Report(baseUrl, deviceId, task, "command", "success", resultMessage);

                if (_config.AutoReloadPage)
                {
                    try { _ctx.ReloadKioskPage(); } catch (Exception ex) { _logger.Warning($"[NginxTaskService] 刷新页面失败：{ex.Message}"); }
                }

                SetState("idle", resultMessage, task.Id);
            }
            catch (Exception ex)
            {
                _logger.Error($"[NginxTaskService] command 任务执行异常：{task.Id}", ex);
                SetState("failed", ex.Message, task.Id);
                MarkFailed(task.Id);
                Report(baseUrl, deviceId, task, "command", "fail", ex.Message);
            }
        }

        /// <summary>控制命令失败的对外说明：本地缺 nginx 二进制时上报可操作提示，而非笼统的「失败」</summary>
        private string FailureMessage(string fallback)
            => _nginxManager.HasBinary ? fallback : _nginxManager.MissingBinaryHint;

        // ---------- 拉取任务 ----------

        private async Task<NginxTaskDto> FetchTaskAsync(string baseUrl, string deviceId, CancellationToken token)
        {
            try
            {
                var url = $"{baseUrl}{NginxTasksCheck}?kind=nginx&deviceId={Uri.EscapeDataString(deviceId)}";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(10_000);
                using var resp = await HttpClient.GetAsync(url, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;
                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data)) return null;
                if (!(data.TryGetProperty("hasTask", out var has) && has.GetBoolean())) return null;

                var taskEl = data.GetProperty("task");
                var task = new NginxTaskDto
                {
                    Id = taskEl.GetProperty("id").GetString(),
                    Type = taskEl.GetProperty("type").GetString(),
                    Version = taskEl.TryGetProperty("version", out var v) ? v.GetString() : "",
                    PackageUrl = taskEl.TryGetProperty("packageUrl", out var p) ? p.GetString() : "",
                    Sha256 = taskEl.TryGetProperty("sha256", out var s) ? s.GetString() : "",
                    Size = taskEl.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : 0,
                    ConfigText = taskEl.TryGetProperty("configText", out var c) ? c.GetString() : "",
                    Action = taskEl.TryGetProperty("action", out var a) ? a.GetString() : ""
                };
                return task;
            }
            catch (Exception ex)
            {
                _logger.Debug($"[NginxTaskService] 拉取任务失败：{ex.Message}");
                return null;
            }
        }

        // ---------- 下载（Range 断点续传 + SHA-256） ----------

        private async Task<string> DownloadPackageAsync(string baseUrl, NginxTaskDto task, CancellationToken token)
        {
            var dir = Path.Combine(_ctx.AppBaseDirectory, NginxPackageDir, Sanitize(task.Id));
            Directory.CreateDirectory(dir);
            var partPath = Path.Combine(dir, "package.zip.part");
            var finalPath = Path.Combine(dir, "package.zip");

            if (File.Exists(finalPath) && VerifySha256(finalPath, task.Sha256))
            {
                return finalPath;
            }
            if (File.Exists(finalPath)) File.Delete(finalPath);

            for (var attempt = 1; attempt <= DownloadMaxAttempts; attempt++)
            {
                try
                {
                    var ok = await DownloadOnceAsync(baseUrl, task, partPath, token);
                    if (!ok) continue;
                    File.Move(partPath, finalPath, true);
                    if (VerifySha256(finalPath, task.Sha256))
                    {
                        _logger.Info($"[NginxTaskService] 前端包 {task.Id} 下载完成并校验");
                        return finalPath;
                    }
                    _logger.Warning($"[NginxTaskService] 前端包 SHA-256 不符（第 {attempt} 次）");
                    File.Delete(finalPath);
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[NginxTaskService] 下载异常（第 {attempt} 次）：{ex.Message}");
                }
            }
            return null;
        }

        private async Task<bool> DownloadOnceAsync(string baseUrl, NginxTaskDto task, string partPath, CancellationToken token)
        {
            var pkgUrl = task.PackageUrl;
            if (!Uri.TryCreate(pkgUrl, UriKind.Absolute, out _) && !string.IsNullOrEmpty(baseUrl))
            {
                pkgUrl = baseUrl.TrimEnd('/') + (pkgUrl.StartsWith("/") ? pkgUrl : "/" + pkgUrl);
            }

            var offset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, pkgUrl);
            return await DownloadOnceCoreAsync(request, partPath, task, offset, token);
        }

        private async Task<bool> DownloadOnceCoreAsync(HttpRequestMessage request, string partPath, NginxTaskDto task, long offset, CancellationToken token)
        {
            if (offset > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(30 * 60_000);
            using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode) return false;

            await using var source = await response.Content.ReadAsStreamAsync(cts.Token);
            await using var target = new FileStream(partPath, offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cts.Token)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cts.Token);
            }
            return true;
        }

        private static bool VerifySha256(string filePath, string expectedSha256)
        {
            if (string.IsNullOrEmpty(expectedSha256)) return false;
            try
            {
                using var stream = File.OpenRead(filePath);
                using var sha = SHA256.Create();
                var actual = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
                return string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        // ---------- 结果上报 ----------

        private void Report(string baseUrl, string deviceId, NginxTaskDto task, string stage, string result, string message = null)
        {
            if (string.IsNullOrEmpty(baseUrl) || task == null) return;

            // 传输层走公共实现，载荷（stage/result 约定）仍由本服务决定
            PluginTaskReporter.Post(
                HttpClient,
                $"{baseUrl}{NginxReport}",
                new { deviceId, taskId = task.Id, type = task.Type, version = task.Version, stage, result, message },
                // 上报失败=后台永远看不到这条结果（任务停在执行中），必须是 Warning 而非 Debug
                err => _logger.Warning($"[NginxTaskService] 结果上报失败（{stage}/{result}）：{err}"));
        }

        private static string Sanitize(string id)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                id = id.Replace(c, '_');
            }
            return id;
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

    public sealed class NginxStatusSnapshot
    {
        public bool Enabled { get; set; }
        public string Phase { get; set; } = "idle";
        public string Message { get; set; } = "";
        public string CurrentTaskId { get; set; }
        public bool IsIdle { get; set; }
        public int IdleMinutesElapsed { get; set; }
        public bool NginxRunning { get; set; }
        public string WebRoot { get; set; }
    }

    internal sealed class NginxTaskDto
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Version { get; set; }
        public string PackageUrl { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public string ConfigText { get; set; }
        public string Action { get; set; }
    }
}
