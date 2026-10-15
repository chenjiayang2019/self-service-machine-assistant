using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using ThisDLL.Core.Models;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Reporting
{
    /// <summary>
    /// 状态上报服务：定时采集系统与硬件模块状态并上报管理端。
    /// - 上报频率/开关读取自 Settings.Reporting（保存即热生效，无需重启）
    /// - 上报周期默认 1 分钟；单轮失败后重试 2 次，仍失败则写入本地 JSONL 离线队列，恢复后按序补传
    /// - 连接状态切换（断开/恢复）通过 ConnectionChanged 事件对外通知，供 UI 弹右下角提示
    /// - 管理端响应 nextIntervalSec 可临时覆盖上报周期
    /// </summary>
    public sealed class StatusReportService : IDisposable
    {
        private const string QueueFileName = "report-queue.jsonl";
        private const string StateFileName = "report-state.json";
        private const int CatchUpBatchSize = 50;

        /// <summary>单轮上报失败后的重试次数（共 1 + N 次尝试）</summary>
        private const int ReportRetries = 2;

        /// <summary>重试间隔（毫秒），须能容纳在 1 分钟上报周期内</summary>
        private const int RetryDelayMs = 3000;

        // 直连控制中心，禁用系统代理：经代理发出的请求是「绝对 URI」形式，部分服务端会按页面路径处理并 302，
        // 导致上报静默失败（管理端永远收不到执行结果，任务会被反复下发）。控制面流量也不应经过终端上的代理软件。
        private static readonly HttpClient HttpClient = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
        };

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly ServerConfigService _serverConfigService;
        private readonly List<IHardwareStatusProvider> _providers;
        private readonly string _dataDir;
        private readonly ManualResetEventSlim _trigger = new(false);

        private CancellationTokenSource _cts;
        private Task _loop;
        private long _seq;
        private int _consecutiveFailures;
        private DateTime? _lastSuccessTime;

        /// <summary>与控制中心的连接状态：-1=未知 0=断开 1=连接（仅在已配置上报地址时维护）</summary>
        private int _connectionState = -1;

        /// <summary>
        /// 与控制中心的连接状态变化回调：true=已恢复连接，false=已断开。
        /// 仅在状态发生切换时触发一次（重连成功后才会再次提示），供 UI 弹右下角提示。
        /// </summary>
        public event Action<bool> ConnectionChanged;

        public StatusReportService(Settings settings, Logger logger,
            ServerConfigService serverConfigService, IEnumerable<IHardwareStatusProvider> providers)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _serverConfigService = serverConfigService ?? throw new ArgumentNullException(nameof(serverConfigService));
            _providers = providers?.ToList() ?? new List<IHardwareStatusProvider>();
            _dataDir = Path.Combine(AppContext.BaseDirectory, "data");

            LoadSeqState();
        }

        public void Start()
        {
            if (_loop != null) return;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _logger.Info($"[Report] 状态上报服务已启动（Enabled={_settings.Reporting?.Enabled}, IntervalSec={_settings.Reporting?.IntervalSec}）");
        }

        /// <summary>立即触发一次上报（配置保存后调用）</summary>
        public void TriggerNow()
        {
            _trigger.Set();
        }

        /// <summary>上报服务运行状态（供 /report/status 查询）</summary>
        public object GetStatus()
        {
            var reporting = _settings.Reporting;
            return new
            {
                enabled = reporting?.Enabled ?? false,
                intervalSec = reporting?.IntervalSec ?? 60,
                deviceId = MachineId.Get(),
                lastSuccessTime = _lastSuccessTime,
                connected = _connectionState == 1,
                consecutiveFailures = _consecutiveFailures,
                queueLength = CountQueue(),
                baseUrl = _serverConfigService.ResolveBaseUrl(),
                providers = _providers.Select(p => p.ModuleName).ToList()
            };
        }

        // ---------- 连接状态 ----------

        /// <summary>
        /// 更新与控制中心的连接状态；仅在状态切换时回调一次。
        /// 启动后首次即成功不提示（属正常态）；其余由连通切到断开、由断开恢复到连通都会提示。
        /// </summary>
        private void UpdateConnectionState(bool connected)
        {
            var target = connected ? 1 : 0;
            var previous = Interlocked.Exchange(ref _connectionState, target);
            if (previous == target) return;
            if (previous == -1 && connected) return;

            _logger.Info(connected
                ? "[Report] 已恢复与控制中心的连接"
                : "[Report] 已断开与控制中心的连接");

            try
            {
                ConnectionChanged?.Invoke(connected);
            }
            catch (Exception ex)
            {
                _logger.Debug($"[Report] 连接状态回调异常（已忽略）：{ex.Message}");
            }
        }

        // ---------- 主循环 ----------

        private async Task RunLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var intervalMs = GetIntervalSec() * 1000;
                var triggered = false;
                try
                {
                    triggered = _trigger.Wait(intervalMs, token);
                    _trigger.Reset();
                    if (token.IsCancellationRequested) break;

                    if (_settings.Reporting?.Enabled != true)
                    {
                        continue;
                    }

                    // 手动触发时稍作等待，合并短时间内的多次触发
                    if (triggered)
                    {
                        await Task.Delay(500, token);
                    }

                    await CollectAndSendAsync(token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("[Report] 上报循环异常", ex);
                    await SafeDelayAsync(5000, token);
                }
            }
        }

        private int GetIntervalSec()
        {
            var interval = _settings.Reporting?.IntervalSec ?? 60;
            return interval < 10 ? 10 : interval;
        }

        private async Task CollectAndSendAsync(CancellationToken token)
        {
            var report = BuildReport();
            var json = JsonSerializer.Serialize(report, JsonOptions);
            var baseUrl = _serverConfigService.ResolveBaseUrl();

            // 每轮最多补传 50 条历史数据
            var catchUpOk = true;
            if (CountQueue() > 0)
            {
                catchUpOk = await FlushQueueAsync(baseUrl, token);
            }

            var success = await PostReportAsync(baseUrl, json, token);

            // 单轮上报失败后最多重试 2 次（抵抗瞬时网络抖动，避免误判断线）
            for (var attempt = 0; !success && attempt < ReportRetries; attempt++)
            {
                if (token.IsCancellationRequested) break;
                await SafeDelayAsync(RetryDelayMs, token);
                if (token.IsCancellationRequested) break;
                _logger.Debug($"[Report] 上报失败，第 {attempt + 1}/{ReportRetries} 次重试…");
                success = await PostReportAsync(baseUrl, json, token);
            }

            if (success)
            {
                Interlocked.Exchange(ref _consecutiveFailures, 0);
                _lastSuccessTime = DateTime.Now;
                SaveSeqState();
            }
            else
            {
                var failures = Interlocked.Increment(ref _consecutiveFailures);
                Enqueue(json);
                _logger.Warning($"[Report] 上报失败（连续第 {failures} 次，已重试 {ReportRetries} 次），已入离线队列（当前 {CountQueue()} 条）");
            }

            // 仅在已配置上报地址时维护连接状态并对外提示（未配置控制中心时不打扰用户）
            if (!string.IsNullOrEmpty(baseUrl))
            {
                UpdateConnectionState(success);
            }

            if (!catchUpOk)
            {
                _logger.Warning("[Report] 历史数据补传未全部完成，剩余队列下轮继续");
            }
        }

        private StatusReport BuildReport()
        {
            var report = new StatusReport
            {
                DeviceId = MachineId.Get(),
                DeviceName = _settings.Reporting?.DeviceName ?? "",
                AppVersion = typeof(StatusReportService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
                Timestamp = DateTime.Now,
                Seq = Interlocked.Increment(ref _seq)
            };

            foreach (var provider in _providers)
            {
                try
                {
                    report.Modules.Add(provider.Collect());
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[Report] 采集器 {provider.ModuleName} 异常：{ex.Message}");
                    report.Modules.Add(new ReportModuleStatus
                    {
                        Name = provider.ModuleName,
                        Status = "error",
                        Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                    });
                }
            }

            return report;
        }

        private async Task<bool> PostReportAsync(string baseUrl, string json, CancellationToken token)
        {
            if (string.IsNullOrEmpty(baseUrl))
            {
                return false;
            }

            try
            {
                var timeoutMs = Math.Max(_settings.Reporting?.TimeoutMs ?? 5000, 5000);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(timeoutMs);

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await HttpClient.PostAsync($"{baseUrl}/api/terminal/status/report", content, cts.Token);
                var ok = response.IsSuccessStatusCode;

                if (ok)
                {
                    // 管理端可下发 nextIntervalSec 覆盖周期（本周期内生效）
                    try
                    {
                        var body = await response.Content.ReadAsStringAsync(cts.Token);
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("nextIntervalSec", out var n) && n.ValueKind == JsonValueKind.Number)
                        {
                            var next = n.GetInt32();
                            if (next >= 10 && next <= 3600)
                            {
                                _settings.Reporting.IntervalSec = next;
                            }
                        }
                    }
                    catch
                    {
                        // 响应体解析失败不影响上报成功判定
                    }
                }

                return ok;
            }
            catch (Exception ex)
            {
                _logger.Debug($"[Report] POST 失败：{ex.Message}");
                return false;
            }
        }

        // ---------- 离线队列 ----------

        private string QueuePath => Path.Combine(_dataDir, QueueFileName);
        private string StatePath => Path.Combine(_dataDir, StateFileName);

        private void Enqueue(string json)
        {
            try
            {
                Directory.CreateDirectory(_dataDir);
                File.AppendAllText(QueuePath, json + Environment.NewLine, Encoding.UTF8);
                TrimQueue();
            }
            catch (Exception ex)
            {
                _logger.Error("[Report] 写入离线队列失败", ex);
            }
        }

        private int CountQueue()
        {
            try
            {
                return File.Exists(QueuePath) ? File.ReadAllLines(QueuePath).Count(l => l.Trim().Length > 0) : 0;
            }
            catch
            {
                return 0;
            }
        }

        private void TrimQueue()
        {
            var max = Math.Max(_settings.Reporting?.OfflineQueueMax ?? 1000, 100);
            var lines = File.ReadAllLines(QueuePath).Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count <= max) return;

            // 超限丢弃最旧
            var dropped = lines.Count - max;
            File.WriteAllLines(QueuePath, lines.Skip(dropped), Encoding.UTF8);
            _logger.Warning($"[Report] 离线队列超限，丢弃最旧 {dropped} 条");
        }

        private async Task<bool> FlushQueueAsync(string baseUrl, CancellationToken token)
        {
            try
            {
                if (!File.Exists(QueuePath)) return true;
                var lines = File.ReadAllLines(QueuePath).Where(l => l.Trim().Length > 0).ToList();
                if (lines.Count == 0) return true;

                var batch = lines.Take(CatchUpBatchSize).ToList();
                var remaining = lines.Skip(batch.Count).ToList();

                foreach (var line in batch)
                {
                    if (!await PostReportAsync(baseUrl, line, token))
                    {
                        remaining.InsertRange(0, batch.GetRange(batch.IndexOf(line), batch.Count - batch.IndexOf(line)));
                        break;
                    }
                }

                File.WriteAllLines(QueuePath, remaining, Encoding.UTF8);
                return remaining.Count == 0;
            }
            catch (Exception ex)
            {
                _logger.Error("[Report] 补传离线队列异常", ex);
                return false;
            }
        }

        // ---------- 序号持久化 ----------

        private void LoadSeqState()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                if (doc.RootElement.TryGetProperty("seq", out var s) && s.ValueKind == JsonValueKind.Number)
                {
                    _seq = s.GetInt64();
                }
            }
            catch
            {
                // 状态文件损坏则从 0 重新计数
            }
        }

        private void SaveSeqState()
        {
            try
            {
                Directory.CreateDirectory(_dataDir);
                File.WriteAllText(StatePath,
                    JsonSerializer.Serialize(new { seq = _seq }, JsonOptions), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                _logger.Debug($"[Report] 序号持久化失败：{ex.Message}");
            }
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