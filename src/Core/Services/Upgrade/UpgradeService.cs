using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using ThisDLL.Core.Models;
using ThisDLL.Core.Security;

namespace ThisDLL.Core.Services.Upgrade
{
    /// <summary>
    /// 远程升级服务（终端侧）：版本检测 → 后台静默下载（HTTP Range 断点续传 + SHA-256 校验）
    /// → 升级窗口内经独立 Updater 进程应用（备份/替换/拉起/自检/失败回滚）。
    /// 启用开关与检测周期读取自 Settings.Upgrade（保存即热生效）。
    /// </summary>
    public sealed class UpgradeService : IDisposable
    {
        private const string UpdaterFileName = "ThisDLL.Updater.exe";
        private const int DownloadMaxAttempts = 3;

        // 直连控制中心，禁用系统代理（与 StatusReportService 同理：绝对 URI 形式会被部分服务端误判为页面路径）
        private static readonly HttpClient HttpClient = new(TerminalAuth.CreateHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
        };

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly ServerConfigService _serverConfigService;
        private readonly ExitGuard _exitGuard;
        private readonly string _baseDir;
        private readonly string _updatesDir;
        private readonly ManualResetEventSlim _trigger = new(false);

        private CancellationTokenSource _cts;
        private Task _loop;

        private readonly object _stateLock = new();
        private string _phase = UpgradePhases.Idle;
        private string _taskId;
        private string _targetVersion;
        private double _progress;
        private long _downloadedBytes;
        private long _totalBytes;
        private string _message;
        private DateTime? _lastCheckTime;
        private DateTime? _lastSuccessTime;

        public UpgradeService(Settings settings, Logger logger,
            ServerConfigService serverConfigService, ExitGuard exitGuard)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _serverConfigService = serverConfigService ?? throw new ArgumentNullException(nameof(serverConfigService));
            _exitGuard = exitGuard ?? throw new ArgumentNullException(nameof(exitGuard));
            _baseDir = AppContext.BaseDirectory;
            _updatesDir = Path.Combine(_baseDir, "updates");
        }

        public void Start()
        {
            if (_loop != null) return;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _logger.Info($"[Upgrade] 远程升级服务已启动（Enabled={_settings.Upgrade?.Enabled}, CheckIntervalMin={_settings.Upgrade?.CheckIntervalMin}）");
        }

        /// <summary>手动触发一次版本检测（POST /upgrade/check-now）</summary>
        public void CheckNow()
        {
            _trigger.Set();
        }

        public UpgradeStatusSnapshot GetStatus()
        {
            lock (_stateLock)
            {
                return new UpgradeStatusSnapshot
                {
                    Phase = _phase,
                    Enabled = _settings.Upgrade?.Enabled ?? false,
                    DeviceId = MachineId.Get(),
                    CurrentVersion = CurrentVersion,
                    TaskId = _taskId,
                    TargetVersion = _targetVersion,
                    ProgressPercent = Math.Round(_progress, 1),
                    DownloadedBytes = _downloadedBytes,
                    TotalBytes = _totalBytes,
                    Message = _message,
                    LastCheckTime = _lastCheckTime,
                    LastSuccessTime = _lastSuccessTime,
                    BaseUrl = _serverConfigService.ResolveBaseUrl()
                };
            }
        }

