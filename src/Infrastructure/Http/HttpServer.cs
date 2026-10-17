using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Threading;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Core.Models;
using ThisDLL.Infrastructure.Handlers;
using ThisDLL.Infrastructure.Reporting;
using ThisDLL.Infrastructure.Camera.Engine;
using ThisDLL.Infrastructure.Camera.Plugin;
using ThisDLL.Infrastructure.Plugin;

namespace ThisDLL.Infrastructure.Http
{
    public class HttpServer : IDisposable
    {
        #region Constants

        private const int DefaultTargetFps = 25;
        private const int MaxConcurrentRequests = 10;
        private const int DefaultLogCount = 100;
        private const int MaxRequestBodySize = 10 * 1024 * 1024;
        private const int BufferSize = 8192;

        private const string HtmlContentType = "text/html; charset=utf-8";
        private const string JsonContentType = "application/json; charset=utf-8";
        private const string MjpegContentType = "multipart/x-mixed-replace; boundary=frame";
        private const string JpegContentType = "image/jpeg";
        private const string FrameBoundary = "--frame\r\n";
        private const string ApiKeyHeader = "Api-Key";

        #endregion

        #region Static Fields

        private static readonly JsonSerializerOptions CamelCaseOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        private static readonly JsonSerializerOptions PascalCaseOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        private static readonly byte[] FrameBoundaryBytes = Encoding.ASCII.GetBytes(FrameBoundary);
        private static readonly byte[] ContentTypeHeader = Encoding.ASCII.GetBytes("Content-Type: image/jpeg\r\n");
        private static readonly byte[] ContentLengthHeader = Encoding.ASCII.GetBytes("Content-Length: ");

        private static readonly Dictionary<string, List<string>> TypeKeywords = new()
        {
            { "摄像头", new List<string> { "摄像头", "Camera", "USB Video", "Webcam", "视频设备", "Video" } },
            { "USB设备", new List<string> { "USB", "USB Device" } }
        };

        private static readonly Dictionary<string, string> TypeNameMapping = new()
        {
            { "摄像头", "Camera" },
            { "USB设备", "USB" }
        };

        #endregion

        #region Instance Fields

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly DeviceManager _deviceManager;
        private readonly SystemInfoProvider _systemInfoProvider;
        private readonly ServerConfigService _serverConfigService;
        private StatusReportService _reportService;
        private readonly UpgradeService _upgradeService;
        private readonly SemaphoreSlim _requestSemaphore;
        private readonly int _frameIntervalMs;
        private readonly Dictionary<string, IDeviceHandler> _deviceHandlers;
        private readonly ConcurrentDictionary<string, RouteHandler> _routeCache;
        private readonly ConcurrentQueue<RequestMetric> _requestMetrics;
        private readonly object _metricsLock;

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private WebSocketServer _webSocketServer;
        private ICameraHandler _cameraHandler;
        private readonly CameraPluginHost _pluginHost;
        private ThisDLL.Infrastructure.RemoteConfig.RemoteConfigService _remoteConfigService;
        private readonly AppPluginHost _appPluginHost;
        private bool _disposed;
        private long _totalRequests;
        private long _failedRequests;
        private DateTime _startTime;

        private delegate Task RouteHandler(HttpListenerContext context, string path);

        #endregion

        #region Constructor

        public HttpServer(Settings settings, Logger logger, DeviceManager deviceManager,
            ServerConfigService serverConfigService = null,
            StatusReportService reportService = null,
            UpgradeService upgradeService = null,
            AppPluginHost appPluginHost = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _deviceManager = deviceManager;
            _serverConfigService = serverConfigService ?? new ServerConfigService(_settings, _logger);
            _reportService = reportService;
            _upgradeService = upgradeService;
            _appPluginHost = appPluginHost;
            _systemInfoProvider = new SystemInfoProvider();
            _requestSemaphore = new SemaphoreSlim(MaxConcurrentRequests);
            _frameIntervalMs = 1000 / DefaultTargetFps;
            _routeCache = new ConcurrentDictionary<string, RouteHandler>();
            _requestMetrics = new ConcurrentQueue<RequestMetric>();
            _metricsLock = new object();

            if (_deviceManager != null)
            {
                // 摄像头引擎开关：Legacy（一期实现）| Plugin（二期插件化，settings.xml CameraEngine 切换）
                ICameraHandler cameraHandler;
                if (string.Equals(_settings.CameraEngine, "Plugin", StringComparison.OrdinalIgnoreCase))
                {
                    var pluginHost = new CameraPluginHost(_logger);
                    pluginHost.Load();
                    cameraHandler = new CameraPluginHandler(
                        _logger, _deviceManager, pluginHost, _settings.HttpPort, _frameIntervalMs);
                    _pluginHost = pluginHost;
                    _logger.Info($"[Camera] Plugin engine enabled with {pluginHost.LoadedCount} plugin(s)");
                }
                else
                {
                    cameraHandler = new CameraDeviceHandler(_logger, _deviceManager, _settings.HttpPort, _frameIntervalMs);
                    _pluginHost = null;
                }

                _cameraHandler = cameraHandler;

                _deviceHandlers = new Dictionary<string, IDeviceHandler>
                {
                    ["Camera"] = _cameraHandler
                };

                _webSocketServer = new WebSocketServer(_settings.HttpPort, _logger, _cameraHandler);
            }
            else
            {
                _deviceHandlers = new Dictionary<string, IDeviceHandler>();
                _webSocketServer = null;
                _pluginHost = null;
            }

            InitializeRouteCache();
        }

        #endregion

        #region Properties

        /// <summary>摄像头处理器（供状态上报等组件获取摄像头运行状态；Legacy 与 Plugin 引擎共用接口）</summary>
        public ICameraHandler CameraHandler => _cameraHandler;

        /// <summary>
        /// 注入状态上报服务（程序集装配顺序：HttpServer 先构造并创建 CameraHandler，
        /// StatusReportService 依赖 CameraHandler，构造完成后回调注入）。
        /// </summary>
        public void SetReportService(StatusReportService reportService)
        {
            _reportService = reportService;
        }

        /// <summary>
        /// 注入远程配置服务（供本机管理页「连接配置 → 终端配置」读取已生效的下发配置）。
        /// 装配顺序：HttpServer 先构造，RemoteConfigService 随后创建并回调注入。
        /// </summary>
        public void SetRemoteConfigService(ThisDLL.Infrastructure.RemoteConfig.RemoteConfigService remoteConfigService)
        {
            _remoteConfigService = remoteConfigService;
        }

        #endregion

        #region Route Cache

