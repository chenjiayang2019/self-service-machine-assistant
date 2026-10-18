using System.Net;
using System.Text;
using ThisDLL.Core.Models;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Camera.Engine;
using ThisDLL.Infrastructure.Camera.Plugin;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 取流与检测相关路由：
    /// <c>GET|POST /stream/options/{deviceIdB64}</c>（参数读写 + 白名单校验）、
    /// <c>GET /stream/detection[/{deviceIdB64}]</c>（检测结果）、
    /// <c>GET /stream/{deviceIdB64}</c>（MJPEG 长连接）、
    /// <c>GET /stream/options/schema</c>（设置页 schema）。
    ///
    /// 自 HttpServer 抽出。注意 MJPEG 是长连接：主机已按 IsLongLivedPath 让其不占用
    /// 请求并发闸门，否则几个流就能把闸门占满（详见 HttpServer.HandleRequestAsync 注释）。
    /// </summary>
    internal sealed class StreamRouteModule : HttpRouteModule
    {
        private const string MjpegContentType = "multipart/x-mixed-replace; boundary=frame";
        private const string FrameBoundary = "--frame\r\n";

        private static readonly byte[] FrameBoundaryBytes = Encoding.ASCII.GetBytes(FrameBoundary);
        private static readonly byte[] ContentTypeHeader = Encoding.ASCII.GetBytes("Content-Type: image/jpeg\r\n");
        private static readonly byte[] ContentLengthHeader = Encoding.ASCII.GetBytes("Content-Length: ");

        private readonly ICameraHandler _cameraHandler;
        private readonly CameraPluginHost _pluginHost;
        private readonly Func<bool> _isServerStopping;
        private readonly int _frameIntervalMs;

        public StreamRouteModule(Settings settings, Logger logger, ICameraHandler cameraHandler,
            CameraPluginHost pluginHost, Func<bool> isServerStopping, int frameIntervalMs)
            : base(settings, logger)
        {
            _cameraHandler = cameraHandler;
            _pluginHost = pluginHost;
            _isServerStopping = isServerStopping;
            _frameIntervalMs = frameIntervalMs;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            // 静态精确路由必须命中在 stream/options 前缀分支之前，否则会被当成 deviceId
            routes["GET:/stream/options/schema"] = HandleStreamOptionsSchemaAsync;
        }

        public override async Task<bool> TryHandleDynamic(HttpListenerContext context, string path, string pathLower)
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
                    Logger.Error("[Stream Options] Error", ex);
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

                while (!_isServerStopping())
                {
                    var frameData = _cameraHandler.GetLatestFrame(deviceId);

                    if (frameData != null && frameData.Length > 0)
                    {
                        await WriteFrameAsync(responseStream, frameData);
                    }

                    await Task.Delay(_frameIntervalMs);
                }
            }
            catch (HttpListenerException) { /* 客户端主动断开，属正常结束 */ }
            catch (IOException) { /* 同上：连接被重置 */ }
            catch (Exception ex)
            {
                Logger.Error("[Stream Request] Error", ex);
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
                        currentEngine = Settings.CameraEngine,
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
            catch (Exception ex)
            {
                // 引擎未就绪属预期情况；留 Debug 便于区分「未初始化」与「查询实现有 bug」
                Logger.Debug($"[Stream] 读取检测器状态失败：{ex.Message}");
                return new DetectorStatus();
            }
        }

        /// <summary>把 URL 里的 base64url 设备 ID 还原成 deviceId（取流/参数/检测三条路由共用）</summary>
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
            catch (FormatException)
            {
                // base64 非法 = 客户端传了坏 URL，按「无 deviceId」处理（400）
                return null;
            }
        }
    }
}
