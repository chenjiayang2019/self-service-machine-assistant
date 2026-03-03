using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using ThisDLL.Core.Services;
using ThisDLL.Core.Models;
using ThisDLL.Infrastructure.Handlers;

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
        private const string JsonContentType = "application/json";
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
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly JsonSerializerOptions PascalCaseOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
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
        private readonly SemaphoreSlim _requestSemaphore;
        private readonly int _frameIntervalMs;
        private readonly Dictionary<string, IDeviceHandler> _deviceHandlers;
        private readonly ConcurrentDictionary<string, RouteHandler> _routeCache;
        private readonly ConcurrentQueue<RequestMetric> _requestMetrics;
        private readonly object _metricsLock;

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private WebSocketServer _webSocketServer;
        private CameraDeviceHandler _cameraHandler;
        private bool _disposed;
        private long _totalRequests;
        private long _failedRequests;
        private DateTime _startTime;

        private delegate Task RouteHandler(HttpListenerContext context, string path);

        #endregion

        #region Constructor

        public HttpServer(Settings settings, Logger logger, DeviceManager deviceManager)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _deviceManager = deviceManager;
            _systemInfoProvider = new SystemInfoProvider();
            _requestSemaphore = new SemaphoreSlim(MaxConcurrentRequests);
            _frameIntervalMs = 1000 / DefaultTargetFps;
            _routeCache = new ConcurrentDictionary<string, RouteHandler>();
            _requestMetrics = new ConcurrentQueue<RequestMetric>();
            _metricsLock = new object();

            if (_deviceManager != null)
            {
                _cameraHandler = new CameraDeviceHandler(
                    _logger, _deviceManager,
                    new Dictionary<string, VideoCapture>(),
                    new Dictionary<string, Thread>(),
                    new Dictionary<string, byte[]>(),
                    new Dictionary<string, DateTime>(),
                    new Dictionary<string, int>(),
                    new Dictionary<string, StreamOptions>(),
                    new object(),
                    _settings.HttpPort);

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
            }

            InitializeRouteCache();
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
            if (_deviceManager == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new List<object>(), message = "Device manager not available" }, useCamelCase: false);
                return;
            }

            var allDevices = _deviceManager.GetAllDevices();
            var filteredDevices = FilterDevices(allDevices);

            foreach (var device in filteredDevices)
            {
                device.ConnectionType = NormalizeDeviceType(device.ConnectionType);
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = filteredDevices }, useCamelCase: false);
        }

        private async Task HandleDeviceStartAsync(HttpListenerContext context, string path)
        {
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

        private async Task HandleSystemInfoRequestAsync(HttpListenerContext context, string path)
        {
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
            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            var logs = _logger.GetRecentLogs(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = logs.Count, data = logs });
        }

        private async Task HandleSystemErrorsRequestAsync(HttpListenerContext context, string path)
        {
            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            var errors = _logger.GetErrors(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = errors.Count, data = errors });
        }

        #endregion

        #region Stream Handlers

        private async Task HandleStreamOptionsRequestAsync(HttpListenerContext context, string path)
        {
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