        private void InitializeRouteCache()
        {
            _routeCache["GET:/"] = HandleIndexRequestAsync;
            _routeCache["GET:/index.html"] = HandleIndexRequestAsync;
            _routeCache["GET:/devices"] = HandleDevicesRequestAsync;
            _routeCache["POST:/device/start"] = HandleDeviceStartAsync;
            _routeCache["POST:/device/stop"] = HandleDeviceStopAsync;
            _routeCache["GET:/system/info"] = HandleSystemInfoRequestAsync;
            _routeCache["GET:/system/logs"] = HandleSystemLogsRequestAsync;
            _routeCache["GET:/system/errors"] = HandleSystemErrorsRequestAsync;
            _routeCache["GET:/system/server-config"] = HandleServerConfigGetAsync;
            _routeCache["POST:/system/server-config/verify"] = HandleServerConfigVerifyAsync;
            _routeCache["POST:/system/server-config"] = HandleServerConfigSaveAsync;
            _routeCache["POST:/system/report-name"] = HandleReportNameSaveAsync;
            _routeCache["GET:/report/status"] = HandleReportStatusAsync;
            _routeCache["GET:/upgrade/status"] = HandleUpgradeStatusAsync;
            _routeCache["POST:/upgrade/check-now"] = HandleUpgradeCheckNowAsync;
            _routeCache["GET:/camera/plugins"] = HandleCameraPluginsAsync;
            _routeCache["GET:/camera/plugin-menu"] = HandleCameraPluginMenuAsync;
            _routeCache["POST:/camera/plugins/reload"] = HandleCameraPluginsReloadAsync;
            _routeCache["POST:/camera/plugins/open-folder"] = HandleCameraPluginsOpenFolderAsync;
            _routeCache["GET:/system/settings"] = HandleSystemSettingsGetAsync;
            _routeCache["POST:/system/settings"] = HandleSystemSettingsSaveAsync;
            // 本机已生效的控制中心下发配置（管理页「连接配置 → 终端配置」）
            _routeCache["GET:/system/remote-config"] = HandleRemoteConfigStatusAsync;
            // 一键重置：清除本机已生效的下发覆盖，回落本地配置（管理页「连接配置 → 终端配置」）
            _routeCache["POST:/system/remote-config/reset"] = HandleRemoteConfigResetAsync;
            // 摄像头设置 schema（静态精确路由：必须在 stream/options 前缀分支之前命中，否则会被当成 deviceId）
            _routeCache["GET:/stream/options/schema"] = HandleStreamOptionsSchemaAsync;
        }

        #endregion

        #region Server Control

        public void Start()
        {
            if (_cts != null) return;

            _cts = new CancellationTokenSource();
            _listener = new HttpListener();
            _startTime = DateTime.Now;

            TryStartListener();

            _webSocketServer?.Start();
            Task.Run(() => ListenAsync(_cts.Token));
        }

        private void TryStartListener()
        {
            _listener.Prefixes.Add($"http://localhost:{_settings.HttpPort}/");

            try
            {
                _listener.Start();
                _logger.Info($"HTTP Server started on port {_settings.HttpPort}");
            }
            catch (HttpListenerException)
            {
                _settings.HttpPort++;
                _listener.Prefixes.Clear();
                _listener.Prefixes.Add($"http://localhost:{_settings.HttpPort}/");
                _listener.Start();
                _logger.Info($"HTTP Server started on port {_settings.HttpPort} (fallback)");
            }
        }

        public void Stop()
        {
            _cts?.Cancel();
            _listener?.Stop();
            _webSocketServer?.Stop();
            _cameraHandler?.StopAll();
            _cts?.Dispose();
            _cts = null;
        }

        public ServerStatistics GetStatistics()
        {
            var uptime = DateTime.Now - _startTime;
            var avgResponseTime = CalculateAverageResponseTime();

            return new ServerStatistics
            {
                Uptime = uptime,
                TotalRequests = Interlocked.Read(ref _totalRequests),
                FailedRequests = Interlocked.Read(ref _failedRequests),
                AverageResponseTimeMs = avgResponseTime,
                ActiveConnections = MaxConcurrentRequests - _requestSemaphore.CurrentCount
            };
        }

        private double CalculateAverageResponseTime()
        {
            double total = 0;
            int count = 0;

            foreach (var metric in _requestMetrics)
            {
                total += metric.DurationMs;
                count++;
            }

            return count > 0 ? total / count : 0;
        }

        #endregion

        #region Request Handling

