using System.Net;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Camera.Engine;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 滤镜图片库路由：<c>GET /overlay/images</c>（列表）、<c>GET /overlay/images/{id}</c>（原始字节）、
    /// <c>POST /overlay/images?name=</c>（上传，≤4MB，按魔数判类型）、<c>DELETE /overlay/images/{id}</c>。
    ///
    /// 自 HttpServer 抽出（原 L1580-1781 + 二进制响应/读体/查询串/魔数四个辅助）。行为不变：
    /// 图片被取流设备引用时删除返回 409。
    /// </summary>
    internal sealed class OverlayRouteModule : HttpRouteModule
    {
        private const int MaxOverlayImageBytes = 4 * 1024 * 1024;

        private readonly ICameraHandler _cameraHandler;

        public OverlayRouteModule(Settings settings, Logger logger, ICameraHandler cameraHandler)
            : base(settings, logger)
        {
            _cameraHandler = cameraHandler;
        }

        // 图片库是前缀路由（/overlay/images/{id}），不走精确路由表
        public override void Register(IDictionary<string, HttpRouteHandler> routes) { }

        public override async Task<bool> TryHandleDynamic(HttpListenerContext context, string path, string pathLower)
        {
            if (!pathLower.StartsWith("overlay/images")) return false;

            await HandleOverlayImageRequestAsync(context, path);
            return true;
        }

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
                Logger.Warning($"[Overlay] 读取图片库失败：{ex.Message}");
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
                Logger.Error($"[Overlay] 读取图片失败：{name}", ex);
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
                Logger.Info($"[Overlay] 已保存叠加图片 {name}（{bytes.Length} 字节，{width}x{height}）");

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = new { id = name, name, sizeBytes = bytes.Length, width, height }
                });
            }
            catch (Exception ex)
            {
                Logger.Error($"[Overlay] 保存叠加图片失败：{name}", ex);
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
                Logger.Info($"[Overlay] 已删除叠加图片 {name}");
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", message = "已删除" });
            }
            catch (Exception ex)
            {
                Logger.Error($"[Overlay] 删除叠加图片失败：{name}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        // ---------- 二进制响应 / 读体 / 查询串 / 魔数（自 HttpServer 迁移） ----------

        /// <summary>回传二进制响应（图片预览用）</summary>
        private async Task SendBinaryResponseAsync(HttpListenerContext context, HttpStatusCode statusCode,
            string contentType, byte[] bytes)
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
                Logger.Error("[SendBinaryResponseAsync] Error", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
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
    }
}