        public string CurrentVersion =>
            typeof(UpgradeService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

        // ---------- 主循环 ----------

        private async Task RunLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var intervalMs = GetCheckIntervalMin() * 60_000;
                    var triggered = _trigger.Wait(intervalMs, token);
                    _trigger.Reset();
                    if (token.IsCancellationRequested) break;

                    if (_settings.Upgrade?.Enabled != true)
                    {
                        continue;
                    }

                    if (triggered)
                    {
                        await Task.Delay(500, token);
                    }

                    await CheckAndProcessAsync(token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("[Upgrade] 升级循环异常", ex);
                    SetPhase(UpgradePhases.Idle, $"循环异常：{ex.Message}");
                    await SafeDelayAsync(10_000, token);
                }
            }
        }

        private int GetCheckIntervalMin()
        {
            var min = _settings.Upgrade?.CheckIntervalMin ?? 30;
            return min < 1 ? 1 : min;
        }

        private void SetPhase(string phase, string message = null, string taskId = null, string version = null)
        {
            lock (_stateLock)
            {
                _phase = phase;
                if (message != null) _message = message;
                if (taskId != null) _taskId = taskId;
                if (version != null) _targetVersion = version;
            }
        }

        // ---------- 检测 → 下载 → 应用 ----------

        private async Task CheckAndProcessAsync(CancellationToken token)
        {
            var baseUrl = _serverConfigService.ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                SetPhase(UpgradePhases.Idle, "未配置服务器地址");
                return;
            }

            SetPhase(UpgradePhases.Checking);
            var check = await CheckForUpdateAsync(baseUrl, token);

            lock (_stateLock)
            {
                _lastCheckTime = DateTime.Now;
                if (check != null) _lastSuccessTime = DateTime.Now;
            }

            if (check == null || !check.HasUpdate)
            {
                SetPhase(UpgradePhases.Idle, "当前为最新版本");
                return;
            }

            SetPhase(UpgradePhases.Downloading, $"发现新版本 {check.Version}", check.TaskId, check.Version);
            ReportStage(baseUrl, check, "check", "success");

            var packagePath = await DownloadPackageAsync(check, token);
            if (packagePath == null)
            {
                SetPhase(UpgradePhases.Failed, "下载失败");
                ReportStage(baseUrl, check, "download", "fail", "下载或校验失败（已重试）");
                return;
            }

            SetPhase(UpgradePhases.Ready, $"新版本 {check.Version} 已就绪待应用");
            ReportStage(baseUrl, check, "download", "success");

            // 应用条件：强更立即应用；否则等待升级时间窗
            if (check.ForceUpgrade || (check.Window?.Contains(DateTime.Now) ?? false))
            {
                ApplyUpgrade(check, packagePath);
            }
            else
            {
                _logger.Info($"[Upgrade] {check.TaskId} 等待升级时间窗（{check.Window?.Start} ~ {check.Window?.End}）");
            }
        }

        private async Task<UpgradeCheckData> CheckForUpdateAsync(string baseUrl, CancellationToken token)
        {
            try
            {
                var url = $"{baseUrl}/api/terminal/upgrade/check" +
                          $"?deviceId={Uri.EscapeDataString(MachineId.Get())}" +
                          $"&currentVersion={Uri.EscapeDataString(CurrentVersion)}";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(10_000);

                var response = await HttpClient.GetAsync(url, cts.Token);
                if (!response.IsSuccessStatusCode) return null;

                var body = await response.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data)) return null;

                return JsonSerializer.Deserialize<UpgradeCheckData>(data.GetRawText(), JsonOptions);
            }
            catch (Exception ex)
            {
                _logger.Debug($"[Upgrade] 检测失败：{ex.Message}");
                return null;
            }
        }

        // ---------- 下载（Range 断点续传 + SHA-256） ----------

        private async Task<string> DownloadPackageAsync(UpgradeCheckData check, CancellationToken token)
        {
            var dir = Path.Combine(_updatesDir, Sanitize(check.TaskId));
            Directory.CreateDirectory(dir);
            var partPath = Path.Combine(dir, "package.zip.part");
            var finalPath = Path.Combine(dir, "package.zip");

            // 已完成且校验一致 → 直接复用（进程重启后续传场景）
            if (File.Exists(finalPath) && VerifySha256(finalPath, check.Sha256))
            {
                _logger.Info($"[Upgrade] {check.TaskId} 包已存在且校验一致，跳过下载");
                return finalPath;
            }
            if (File.Exists(finalPath))
            {
                File.Delete(finalPath);
            }

            for (var attempt = 1; attempt <= DownloadMaxAttempts; attempt++)
            {
                try
                {
                    var ok = await DownloadOnceAsync(check, partPath, token);
                    if (!ok) continue;

                    File.Move(partPath, finalPath, true);
                    if (VerifySha256(finalPath, check.Sha256))
                    {
                        _logger.Info($"[Upgrade] {check.TaskId} 下载完成并通过 SHA-256 校验");
                        return finalPath;
                    }

                    _logger.Warning($"[Upgrade] {check.TaskId} SHA-256 校验不符（第 {attempt} 次），删除重下");
                    File.Delete(finalPath);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[Upgrade] {check.TaskId} 下载异常（第 {attempt} 次）：{ex.Message}");
                }
            }

            return null;
        }

        private async Task<bool> DownloadOnceAsync(UpgradeCheckData check, string partPath, CancellationToken token)
        {
            var offset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

            using var request = new HttpRequestMessage(HttpMethod.Get, check.PackageUrl);
            if (offset > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
                _logger.Info($"[Upgrade] {check.TaskId} 断点续传：从 {offset} 字节继续");
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(30 * 60_000);
            using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.Warning($"[Upgrade] {check.TaskId} 下载响应异常：HTTP {(int)response.StatusCode}");
                return false;
            }

            long total;
            bool appending;
            if ((int)response.StatusCode == 206)
            {
                // Content-Range: bytes {start}-{end}/{total}，Length 即资源总长度
                total = response.Content.Headers.ContentRange?.Length ?? check.Size;
                appending = true;
            }
            else
            {
                // 服务端不支持 Range（返回 200）→ 整包重下
                if (offset > 0)
                {
                    _logger.Info($"[Upgrade] {check.TaskId} 服务端不支持 Range，整包重下");
                }
                total = response.Content.Headers.ContentLength ?? check.Size;
                appending = false;
            }

            lock (_stateLock)
            {
                _totalBytes = total > 0 ? total : check.Size;
                _downloadedBytes = appending ? offset : 0;
            }

            var speedLimitKBps = Math.Max(_settings.Upgrade?.DownloadSpeedLimitKBps ?? 0, 0);
            await using var source = await response.Content.ReadAsStreamAsync(cts.Token);
            await using var target = new FileStream(partPath, appending ? FileMode.Append : FileMode.Create, FileAccess.Write);

            var buffer = new byte[81920];
            var stopwatch = Stopwatch.StartNew();
            long bytesThisSecond = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cts.Token)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                Interlocked.Add(ref _downloadedBytes, read);
                bytesThisSecond += read;

                if (speedLimitKBps > 0)
                {
                    var elapsed = stopwatch.ElapsedMilliseconds;
                    var limitBytesPerSec = speedLimitKBps * 1024L;
                    if (elapsed >= 0 && bytesThisSecond >= limitBytesPerSec && elapsed < 1000)
                    {
                        var sleepMs = (int)(1000 - elapsed);
                        if (sleepMs > 0) await Task.Delay(sleepMs, cts.Token);
                        stopwatch.Restart();
                        bytesThisSecond = 0;
                    }
                    else if (elapsed >= 1000)
                    {
                        stopwatch.Restart();
                        bytesThisSecond = 0;
                    }
                }

                if (_totalBytes > 0)
                {
                    lock (_stateLock)
                    {
                        _progress = 100.0 * Volatile.Read(ref _downloadedBytes) / _totalBytes;
                    }
                }
            }

            return true;
        }

        private static bool VerifySha256(string filePath, string expectedSha256)
        {
            if (string.IsNullOrEmpty(expectedSha256)) return false;
            try
            {
                using var stream = File.OpenRead(filePath);
                using var sha = System.Security.Cryptography.SHA256.Create();
                var actual = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
                return string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        // ---------- 应用（交给独立 Updater 进程） ----------

        private void ApplyUpgrade(UpgradeCheckData check, string packagePath)
        {
            var updaterPath = Path.Combine(_baseDir, UpdaterFileName);
            if (!File.Exists(updaterPath))
            {
                _logger.Warning($"[Upgrade] {check.TaskId} 缺少 {UpdaterFileName}，保持待应用状态");
                SetPhase(UpgradePhases.Ready, $"新版本已就绪，缺少 {UpdaterFileName}");
                return;
            }

            var taskDir = Path.Combine(_updatesDir, Sanitize(check.TaskId));
            var job = new
            {
                taskId = check.TaskId,
                version = check.Version,
                mainExePath = Environment.ProcessPath,
                mainProcessName = Process.GetCurrentProcess().ProcessName,
                packagePath,
                sha256 = check.Sha256,
                verifyTimeoutSec = 60
            };
            var jobPath = Path.Combine(taskDir, "job.json");
            File.WriteAllText(jobPath, JsonSerializer.Serialize(job, JsonOptions), Encoding.UTF8);

            SetPhase(UpgradePhases.Installing, $"开始应用新版本 {check.Version}");
            ReportStage(_serverConfigService.ResolveBaseUrl(), check, "install", "start");

            var startInfo = new ProcessStartInfo(updaterPath, $"--job=\"{jobPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(startInfo);

            _logger.Info($"[Upgrade] {check.TaskId} 已移交 Updater 进程，主程序退出");
            _exitGuard.AuthorizeAndShutdown("remote-upgrade");
        }

        // ---------- 结果上报 ----------

        private void ReportStage(string baseUrl, UpgradeCheckData check, string stage, string result, string message = null)
        {
            if (string.IsNullOrEmpty(baseUrl) || check == null) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    var payload = JsonSerializer.Serialize(new
                    {
                        deviceId = MachineId.Get(),
                        taskId = check.TaskId,
                        version = check.Version,
                        stage,
                        result,
                        errorCode = (string)null,
                        message,
                        durationMs = (long?)null
                    }, JsonOptions);

                    using var cts = new CancellationTokenSource(5000);
                    using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                    await HttpClient.PostAsync($"{baseUrl}/api/terminal/upgrade/report", content, cts.Token);
                }
                catch (Exception ex)
                {
                    _logger.Debug($"[Upgrade] 结果上报失败（{stage}/{result}）：{ex.Message}");
                }
            });
        }

        // ---------- 升级后自检（主程序以 --post-upgrade-verify 启动时调用） ----------

        /// <summary>
        /// 升级后自检：写 verify-{taskId}.ok 标记文件并上报 verify/success。
        /// 由 MainForm 在 HTTP 服务启动成功后调用；未带参数时无操作。
        /// </summary>
        public static void CompletePostUpgradeVerify(Settings settings, Logger logger)
        {
            try
            {
                var taskId = Environment.GetCommandLineArgs()
                    .Where(a => a.StartsWith("--post-upgrade-verify=", StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Substring("--post-upgrade-verify=".Length))
                    .FirstOrDefault();

                if (string.IsNullOrEmpty(taskId)) return;

                var updatesDir = Path.Combine(AppContext.BaseDirectory, "updates");
                Directory.CreateDirectory(updatesDir);
                var okPath = Path.Combine(updatesDir, $"verify-{taskId}.ok");
                File.WriteAllText(okPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                logger.Info($"[Upgrade] 升级后自检通过，已写入 {Path.GetFileName(okPath)}");

                var baseUrl = new ServerConfigService(settings, logger).ResolveBaseUrl();
                if (!string.IsNullOrEmpty(baseUrl))
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var payload = JsonSerializer.Serialize(new
                            {
                                deviceId = MachineId.Get(),
                                taskId,
                                version = typeof(UpgradeService).Assembly.GetName().Version?.ToString(3),
                                stage = "verify",
                                result = "success"
                            }, JsonOptions);
                            using var cts = new CancellationTokenSource(5000);
                            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                            await HttpClient.PostAsync($"{baseUrl}/api/terminal/upgrade/report", content, cts.Token);
                        }
                        catch (Exception ex)
                        {
                            // 升级后自检结果上报失败会被管理端视为「未回执」而重复下发任务，
                            // 属于必须留痕的控制路径，不能静默吞掉
                            logger?.Warning($"[Upgrade] 升级后自检结果上报失败：{ex.Message}");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                logger?.Error("[Upgrade] 升级后自检标记失败", ex);
            }
        }

        private static string Sanitize(string id)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                id = id.Replace(c, '_');
            }
            return id;
        }

        private static async Task SafeDelayAsync(int ms, CancellationToken token)
        {
            try { await Task.Delay(ms, token); } catch (OperationCanceledException) { }
        }

        public void Dispose()
        {
            try
            {
                _cts?.Cancel();
                _loop?.Wait(2000);
                _cts?.Dispose();
                _trigger?.Dispose();
            }
            catch
            {
                // 退出时忽略释放异常
            }
        }
    }
}