        private async Task ListenAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var context = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequestAsync(context), token);
                }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.Error("[HTTP Listen] Error", ex);
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context)
        {
            await _requestSemaphore.WaitAsync();
            var sw = Stopwatch.StartNew();
            Interlocked.Increment(ref _totalRequests);

            try
            {
                var path = context.Request.Url.AbsolutePath.Trim('/');
                var pathLower = path.ToLowerInvariant();
                var method = context.Request.HttpMethod;
                var routeKey = $"{method}:/{pathLower}";

                if (_routeCache.TryGetValue(routeKey, out var handler))
                {
                    await handler(context, path);
                    return;
                }

                if (await TryHandleDynamicRoute(context, path, pathLower))
                    return;

                if (!ValidateApiKey(context.Request) && pathLower != "favicon.ico")
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                        new { status = "error", message = "Invalid API Key" });
                    return;
                }

                await SendJsonResponseAsync(context, HttpStatusCode.NotFound,
                    new { status = "error", message = "Endpoint not found" });
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failedRequests);
                _logger.Error($"[API Error] Path: {context.Request.Url.AbsolutePath}", ex);
                await SendJsonResponseAsync(context, HttpStatusCode.InternalServerError,
                    new { status = "error", message = "Internal server error" });
            }
            finally
            {
                sw.Stop();
                RecordMetric(context.Request.Url.AbsolutePath, sw.ElapsedMilliseconds);
                _logger.Debug($"[API] {context.Request.HttpMethod} {context.Request.Url.AbsolutePath} - {sw.ElapsedMilliseconds}ms");
                _requestSemaphore.Release();
            }
        }

        private void RecordMetric(string path, long durationMs)
        {
            _requestMetrics.Enqueue(new RequestMetric
            {
                Path = path,
                DurationMs = durationMs,
                Timestamp = DateTime.Now
            });

            while (_requestMetrics.Count > 1000)
            {
                _requestMetrics.TryDequeue(out _);
            }
        }

        private async Task<bool> TryHandleDynamicRoute(HttpListenerContext context, string path, string pathLower)
        {
            if (pathLower.StartsWith("stream/options"))
            {
                await HandleStreamOptionsRequestAsync(context, path);
                return true;
            }

            if (pathLower.StartsWith("stream/detection"))
            {
                await HandleDetectionResultRequestAsync(context, path);
                return true;
            }

            if (context.Request.HttpMethod == "GET" && pathLower.StartsWith("camera/plugins/"))
            {
                var sub = path.Substring("camera/plugins/".Length);
                if (sub.EndsWith("/config", StringComparison.OrdinalIgnoreCase))
                {
                    await HandlePluginConfigGetAsync(context,
                        Uri.UnescapeDataString(sub.Substring(0, sub.Length - "/config".Length)));
                }
                else
                {
                    await HandleCameraPluginDetailAsync(context, Uri.UnescapeDataString(sub));
                }
                return true;
            }

            if (context.Request.HttpMethod == "POST" && pathLower.StartsWith("camera/plugins/") &&
                pathLower.EndsWith("/config"))
            {
                var providerId = path.Substring("camera/plugins/".Length,
                    path.Length - "camera/plugins/".Length - "/config".Length);
                await HandlePluginConfigPostAsync(context, Uri.UnescapeDataString(providerId));
                return true;
            }

            // 滤镜图片库：GET /overlay/images、POST /overlay/images?name=、GET|DELETE /overlay/images/{id}
            if (pathLower.StartsWith("overlay/images"))
            {
                await HandleOverlayImageRequestAsync(context, path);
                return true;
            }

            // 应用插件私有配置：GET|POST plugins/{pluginId}/config（需 Api-Key）
            if (pathLower.StartsWith("plugins/") && pathLower.EndsWith("/config") &&
                (context.Request.HttpMethod == "GET" || context.Request.HttpMethod == "POST"))
            {
                var pluginId = path.Substring("plugins/".Length,
                    path.Length - "plugins/".Length - "/config".Length);
                pluginId = Uri.UnescapeDataString(pluginId);
                if (context.Request.HttpMethod == "GET")
                {
                    await HandleAppPluginConfigGetAsync(context, pluginId);
                }
                else
                {
                    await HandleAppPluginConfigPostAsync(context, pluginId);
                }
                return true;
            }

            // 插件静态文件（设置页等）：GET plugins/{providerId}/{file}
            if (context.Request.HttpMethod == "GET" && pathLower.StartsWith("plugins/"))
            {
                await HandlePluginFileAsync(context, path.Substring("plugins/".Length));
                return true;
            }

            if (pathLower.StartsWith("stream/"))
            {
                await HandleStreamRequestAsync(context, path.Substring(7));
                return true;
            }

            return false;
        }

        #endregion

        #region Static Route Handlers

        private async Task HandleIndexRequestAsync(HttpListenerContext context, string path)
        {
            try
            {
                var htmlPath = FindIndexFile();

                if (htmlPath != null)
                {
                    var html = await File.ReadAllTextAsync(htmlPath);
                    // 注入管理 API 密钥：控制台页面不再硬编码密钥，改由服务端替换占位符。
                    // 密钥经 JS 字符串转义，防止引号/反斜杠破坏页面脚本；为空时不替换（页面回落空串，接口 401）。
                    var apiKey = _settings.ApiKey ?? string.Empty;
                    if (apiKey.Length > 0)
                    {
                        var escaped = apiKey
                            .Replace("\\", "\\\\")
                            .Replace("'", "\\'")
                            .Replace("\"", "\\\"")
                            .Replace("\r", string.Empty)
                            .Replace("\n", string.Empty);
                        html = html.Replace("__INJECT_API_KEY__", escaped);
                    }
                    var buffer = Encoding.UTF8.GetBytes(html);
                    context.Response.ContentType = HtmlContentType;
                    context.Response.ContentLength64 = buffer.Length;
                    await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                }
                else
                {
                    await SendNotFoundAsync(context, "Index file not found");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("[Index Request] Error", ex);
                await SendInternalErrorAsync(context);
            }
            context.Response.Close();
        }

        private async Task HandleDevicesRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var resultDevices = new List<DeviceInfo>();

            // 插件引擎：设备以插件自己枚举的结果为准（DeviceID = providerId::physicalId，所见即可开）
            if (_pluginHost != null)
            {
                foreach (var pd in _pluginHost.EnumerateDevices())
                {
                    var deviceId = $"{pd.ProviderId}::{pd.PhysicalId}";
                    resultDevices.Add(new DeviceInfo
                    {
                        DeviceID = deviceId,
                        Name = string.IsNullOrEmpty(pd.Name) ? deviceId : pd.Name,
                        Status = "OK",
                        ConnectionType = "Camera",
                        HardwareID = pd.HardwareId,
                        Description = pd.ProviderId,
                        Provider = pd.ProviderId,
                        SettingsPage = _pluginHost.GetSettingsPage(pd.ProviderId),
                        IsEnabled = true
                    });
                }
            }

            // WMI 兜底：Legacy 引擎全量；插件引擎下去重（已被插件覆盖的设备不再重复列出）
            if (_deviceManager != null)
            {
                var filteredDevices = FilterDevices(_deviceManager.GetAllDevices());
                foreach (var device in filteredDevices)
                {
                    device.ConnectionType = NormalizeDeviceType(device.ConnectionType);

                    if (_pluginHost != null && resultDevices.Any(p =>
                            !string.IsNullOrEmpty(p.HardwareID) && !string.IsNullOrEmpty(device.DeviceID) &&
                            (device.DeviceID.Equals(p.HardwareID, StringComparison.OrdinalIgnoreCase) ||
                             device.DeviceID.StartsWith(p.HardwareID, StringComparison.OrdinalIgnoreCase))))
                    {
                        continue; // 已被插件设备覆盖
                    }

                    resultDevices.Add(device);
                }
            }
            else if (_pluginHost == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new List<object>(), message = "Device manager not available" }, useCamelCase: false);
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = resultDevices }, useCamelCase: false);
        }

        private async Task HandleDeviceStartAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_deviceManager == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.ServiceUnavailable,
                    new { status = "error", message = "Device manager not available" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                if (!doc.RootElement.TryGetProperty("deviceId", out var devId) || string.IsNullOrEmpty(devId.GetString()))
                {
                    await SendBadRequestAsync(context, "deviceId is required");
                    return;
                }

                var deviceId = devId.GetString();
                var connectionType = DetermineDeviceType(deviceId);

                if (_deviceHandlers.TryGetValue(connectionType, out var handler))
                {
                    var result = handler.Start(deviceId);
                    if (result.Success)
                    {
                        var streamUrl = BuildStreamUrl(deviceId);
                        await SendJsonResponseAsync(context, HttpStatusCode.OK,
                            new { status = "success", deviceId, deviceType = connectionType, streamUrl });
                    }
                    else
                    {
                        await SendBadRequestAsync(context, result.Message);
                    }
                }
                else
                {
                    await SendNotFoundAsync(context, $"No handler for device type: {connectionType}");
                }
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("Error starting device", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleDeviceStopAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_deviceManager == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.ServiceUnavailable,
                    new { status = "error", message = "Device manager not available" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                if (!doc.RootElement.TryGetProperty("deviceId", out var devId) || string.IsNullOrEmpty(devId.GetString()))
                {
                    await SendBadRequestAsync(context, "deviceId is required");
                    return;
                }

                var deviceId = devId.GetString();
                var connectionType = DetermineDeviceType(deviceId);

                if (_deviceHandlers.TryGetValue(connectionType, out var handler))
                {
                    var result = handler.Stop(deviceId);
                    await SendJsonResponseAsync(context, result.Success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                        result.Success
                            ? new { status = "success", message = "Device stopped", deviceId }
                            : new { status = "error", message = result.Message });
                }
                else
                {
                    await SendNotFoundAsync(context, $"No handler for device type: {connectionType}");
                }
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("Error stopping device", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleServerConfigGetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = _serverConfigService.GetConfig() });
        }

        private async Task HandleServerConfigVerifyAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                string intranetUrl = null, extranetUrl = null;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        intranetUrl = doc.RootElement.TryGetProperty("intranetUrl", out var i) ? i.GetString() : null;
                        extranetUrl = doc.RootElement.TryGetProperty("extranetUrl", out var e) ? e.GetString() : null;
                    }
                }

                var outcome = await _serverConfigService.VerifyAsync(intranetUrl, extranetUrl);

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = outcome.Passed ? "success" : "error",
                    message = outcome.Message,
                    data = new
                    {
                        passed = outcome.Passed,
                        intranet = outcome.Intranet,
                        extranet = outcome.Extranet,
                        verifyToken = outcome.VerifyToken
                    }
                });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("[ServerConfig] Verify error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleServerConfigSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                var intranetUrl = doc.RootElement.TryGetProperty("intranetUrl", out var i) ? i.GetString() : null;
                var extranetUrl = doc.RootElement.TryGetProperty("extranetUrl", out var e) ? e.GetString() : null;
                var verifyToken = doc.RootElement.TryGetProperty("verifyToken", out var t) ? t.GetString() : null;

                int? reportIntervalSec = null;
                if (doc.RootElement.TryGetProperty("reportIntervalSec", out var ri) && ri.ValueKind == JsonValueKind.Number)
                {
                    reportIntervalSec = ri.GetInt32();
                }

                var (success, message) = _serverConfigService.Save(intranetUrl, extranetUrl, reportIntervalSec, verifyToken);

                if (success)
                {
                    // 配置保存成功后立即触发一次上报（服务器地址/频率变更即时生效）
                    _reportService?.TriggerNow();
                }

                await SendJsonResponseAsync(context, success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                    new { status = success ? "success" : "error", message });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("[ServerConfig] Save error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleReportNameSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                var deviceName = doc.RootElement.TryGetProperty("deviceName", out var n) ? n.GetString() : null;

                var (success, message) = _serverConfigService.SaveReportName(deviceName);

                if (success)
                {
                    // 名称变更后立即触发一次上报，管理端尽快看到新名称
                    _reportService?.TriggerNow();
                }

                await SendJsonResponseAsync(context, success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                    new { status = success ? "success" : "error", message });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("[ServerConfig] Save report name error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleReportStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_reportService == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { enabled = false, reason = "report service not initialized" } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = _reportService.GetStatus() });
        }

        private async Task HandleUpgradeStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_upgradeService == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { phase = "idle", reason = "upgrade service not initialized" } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = _upgradeService.GetStatus() });
        }

        private async Task HandleUpgradeCheckNowAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_upgradeService == null)
            {
                await SendBadRequestAsync(context, "Upgrade service not initialized");
                return;
            }

            _upgradeService.CheckNow();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", message = "Version check triggered" });
        }

        private async Task HandleCameraPluginsAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var engine = string.Equals(_settings.CameraEngine, "Plugin", StringComparison.OrdinalIgnoreCase)
                ? "Plugin" : "Legacy";
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    engine,
                    pluginsRoot = _pluginHost?.PluginsRoot,
                    plugins = _pluginHost?.GetPluginInfos() ?? Array.Empty<CameraPluginInfo>()
                }
            });
        }

        private async Task HandleCameraPluginsReloadAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            _pluginHost.Reload();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = new { engine = "Plugin", loaded = _pluginHost.LoadedCount } });
        }

        private async Task HandleCameraPluginMenuAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var items = _pluginHost?.GetMenuItems() ?? Array.Empty<object>();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = items });
        }

        private async Task HandleCameraPluginsOpenFolderAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                // Legacy 模式下同样可用（便于先部署插件再切换引擎）
                var dir = _pluginHost?.PluginsRoot
                          ?? Path.Combine(AppContext.BaseDirectory, "plugins", "cameras");
                Directory.CreateDirectory(dir);

                System.Diagnostics.Process.Start("explorer.exe", dir);
                _logger.Info($"[Camera] Opened plugin folder in Explorer: {dir}");

                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { path = dir } });
            }
            catch (Exception ex)
            {
                _logger.Error("[Camera] Open plugin folder failed", ex);
                await SendJsonResponseAsync(context, HttpStatusCode.InternalServerError,
                    new { status = "error", message = ex.Message });
            }
        }

        private async Task HandleCameraPluginDetailAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            if (string.IsNullOrWhiteSpace(providerId))
            {
                await SendBadRequestAsync(context, "providerId is required");
                return;
            }

            var detail = _pluginHost.GetPluginDetail(providerId);
            if (detail == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.NotFound,
                    new { status = "error", message = $"Plugin not found: {providerId}" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = detail });
        }

        private async Task HandlePluginFileAsync(HttpListenerContext context, string path)
        {
            var slash = path.IndexOf('/');
            if (slash <= 0 || slash >= path.Length - 1)
            {
                await SendNotFoundAsync(context, "Plugin file not found");
                return;
            }

            var providerId = Uri.UnescapeDataString(path.Substring(0, slash));
            var fileName = Uri.UnescapeDataString(path.Substring(slash + 1));

            // 静态资源与 /stream/ 同级公开（本机 localhost 场景），不要求 Api-Key
            // 先试摄像头插件目录，未命中再试通用应用插件目录（应用插件不影响摄像头分支）
            string filePath = null;
            var resolved = false;
            if (_pluginHost != null && _pluginHost.TryGetPluginFile(providerId, fileName, out filePath))
            {
                resolved = true;
            }
            else if (_appPluginHost != null && _appPluginHost.TryGetPluginFile(providerId, fileName, out filePath))
            {
                resolved = true;
            }

            if (!resolved)
            {
                await SendNotFoundAsync(context, $"Plugin file not found: {providerId}/{fileName}");
                return;
            }

            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                var contentType = ext switch
                {
                    ".html" or ".htm" => "text/html; charset=utf-8",
                    ".js" => "application/javascript; charset=utf-8",
                    ".json" => "application/json; charset=utf-8",
                    ".css" => "text/css; charset=utf-8",
                    ".svg" => "image/svg+xml",
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    _ => "application/octet-stream"
                };

                var buffer = await File.ReadAllBytesAsync(filePath);
                context.Response.ContentType = contentType;
                context.Response.ContentLength64 = buffer.Length;
                // 设置页等 HTML 不允许缓存：插件升级后必须立即看到新页面
                if (ext == ".html" || ext == ".htm")
                {
                    context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                }
                await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            catch (Exception ex)
            {
                _logger.Error($"[PluginFile] 读取插件文件失败：{providerId}/{fileName}", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        private async Task HandlePluginConfigGetAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            var json = _pluginHost.GetPluginConfigJson(providerId);
            if (json == null)
            {
                // 未创建过私有配置：返回空对象，由插件设置页提供默认值
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = System.Text.Json.JsonDocument.Parse(json).RootElement.Clone() });
        }

        private async Task HandlePluginConfigPostAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = System.Text.Json.JsonDocument.Parse(body); // 校验 JSON 合法性
                var pretty = System.Text.Json.JsonSerializer.Serialize(
                    doc.RootElement.Clone(),
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                _pluginHost.SavePluginConfigJson(providerId, pretty);
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", message = "配置已保存，下一帧生效" });
            }
            catch (System.Text.Json.JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (InvalidOperationException ex)
            {
                await SendNotFoundAsync(context, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.Error($"[PluginConfig] 保存失败：{providerId}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleAppPluginConfigGetAsync(HttpListenerContext context, string pluginId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_appPluginHost == null)
            {
                await SendBadRequestAsync(context, "App plugin host disabled");
                return;
            }

            var json = _appPluginHost.GetPluginConfigJson(pluginId);
            if (json == null)
            {
                // 未创建过私有配置：返回空对象，由插件设置页提供默认值
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = System.Text.Json.JsonDocument.Parse(json).RootElement.Clone() });
        }

        private async Task HandleAppPluginConfigPostAsync(HttpListenerContext context, string pluginId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_appPluginHost == null)
            {
                await SendBadRequestAsync(context, "App plugin host disabled");
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = System.Text.Json.JsonDocument.Parse(body); // 校验 JSON 合法性
                var pretty = System.Text.Json.JsonSerializer.Serialize(
                    doc.RootElement.Clone(),
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                _appPluginHost.SavePluginConfigJson(pluginId, pretty);
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", message = "配置已保存，稍后自动生效" });
            }
            catch (System.Text.Json.JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (InvalidOperationException ex)
            {
                await SendNotFoundAsync(context, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.Error($"[AppPluginConfig] 保存失败：{pluginId}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleRemoteConfigStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                if (_remoteConfigService == null)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                    {
                        status = "success",
                        data = new
                        {
                            enabled = false,
                            message = "远程配置服务未初始化",
                            mainItems = new Dictionary<string, object>(),
                            pluginItems = new Dictionary<string, object>()
                        }
                    });
                    return;
                }

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = _remoteConfigService.GetAppliedSnapshot()
                });
            }
            catch (Exception ex)
            {
                _logger.Error("[RemoteConfig] 读取下发配置快照失败", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>一键重置：清除本机已生效的全部下发覆盖（回落本地配置）</summary>
        private async Task HandleRemoteConfigResetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                if (_remoteConfigService == null)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.OK,
                        new { status = "error", message = "远程配置服务未初始化" });
                    return;
                }

                _remoteConfigService.ResetRemoteOverrides();
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    message = "已清除本机下发覆盖，回落本地配置（若控制中心仍在下发，下个拉取周期会重新应用）",
                    data = _remoteConfigService.GetAppliedSnapshot()
                });
            }
            catch (Exception ex)
            {
                _logger.Error("[RemoteConfig] 一键重置失败", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleSystemSettingsGetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    httpPort = _settings.HttpPort,
                    apiKey = _settings.ApiKey,
                    enableCors = _settings.EnableCors,
                    autoStart = _settings.AutoStart,
                    autoOpenBrowser = _settings.AutoOpenBrowser,
                    isKioskMode = _settings.IsKioskMode,
                    kioskAddress = _settings.KioskAddress ?? "",
                    deviceTypes = _settings.DeviceTypes ?? new List<string>(),
                    upgrade = new
                    {
                        enabled = _settings.Upgrade?.Enabled ?? false,
                        checkIntervalMin = _settings.Upgrade?.CheckIntervalMin ?? 30,
                        downloadSpeedLimitKBps = _settings.Upgrade?.DownloadSpeedLimitKBps ?? 0
                    },
                    notification = new
                    {
                        showConnectionToast = _settings.Notification?.ShowConnectionToast ?? true
                    }
                }
            });
        }

        private async Task HandleSystemSettingsSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (!root.TryGetProperty("httpPort", out var portEl) || !portEl.TryGetInt32(out var httpPort) ||
                    httpPort < 1 || httpPort > 65535)
                {
                    await SendBadRequestAsync(context, "httpPort 需为 1~65535 的整数");
                    return;
                }

                var apiKey = root.TryGetProperty("apiKey", out var keyEl) ? keyEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    await SendBadRequestAsync(context, "apiKey 不能为空");
                    return;
                }

                var isKioskMode = root.TryGetProperty("isKioskMode", out var kioskEl) && kioskEl.ValueKind == JsonValueKind.True;
                var kioskAddress = root.TryGetProperty("kioskAddress", out var addrEl) ? (addrEl.GetString() ?? "").Trim() : "";
                if (isKioskMode)
                {
                    if (string.IsNullOrEmpty(kioskAddress) ||
                        !Uri.TryCreate(kioskAddress.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? kioskAddress : "http://" + kioskAddress,
                            UriKind.Absolute, out var uri) ||
                        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    {
                        await SendBadRequestAsync(context, "启用全屏访问时，kioskAddress 需为有效的 http/https 地址");
                        return;
                    }
                }

                var deviceTypes = new List<string>();
                if (root.TryGetProperty("deviceTypes", out var typesEl) && typesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in typesEl.EnumerateArray())
                    {
                        var v = t.GetString();
                        if (!string.IsNullOrWhiteSpace(v)) deviceTypes.Add(v);
                    }
                }
                if (deviceTypes.Count == 0)
                {
                    await SendBadRequestAsync(context, "请至少选择一个设备类型");
                    return;
                }

                var portChanged = httpPort != _settings.HttpPort;
                var autoStart = root.TryGetProperty("autoStart", out var asEl) && asEl.ValueKind == JsonValueKind.True;

                _settings.HttpPort = httpPort;
                _settings.ApiKey = apiKey;
                if (root.TryGetProperty("enableCors", out var corsEl)) _settings.EnableCors = corsEl.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("autoOpenBrowser", out var aobEl)) _settings.AutoOpenBrowser = aobEl.ValueKind == JsonValueKind.True;
                _settings.IsKioskMode = isKioskMode;
                _settings.KioskAddress = kioskAddress;
                _settings.DeviceTypes = deviceTypes.Distinct().ToList();

                // 远程升级配置（选填段，缺省保持不变；升级服务下一检测周期读取新值）
                var upgradeChanged = false;
                if (root.TryGetProperty("upgrade", out var upgradeEl) && upgradeEl.ValueKind == JsonValueKind.Object)
                {
                    _settings.Upgrade ??= new UpgradeSettings();
                    if (upgradeEl.TryGetProperty("enabled", out var upEnabledEl))
                    {
                        _settings.Upgrade.Enabled = upEnabledEl.ValueKind == JsonValueKind.True;
                        upgradeChanged = true;
                    }
                    if (upgradeEl.TryGetProperty("checkIntervalMin", out var upIntervalEl) &&
                        upIntervalEl.TryGetInt32(out var upInterval) && upInterval >= 1 && upInterval <= 1440)
                    {
                        _settings.Upgrade.CheckIntervalMin = upInterval;
                        upgradeChanged = true;
                    }
                    if (upgradeEl.TryGetProperty("downloadSpeedLimitKBps", out var upSpeedEl) &&
                        upSpeedEl.TryGetInt32(out var upSpeed) && upSpeed >= 0 && upSpeed <= 102400)
                    {
                        _settings.Upgrade.DownloadSpeedLimitKBps = upSpeed;
                        upgradeChanged = true;
                    }
                }

                // 开机自启：写注册表并持久化
                _settings.SetAutoStart(autoStart);

                // 通知提示配置（选填段，缺省保持不变）
                if (root.TryGetProperty("notification", out var notificationEl) && notificationEl.ValueKind == JsonValueKind.Object)
                {
                    _settings.Notification ??= new NotificationSettings();
                    if (notificationEl.TryGetProperty("showConnectionToast", out var toastEl))
                    {
                        _settings.Notification.ShowConnectionToast = toastEl.ValueKind == JsonValueKind.True;
                    }
                }

                _settings.Save();

                _logger.Info($"[Settings] 已通过管理控制台更新设置（portChanged={portChanged}, autoStart={autoStart}, upgradeChanged={upgradeChanged}）");

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = new
                    {
                        restartRequired = portChanged,
                        message = portChanged ? "已保存。HTTP 端口修改将在重启程序后生效。" : "已保存并生效。"
                    }
                });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                _logger.Error("[Settings] Save error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleSystemInfoRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var queryString = context.Request.Url.Query;

            if (string.IsNullOrEmpty(queryString) || !queryString.StartsWith("?name="))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.BadRequest,
                    new { status = "error", message = "Missing required parameter: name", available = _systemInfoProvider.GetAvailableNames() });
                return;
            }

            var requestedInfo = Uri.UnescapeDataString(queryString.Substring(6));

            try
            {
                var result = _systemInfoProvider.GetInfo(requestedInfo);
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = result });
            }
            catch (ArgumentException ex)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.BadRequest,
                    new { status = "error", message = ex.Message, available = _systemInfoProvider.GetAvailableNames() });
            }
        }

        private async Task HandleSystemLogsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            var logs = _logger.GetRecentLogs(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = logs.Count, data = logs });
        }

        private async Task HandleSystemErrorsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            var errors = _logger.GetErrors(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = errors.Count, data = errors });
        }

        #endregion

        #region Stream Handlers

        private async Task HandleStreamOptionsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var deviceId = DecodeDeviceIdFromPath(path, "stream/options/");
            if (deviceId == null)
            {
                await SendBadRequestAsync(context, "Device ID is required");
                return;
            }

            var method = context.Request.HttpMethod;

            if (method == "GET")
            {
                var options = _cameraHandler.GetStreamOptions(deviceId);
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = options });
            }
            else if (method == "POST" || method == "PUT")
            {
                try
                {
                    var body = await ReadRequestBodyAsync(context);

                    // 键集白名单 + 类型/范围校验：已移除或未知参数必须显式报错，
                    // 否则 System.Text.Json 会静默丢弃，形成「保存成功但其实没生效」的假象。
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        await SendBadRequestAsync(context, "Invalid options format（需为 JSON 对象）");
                        return;
                    }

                    var posted = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        posted[property.Name] = property.Value;
                    }

                    if (!CameraOptionsSchema.TryValidate(posted,
                            name => OverlayImageCache.ResolvePath(name) != null,
                            out var errors, out var unknownKeys))
                    {
                        await SendJsonResponseAsync(context, HttpStatusCode.BadRequest, new
                        {
                            status = "error",
                            message = unknownKeys.Count > 0 ? "包含已移除或未知参数" : "参数校验失败",
                            data = new { unknownKeys, errors }
                        });
                        return;
                    }

                    var options = JsonSerializer.Deserialize<StreamOptions>(body, CamelCaseOptions);
                    if (options == null)
                    {
                        await SendBadRequestAsync(context, "Invalid options format");
                        return;
                    }

                    _cameraHandler.UpdateStreamOptions(deviceId, options);
                    await SendJsonResponseAsync(context, HttpStatusCode.OK,
                        new { status = "success", message = "Stream options updated", data = options });
                }
                catch (JsonException ex)
                {
                    await SendBadRequestAsync(context, $"JSON 解析失败：{ex.Message}");
                }
                catch (Exception ex)
                {
                    _logger.Error("[Stream Options] Error", ex);
                    await SendJsonResponseAsync(context, HttpStatusCode.InternalServerError,
                        new { status = "error", message = ex.Message });
                }
            }
            else
            {
                await SendMethodNotAllowedAsync(context);
            }
        }

        private async Task HandleDetectionResultRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var deviceId = DecodeDeviceIdFromPath(path, "stream/detection/");

            if (deviceId == null)
            {
                var allResults = _cameraHandler.GetAllDetectionResults();
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = allResults });
            }
            else
            {
                var result = _cameraHandler.GetDetectionResult(deviceId);
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = result });
            }
        }

        private async Task HandleStreamRequestAsync(HttpListenerContext context, string deviceIdBase64)
        {
            var deviceId = DecodeDeviceIdFromPath("stream/" + deviceIdBase64, "stream/");
            if (deviceId == null)
            {
                context.Response.StatusCode = 400;
                context.Response.Close();
                return;
            }

            try
            {
                context.Response.ContentType = MjpegContentType;
                context.Response.StatusCode = 200;
                context.Response.SendChunked = true;

                var responseStream = context.Response.OutputStream;

                while (!_cts.IsCancellationRequested)
                {
                    var frameData = _cameraHandler.GetLatestFrame(deviceId);

                    if (frameData != null && frameData.Length > 0)
                    {
                        await WriteFrameAsync(responseStream, frameData);
                    }

                    await Task.Delay(_frameIntervalMs);
                }
            }
            catch (HttpListenerException) { }
            catch (IOException) { }
            catch (Exception ex)
            {
                _logger.Error("[Stream Request] Error", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        private static async Task WriteFrameAsync(Stream stream, byte[] frameData)
        {
            await stream.WriteAsync(FrameBoundaryBytes, 0, FrameBoundaryBytes.Length);
            await stream.WriteAsync(ContentTypeHeader, 0, ContentTypeHeader.Length);
            await stream.WriteAsync(ContentLengthHeader, 0, ContentLengthHeader.Length);
            
            var lengthBytes = Encoding.ASCII.GetBytes(frameData.Length.ToString());
            await stream.WriteAsync(lengthBytes, 0, lengthBytes.Length);
            await stream.WriteAsync(new byte[] { 13, 10, 13, 10 }, 0, 4);
            
            await stream.WriteAsync(frameData, 0, frameData.Length);
            await stream.FlushAsync();
        }

        #endregion

        #region Helper Methods

        private bool ValidateApiKey(HttpListenerRequest request)
        {
            var apiKey = request.Headers[ApiKeyHeader];
            return !string.IsNullOrEmpty(apiKey) && apiKey == _settings.ApiKey;
        }

        private List<DeviceInfo> FilterDevices(List<DeviceInfo> allDevices)
        {
            var deviceTypes = _settings.DeviceTypes;
            if (deviceTypes == null || deviceTypes.Count == 0)
                return new List<DeviceInfo>();

            var keywords = deviceTypes
                .Where(t => TypeKeywords.ContainsKey(t))
                .SelectMany(t => TypeKeywords[t])
                .Select(k => k.ToLowerInvariant())
                .ToHashSet();

            if (keywords.Count == 0)
                return new List<DeviceInfo>();

            return allDevices.Where(d =>
            {
                var searchText = $"{d.Name} {d.Description} {d.DeviceID} {d.ConnectionType}".ToLowerInvariant();
                return keywords.Any(k => searchText.Contains(k));
            }).ToList();
        }

        private static string NormalizeDeviceType(string deviceType)
        {
            if (string.IsNullOrEmpty(deviceType)) return "Unknown";
            return TypeNameMapping.TryGetValue(deviceType, out var normalized) ? normalized : deviceType;
        }

        private string DetermineDeviceType(string deviceId)
        {
            // 插件引擎：直连格式（providerId::physicalId）或硬件 ID 能被插件路由 → Camera
            if (_pluginHost != null && _pluginHost.TryResolveForDevice(deviceId, out _, out _))
            {
                return "Camera";
            }

            var searchText = deviceId.ToLowerInvariant();
            
            if (_deviceManager != null)
            {
                var device = _deviceManager.GetDeviceInfo(deviceId);
                if (device != null)
                {
                    searchText = $"{device.Name} {device.Description} {device.ConnectionType} {device.DeviceID}".ToLowerInvariant();
                }
            }

            foreach (var type in TypeKeywords)
            {
                if (type.Value.Any(k => searchText.Contains(k.ToLowerInvariant())))
                {
                    return TypeNameMapping.TryGetValue(type.Key, out var mapped) ? mapped : type.Key;
                }
            }

            return "Unknown";
        }

        private string BuildStreamUrl(string deviceId)
        {
            var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(deviceId))
                .Replace("+", "-")
                .Replace("/", "_")
                .TrimEnd('=');
            return $"http://localhost:{_settings.HttpPort}/stream/{base64}";
        }

        private static string DecodeDeviceIdFromPath(string path, string prefix)
        {
            var prefixIndex = path.ToLowerInvariant().IndexOf(prefix.ToLowerInvariant());
            if (prefixIndex < 0) return null;

            var deviceIdBase64 = path.Substring(prefixIndex + prefix.Length);
            if (string.IsNullOrEmpty(deviceIdBase64)) return null;

            try
            {
                deviceIdBase64 = Uri.UnescapeDataString(deviceIdBase64);
                deviceIdBase64 = deviceIdBase64.Replace("-", "+").Replace("_", "/");
                var padding = 4 - (deviceIdBase64.Length % 4);
                if (padding != 4) deviceIdBase64 += new string('=', padding);
                return Encoding.UTF8.GetString(Convert.FromBase64String(deviceIdBase64));
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> ReadRequestBodyAsync(HttpListenerContext context)
        {
            using var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
            return await reader.ReadToEndAsync();
        }

        private static int GetCountFromQuery(string query, int defaultValue)
        {
            if (string.IsNullOrEmpty(query) || !query.Contains("count=")) return defaultValue;

            var countStr = query.Split("count=")[1].Split("&")[0];
            return int.TryParse(countStr, out var count) ? count : defaultValue;
        }

        private static void SafeCloseResponse(HttpListenerContext context)
        {
            try { context.Response.Close(); }
            catch { }
        }

        private static string FindIndexFile()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var currentDir = Environment.CurrentDirectory;

            var possiblePaths = new[]
            {
                Path.Combine(baseDir, "config", "index.html"),
                Path.Combine(baseDir, "index.html"),
                Path.Combine(currentDir, "config", "index.html"),
                Path.Combine(currentDir, "index.html")
            };

            return possiblePaths.FirstOrDefault(File.Exists);
        }

        #endregion

        #region Camera Options Schema & Overlay Image Library

        private const int MaxOverlayImageBytes = 4 * 1024 * 1024;

        /// <summary>摄像头设置 schema：分组控件 + 能力展示 + 检测器诊断（设置页据此渲染，杜绝前后端字段漂移）</summary>
        private async Task HandleStreamOptionsSchemaAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var detectors = GetDetectorStatusSafe();

            // 采集侧分辨率/帧率：优先取插件引擎聚合的真实设备能力；Legacy 引擎或查询失败回退默认值。
            var aggregated = _pluginHost?.GetAggregatedCapabilities();
            var captureResolutions = (aggregated != null && aggregated.Resolutions.Count > 0)
                ? aggregated.Resolutions.ToArray()
                : new[] { "640x480", "1280x720", "1920x1080" };
            var captureFpsOptions = (aggregated != null && aggregated.FpsOptions.Count > 0)
                ? aggregated.FpsOptions.ToArray()
                : new[] { 30, 25, 15 };

            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    version = CameraOptionsSchema.SchemaVersion,
                    groups = CameraOptionsSchema.BuildGroups(detectors.FaceCascadeLoaded),
                    capabilities = new
                    {
                        currentEngine = _settings.CameraEngine,
                        captureResolutions,
                        captureFpsOptions,
                        captureSideSwitchable = false,
                        note = aggregated != null
                            ? "分辨率取真实采集设备能力（多插件聚合并集），输出侧仍以软缩放实现"
                            : "分辨率以输出软缩放实现；采集侧分辨率由摄像头能力决定（能力查询不可用，已回退默认值）"
                    },
                    diagnostics = new
                    {
                        faceCascadeLoaded = detectors.FaceCascadeLoaded,
                        eyeCascadeLoaded = detectors.EyeCascadeLoaded,
                        qrAvailable = detectors.QrAvailable,
                        overlayDir = OverlayImageCache.Directory
                    }
                }
            });
        }

        /// <summary>检测器就绪状态（引擎未就绪时返回全 false，不抛异常）</summary>
        private DetectorStatus GetDetectorStatusSafe()
        {
            try
            {
                return _cameraHandler?.GetDetectorStatus() ?? new DetectorStatus();
            }
            catch
            {
                return new DetectorStatus();
            }
        }

        /// <summary>滤镜图片库统一入口（按方法与路径后缀分发）</summary>
        private async Task HandleOverlayImageRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            OverlayImageCache.EnsurePhysicalDirectory();

            var name = path.Length > "overlay/images".Length
                ? Uri.UnescapeDataString(path.Substring("overlay/images".Length).Trim('/'))
                : "";

            var method = context.Request.HttpMethod;

            if (method == "GET" && name.Length == 0)
            {
                await SendOverlayImageListAsync(context);
                return;
            }

            if (method == "GET" && name.Length > 0)
            {
                await SendOverlayImageFileAsync(context, name);
                return;
            }

            if (method == "POST" && name.Length == 0)
            {
                await HandleOverlayImageUploadAsync(context);
                return;
            }

            if (method == "DELETE" && name.Length > 0)
            {
                await DeleteOverlayImageAsync(context, name);
                return;
            }

            await SendMethodNotAllowedAsync(context);
        }

        /// <summary>图片库列表（供设置页选择叠加图片）</summary>
        private async Task SendOverlayImageListAsync(HttpListenerContext context)
        {
            var items = new List<object>();

            try
            {
                var files = Directory.Exists(OverlayImageCache.Directory)
                    ? Directory.GetFiles(OverlayImageCache.Directory, "*", SearchOption.TopDirectoryOnly)
                    : Array.Empty<string>();

                foreach (var file in files.OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var info = new FileInfo(file);
                    var (width, height) = OverlayImageCache.TryReadSize(file);
                    items.Add(new
                    {
                        id = info.Name,
                        name = info.Name,
                        sizeBytes = info.Length,
                        width,
                        height,
                        modifiedAt = info.LastWriteTime.ToString("s")
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"[Overlay] 读取图片库失败：{ex.Message}");
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = items });
        }

        /// <summary>回传图片原始字节（供设置页预览）</summary>
        private async Task SendOverlayImageFileAsync(HttpListenerContext context, string name)
        {
            var fullPath = OverlayImageCache.ResolvePath(name);
            if (fullPath == null)
            {
                await SendNotFoundAsync(context, "图片不存在");
                return;
            }

            try
            {
                var bytes = File.ReadAllBytes(fullPath);
                await SendBinaryResponseAsync(context, HttpStatusCode.OK, DetectImageContentType(bytes), bytes);
            }
            catch (Exception ex)
            {
                _logger.Error($"[Overlay] 读取图片失败：{name}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>上传叠加图片（raw body + ?name=，二进制安全、限长 4MB、按魔数判类型）</summary>
        private async Task HandleOverlayImageUploadAsync(HttpListenerContext context)
        {
            var name = Uri.UnescapeDataString(GetQueryValue(context.Request.Url?.Query, "name") ?? "");

            if (name.Length == 0)
            {
                await SendBadRequestAsync(context, "缺少图片名（请使用 ?name=logo.png）");
                return;
            }

            if (!OverlayImageCache.IsSafeName(name))
            {
                await SendBadRequestAsync(context, "图片名非法：仅允许字母数字与 . _ -，长度≤64，且不能是系统保留名");
                return;
            }

            if (context.Request.ContentLength64 > MaxOverlayImageBytes)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.RequestEntityTooLarge,
                    new { status = "error", message = $"图片超过 {MaxOverlayImageBytes / 1024 / 1024}MB 上限" });
                return;
            }

            byte[] bytes;
            try
            {
                bytes = await ReadRequestBodyBytesAsync(context, MaxOverlayImageBytes);
            }
            catch (InvalidOperationException ex)
            {
                await SendBadRequestAsync(context, ex.Message);
                return;
            }

            var contentType = DetectImageContentType(bytes);
            if (contentType != "image/png" && contentType != "image/jpeg" && contentType != "image/gif" &&
                contentType != "image/webp" && contentType != "image/bmp")
            {
                await SendBadRequestAsync(context, "仅支持 PNG/JPEG/GIF/WebP/BMP 图片（按文件内容判定）");
                return;
            }

            try
            {
                OverlayImageCache.EnsurePhysicalDirectory();
                var targetPath = Path.Combine(OverlayImageCache.Directory, name);
                File.WriteAllBytes(targetPath, bytes);

                var (width, height) = OverlayImageCache.TryReadSize(targetPath);
                _logger.Info($"[Overlay] 已保存叠加图片 {name}（{bytes.Length} 字节，{width}x{height}）");

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = new { id = name, name, sizeBytes = bytes.Length, width, height }
                });
            }
            catch (Exception ex)
            {
                _logger.Error($"[Overlay] 保存叠加图片失败：{name}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>删除叠加图片（被取流设备引用时返回 409）</summary>
        private async Task DeleteOverlayImageAsync(HttpListenerContext context, string name)
        {
            var fullPath = OverlayImageCache.ResolvePath(name);
            if (fullPath == null)
            {
                await SendNotFoundAsync(context, "图片不存在");
                return;
            }

            try
            {
                var activeIds = _cameraHandler?.GetActiveDeviceIds() ?? Array.Empty<string>();
                var inUse = activeIds.Any(id =>
                {
                    var options = _cameraHandler.GetStreamOptions(id);
                    return options != null &&
                           string.Equals(options.OverlayImageName, name, StringComparison.OrdinalIgnoreCase);
                });

                if (inUse)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.Conflict,
                        new { status = "error", message = "该图片正在被取流设备使用，请先取消叠加或停止设备" });
                    return;
                }

                File.Delete(fullPath);
                _logger.Info($"[Overlay] 已删除叠加图片 {name}");
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", message = "已删除" });
            }
            catch (Exception ex)
            {
                _logger.Error($"[Overlay] 删除叠加图片失败：{name}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>按魔数判定图片类型（上传与预览共用）</summary>
        private static string DetectImageContentType(byte[] bytes)
        {
            if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "image/png";
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "image/jpeg";
            if (bytes.Length >= 3 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F') return "image/gif";
            if (bytes.Length >= 12 && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return "image/webp";
            if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return "image/bmp";
            return "application/octet-stream";
        }

        /// <summary>读取请求体原始字节（二进制安全，用于图片上传）；超限抛 InvalidOperationException</summary>
        private static async Task<byte[]> ReadRequestBodyBytesAsync(HttpListenerContext context, int maxBytes)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];

            int read;
            while ((read = await context.Request.InputStream.ReadAsync(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    throw new InvalidOperationException($"请求体超过 {maxBytes} 字节上限");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }

        /// <summary>查询串取值（大小写不敏感）</summary>
        private static string GetQueryValue(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return null;

            foreach (var pair in query.TrimStart('?').Split('&'))
            {
                var index = pair.IndexOf('=');
                if (index <= 0) continue;
                if (string.Equals(pair.Substring(0, index), key, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Substring(index + 1);
                }
            }

            return null;
        }

        /// <summary>回传二进制响应（图片预览用）</summary>
        private async Task SendBinaryResponseAsync(HttpListenerContext context, HttpStatusCode statusCode, string contentType, byte[] bytes)
        {
            try
            {
                context.Response.ContentType = contentType;
                context.Response.ContentLength64 = bytes.Length;
                context.Response.StatusCode = (int)statusCode;
                context.Response.Headers["Cache-Control"] = "no-store";
                await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            }
            catch (Exception ex)
            {
                _logger.Error("[SendBinaryResponseAsync] Error", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        #endregion

        #region Response Helpers

        private async Task SendJsonResponseAsync(HttpListenerContext context, HttpStatusCode statusCode, object data, bool useCamelCase = true)
        {
            try
            {
                var options = useCamelCase ? CamelCaseOptions : PascalCaseOptions;
                var json = JsonSerializer.Serialize(data, options);
                var buffer = Encoding.UTF8.GetBytes(json);

                context.Response.ContentType = JsonContentType;
                context.Response.ContentLength64 = buffer.Length;
                context.Response.StatusCode = (int)statusCode;
                // 接口均为实时数据（如摄像头 schema/options）：禁止浏览器启发式缓存，避免升级后仍读到旧结果
                context.Response.Headers["Cache-Control"] = "no-store";
                await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            catch (Exception ex)
            {
                _logger.Error("[SendResponseAsync] Error", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        private Task SendBadRequestAsync(HttpListenerContext context, string message)
            => SendJsonResponseAsync(context, HttpStatusCode.BadRequest, new { status = "error", message });

        private Task SendNotFoundAsync(HttpListenerContext context, string message)
            => SendJsonResponseAsync(context, HttpStatusCode.NotFound, new { status = "error", message });

        private Task SendMethodNotAllowedAsync(HttpListenerContext context)
            => SendJsonResponseAsync(context, HttpStatusCode.MethodNotAllowed, new { status = "error", message = "Method not allowed" });

        private Task SendInternalErrorAsync(HttpListenerContext context)
            => SendJsonResponseAsync(context, HttpStatusCode.InternalServerError, new { status = "error", message = "Internal server error" });

        #endregion

        #region Request Models

        private class RequestMetric
        {
            public string Path { get; set; }
            public long DurationMs { get; set; }
            public DateTime Timestamp { get; set; }
        }

        public class ServerStatistics
        {
            public TimeSpan Uptime { get; set; }
            public long TotalRequests { get; set; }
            public long FailedRequests { get; set; }
            public double AverageResponseTimeMs { get; set; }
            public int ActiveConnections { get; set; }
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                Stop();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error stopping HTTP server during dispose", ex);
            }

            try
            {
                _requestSemaphore?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error disposing request semaphore", ex);
            }

            try
            {
                _webSocketServer?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error disposing WebSocket server", ex);
            }

            try
            {
                _cameraHandler?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error disposing camera handler", ex);
            }
        }

        #endregion
    }
}
