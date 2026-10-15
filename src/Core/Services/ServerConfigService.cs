using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;

namespace ThisDLL.Core.Services
{
    /// <summary>服务器配置读取结果</summary>
    public sealed class ServerConfigDto
    {
        public string IntranetUrl { get; set; } = "";
        public string ExtranetUrl { get; set; } = "";
        public string Channel { get; set; } = "auto";
        public bool ReportingEnabled { get; set; }
        public int ReportIntervalSec { get; set; } = 60;
        /// <summary>终端显示名称（随状态上报发送）</summary>
        public string DeviceName { get; set; } = "";
    }

    /// <summary>单个地址的连通性探测结果</summary>
    public sealed class ConnectivityProbeResult
    {
        public string Url { get; set; }
        public bool Configured { get; set; } = true;
        public bool Reachable { get; set; }
        public long LatencyMs { get; set; }
        public int HttpStatus { get; set; }
        public string Error { get; set; }
    }

    /// <summary>一键连通性验证结果</summary>
    public sealed class VerifyOutcome
    {
        public bool Passed { get; set; }
        public string Message { get; set; }
        public ConnectivityProbeResult Intranet { get; set; }
        public ConnectivityProbeResult Extranet { get; set; }
        /// <summary>验证通过时下发的一次性令牌，保存时校验</summary>
        public string VerifyToken { get; set; }
    }

    /// <summary>
    /// 服务器地址配置服务：读取、一键连通性验证（验证通过才可保存）
    /// </summary>
    public sealed class ServerConfigService
    {
        private const int VerifyTokenTtlMinutes = 5;
        private const string HealthPath = "/api/health";

        // 直连控制中心，禁用系统代理（与 StatusReportService 同理：绝对 URI 形式会被部分服务端误判为页面路径）
        private static readonly HttpClient HttpClient = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<string, PendingVerification> _pendingVerifications = new();

        public ServerConfigService(Settings settings, Logger logger)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public ServerConfigDto GetConfig()
        {
            return new ServerConfigDto
            {
                IntranetUrl = _settings.ServerConfig?.IntranetUrl ?? "",
                ExtranetUrl = _settings.ServerConfig?.ExtranetUrl ?? "",
                Channel = _settings.ServerConfig?.Channel ?? "auto",
                ReportingEnabled = _settings.Reporting?.Enabled ?? false,
                ReportIntervalSec = _settings.Reporting?.IntervalSec ?? 60,
                DeviceName = _settings.Reporting?.DeviceName ?? ""
            };
        }

        /// <summary>
        /// 保存终端显示名称（随状态上报发送）。不校验连通性，可单独修改，保存后立即生效。
        /// </summary>
        public (bool Success, string Message) SaveReportName(string deviceName)
        {
            var name = (deviceName ?? "").Trim();
            if (name.Length > 64)
            {
                return (false, "名称长度不能超过 64 个字符");
            }

            _settings.Reporting ??= new ReportingSettings();
            _settings.Reporting.DeviceName = name;
            _settings.Save();

            _logger.Info($"[ServerConfig] 上报名称已保存（{(string.IsNullOrEmpty(name) ? "已清空" : name)}）");
            return (true, string.IsNullOrEmpty(name) ? "名称已清空" : "名称已保存并生效");
        }

        /// <summary>
        /// 解析当前使用的服务基地址（按通道策略：auto=内网优先、外网兜底）。
        /// 供状态上报、远程升级等服务每次调用前获取。
        /// </summary>
        public string ResolveBaseUrl()
        {
            var cfg = _settings.ServerConfig;
            if (cfg == null) return null;

            var intranet = (cfg.IntranetUrl ?? "").Trim().TrimEnd('/');
            var extranet = (cfg.ExtranetUrl ?? "").Trim().TrimEnd('/');

            return cfg.Channel?.ToLowerInvariant() switch
            {
                "intranet" => intranet,
                "extranet" => extranet,
                _ => !string.IsNullOrEmpty(intranet) ? intranet : extranet
            };
        }

        /// <summary>对内网/外网地址分别探测 /api/health，全部非空地址可达才算通过</summary>
        public async Task<VerifyOutcome> VerifyAsync(string intranetUrl, string extranetUrl)
        {
            intranetUrl = Normalize(intranetUrl);
            extranetUrl = Normalize(extranetUrl);

            var outcome = new VerifyOutcome();

            if (string.IsNullOrEmpty(intranetUrl) && string.IsNullOrEmpty(extranetUrl))
            {
                outcome.Message = "请至少配置一个服务器地址";
                return outcome;
            }

            outcome.Intranet = await ProbeIfConfiguredAsync(intranetUrl);
            outcome.Extranet = await ProbeIfConfiguredAsync(extranetUrl);

            var results = new List<ConnectivityProbeResult>();
            if (outcome.Intranet != null) results.Add(outcome.Intranet);
            if (outcome.Extranet != null) results.Add(outcome.Extranet);

            outcome.Passed = results.Count > 0 && results.All(r => r.Reachable);

            if (outcome.Passed)
            {
                CleanupExpiredTokens();
                var token = Guid.NewGuid().ToString("N");
                _pendingVerifications[token] = new PendingVerification
                {
                    IntranetUrl = intranetUrl,
                    ExtranetUrl = extranetUrl,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(VerifyTokenTtlMinutes)
                };
                outcome.VerifyToken = token;
                _logger.Info($"[ServerConfig] 连通性验证通过（{Describe(intranetUrl, "内网")}，{Describe(extranetUrl, "外网")}）");
            }
            else
            {
                outcome.Message = "存在不可达的服务器地址，请检查网络或地址配置";
                _logger.Warning($"[ServerConfig] 连通性验证未通过（{Describe(intranetUrl, "内网")}，{Describe(extranetUrl, "外网")}）");
            }

            return outcome;
        }

