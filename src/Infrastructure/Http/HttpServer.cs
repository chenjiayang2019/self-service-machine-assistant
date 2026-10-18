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
using ThisDLL.Infrastructure.Http.Routing;
using RouteHandler = ThisDLL.Infrastructure.Http.Routing.HttpRouteHandler;

namespace ThisDLL.Infrastructure.Http
{
    public class HttpServer : IDisposable
    {
        #region Constants

        private const int DefaultTargetFps = 25;
        private const int MaxConcurrentRequests = 10;
        private const int MaxRequestBodySize = 10 * 1024 * 1024;
        private const int BufferSize = 8192;

        private const string HtmlContentType = "text/html; charset=utf-8";
        private const string JsonContentType = "application/json; charset=utf-8";
        private const string JpegContentType = "image/jpeg";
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
        // 按域拆分的路由模块（精确路由 + 前缀路由都由模块自己声明）
        private readonly List<HttpRouteModule> _routeModules = new();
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

        // 路由处理委托见 Routing/HttpRouteModule.cs（RouteHandler 为其别名）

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
                    // Legacy 引擎（一期实现）已弃用：出厂 settings.xml 与全部现场终端都是 Plugin。
                    // 此处仍尊重显式配置（避免打断仍在跑 Legacy 的机器），但打警告并计划下个版本移除。
                    // 移除前置条件：确认所有终端 settings.xml 的 CameraEngine 均为 Plugin（或缺失）。
                    _logger.Warning(
                        $"[Camera] 正在使用已弃用的 Legacy 摄像头引擎（CameraEngine={_settings.CameraEngine}）——" +
                        "该引擎计划在下个版本移除，请将 settings.xml 的 CameraEngine 改为 Plugin");
                    // 这里是全仓唯一一处「故意使用已弃用类型」：保留旧配置的可用性直到正式移除，
                    // 故就地屏蔽 CS0618，避免常驻警告掩盖真正的问题。
#pragma warning disable CS0618
                    cameraHandler = new CameraDeviceHandler(_logger, _deviceManager, _settings.HttpPort, _frameIntervalMs);
#pragma warning restore CS0618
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

            // 按域拆分的路由模块（接口实现在 Routing/ 下，主机只负责登记与分发）
            RegisterModule(new DeviceRouteModule(_settings, _logger, _deviceManager, _pluginHost, _deviceHandlers));
            RegisterModule(new SystemRouteModule(_settings, _logger, _systemInfoProvider, GetStatistics, _cameraHandler));
            RegisterModule(new OverlayRouteModule(_settings, _logger, _cameraHandler));
            RegisterModule(new ReportUpgradeRouteModule(_settings, _logger, () => _reportService, _upgradeService));
            // _cts 在 Start() 里创建（构造期尚不存在），故用委托实时取值；未启动时视为「已停止」，
            // 长连接循环会立即退出——与原先 !_cts.IsCancellationRequested 的空引用语义等价处理。
            RegisterModule(new StreamRouteModule(_settings, _logger, _cameraHandler, _pluginHost,
                () => _cts?.IsCancellationRequested ?? true, _frameIntervalMs));
            RegisterModule(new CameraPluginRouteModule(_settings, _logger, _pluginHost, _appPluginHost));
            RegisterModule(new SettingsRouteModule(_settings, _logger, _serverConfigService,
                () => _reportService, () => _remoteConfigService));

        }

        /// <summary>登记路由模块：精确路由进路由表，前缀路由由模块在分发阶段自行认领</summary>
        private void RegisterModule(HttpRouteModule module)
        {
            module.Register(_routeCache);
            _routeModules.Add(module);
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

            // 启动后后台预热相机能力探测（首次约 18s，之后 ~2ms）：避免设置页第一次打开卡住
            _pluginHost?.WarmUpInBackground();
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
            var path = context.Request.Url.AbsolutePath.Trim('/');
            var pathLower = path.ToLowerInvariant();

            // MJPEG 长连接不参与请求并发闸门：一条流会一直持续到客户端断开，
            // 若占用槽位，几个流就能把闸门（MaxConcurrentRequests=10）占满，
            // 后续普通请求只能排队甚至被 http.sys 直接返回 503
            //（实测开流后 /camera/plugins/* 被拖到 18s、POST 拿不到响应）。
            // 流的并发天然受设备数量约束；闸门要保护的是「短请求」的突发。
            var holdsSlot = !IsLongLivedPath(pathLower);
            if (holdsSlot) await _requestSemaphore.WaitAsync();

            var sw = Stopwatch.StartNew();
            Interlocked.Increment(ref _totalRequests);

            try
            {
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
                if (holdsSlot) _requestSemaphore.Release();
            }
        }

        /// <summary>
        /// 长连接路径判定（MJPEG 取流）。当前只有 /stream/{deviceId} 一条：
        /// 需排除同为 stream 前缀但属于短请求的 /stream/options/*（参数读写、schema）
        /// 与 /stream/detection/*（检测结果查询）。
        /// </summary>
        private static bool IsLongLivedPath(string pathLower)
        {
            return pathLower.StartsWith("stream/")
                   && !pathLower.StartsWith("stream/options")
                   && !pathLower.StartsWith("stream/detection");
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
            // 先问路由模块：前缀匹配与分派逻辑由各模块自己声明，主机不再堆积 if 链
            foreach (var module in _routeModules)
            {
                if (await module.TryHandleDynamic(context, path, pathLower)) return true;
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

        #endregion

        #region Helper Methods

        private bool ValidateApiKey(HttpListenerRequest request)
        {
            var apiKey = request.Headers[ApiKeyHeader];
            return !string.IsNullOrEmpty(apiKey) && apiKey == _settings.ApiKey;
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