        /// <summary>保存配置（服务端强制：必须携带有效的一次性验证令牌且地址一致）</summary>
        public (bool Success, string Message) Save(string intranetUrl, string extranetUrl, int? reportIntervalSec, string verifyToken)
        {
            intranetUrl = Normalize(intranetUrl);
            extranetUrl = Normalize(extranetUrl);

            if (string.IsNullOrEmpty(verifyToken) || !_pendingVerifications.TryRemove(verifyToken, out var pending))
            {
                return (false, "保存前必须先完成连通性验证");
            }

            if (pending.ExpiresAt < DateTime.UtcNow)
            {
                return (false, "验证结果已过期，请重新验证");
            }

            if (!string.Equals(pending.IntranetUrl, intranetUrl, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(pending.ExtranetUrl, extranetUrl, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "服务器地址已变更，请重新验证后再保存");
            }

            if (reportIntervalSec.HasValue && (reportIntervalSec.Value < 10 || reportIntervalSec.Value > 3600))
            {
                return (false, "上报频率需在 10~3600 秒之间");
            }

            _settings.ServerConfig ??= new ServerConfigSettings();
            _settings.ServerConfig.IntranetUrl = intranetUrl;
            _settings.ServerConfig.ExtranetUrl = extranetUrl;

            if (reportIntervalSec.HasValue)
            {
                _settings.Reporting ??= new ReportingSettings();
                _settings.Reporting.IntervalSec = reportIntervalSec.Value;
            }

            _settings.Save();

            _logger.Info($"[ServerConfig] 配置已保存（{Describe(intranetUrl, "内网")}，{Describe(extranetUrl, "外网")}，" +
                         $"上报频率={(reportIntervalSec?.ToString() ?? "未修改")}s）");
            return (true, "配置已保存并生效");
        }

        private async Task<ConnectivityProbeResult> ProbeIfConfiguredAsync(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            if (!IsValidHttpUrl(url))
            {
                return new ConnectivityProbeResult
                {
                    Url = url,
                    Configured = true,
                    Reachable = false,
                    Error = "地址格式不正确（需为 http:// 或 https:// 开头的完整地址）"
                };
            }

            return await ProbeAsync(url);
        }

        private async Task<ConnectivityProbeResult> ProbeAsync(string url)
        {
            var result = new ConnectivityProbeResult { Url = url, Configured = true };
            var timeoutMs = _settings.Reporting?.TimeoutMs ?? 5000;
            if (timeoutMs <= 0) timeoutMs = 5000;

            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}{HealthPath}");
                using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

                stopwatch.Stop();
                result.LatencyMs = stopwatch.ElapsedMilliseconds;
                result.HttpStatus = (int)response.StatusCode;
                result.Reachable = response.IsSuccessStatusCode;
                if (!result.Reachable)
                {
                    result.Error = $"HTTP {result.HttpStatus}";
                }
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                result.LatencyMs = stopwatch.ElapsedMilliseconds;
                result.Error = $"连接超时（>{timeoutMs}ms）";
            }
            catch (HttpRequestException ex)
            {
                stopwatch.Stop();
                result.LatencyMs = stopwatch.ElapsedMilliseconds;
                result.Error = ex.Message;
            }

            _logger.Info($"[ServerConfig] 探测 {url}{HealthPath} → " +
                         (result.Reachable ? $"连通（{result.LatencyMs}ms）" : $"不可达（{result.Error}）"));
            return result;
        }

        private static string Normalize(string url)
        {
            return (url ?? "").Trim().TrimEnd('/');
        }

        private static string Describe(string url, string label)
        {
            return string.IsNullOrEmpty(url) ? $"{label}=未配置" : $"{label}={url}";
        }

        private static bool IsValidHttpUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private void CleanupExpiredTokens()
        {
            var now = DateTime.UtcNow;
            foreach (var kvp in _pendingVerifications)
            {
                if (kvp.Value.ExpiresAt < now)
                {
                    _pendingVerifications.TryRemove(kvp.Key, out _);
                }
            }
        }

        private sealed class PendingVerification
        {
            public string IntranetUrl { get; set; }
            public string ExtranetUrl { get; set; }
            public DateTime ExpiresAt { get; set; }
        }
    }
}