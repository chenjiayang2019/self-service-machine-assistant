using System.Globalization;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// 静态文件托管：路径安全校验、index 目录页、try_files（含 SPA 兜底）、缓存头与 Range 支持。
    /// </summary>
    internal static class StaticFileHandler
    {
        private static readonly List<string> DefaultIndex = new() { "index.html" };

        public static async Task HandleAsync(
            HttpRequestHead request,
            HttpResponseWriter writer,
            ServerConfig server,
            LocationConfig location,
            string defaultType,
            IPluginLogger logger,
            CancellationToken token)
        {
            var root = ResolveRoot(string.IsNullOrWhiteSpace(location?.Root) ? server.Root : location.Root);
            if (root == null || !Directory.Exists(root))
            {
                logger.Debug($"[WebServer] 静态根目录不存在或未配置：{root ?? "(未配置 root)"}");
                await SendStatusAsync(writer, 404, "Not Found", "静态根目录未配置或不存在");
                return;
            }

            var file = ResolveFile(root, request.Path, server.Index);

            if (file == null && location != null && location.TryFiles.Count > 0)
            {
                file = ResolveTryFiles(location.TryFiles, root, request.Path, out var fallbackStatus);
                if (file == null)
                {
                    await SendStatusAsync(writer, fallbackStatus, ReasonOf(fallbackStatus), "未找到匹配资源");
                    return;
                }
            }

            if (file == null)
            {
                await SendStatusAsync(writer, 404, "Not Found", "Not Found");
                return;
            }

            await SendFileAsync(request, writer, file, location, defaultType, token);
        }

        /// <summary>把配置里的 root 解析为绝对路径（相对路径按主程序目录解析）</summary>
        private static string ResolveRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            var normalized = root.Replace('/', Path.DirectorySeparatorChar);
            return Path.IsPathRooted(normalized) ? normalized : Path.Combine(AppContext.BaseDirectory, normalized);
        }

        /// <summary>URL 路径 → 物理文件；命中目录时返回其 index 文件</summary>
        private static FileInfo ResolveFile(string root, string urlPath, List<string> index)
        {
            var physical = ResolvePhysicalPath(root, urlPath);
            if (physical == null) return null;

            if (Directory.Exists(physical))
            {
                foreach (var name in index != null && index.Count > 0 ? index : DefaultIndex)
                {
                    var candidate = Path.Combine(physical, name);
                    if (File.Exists(candidate)) return new FileInfo(candidate);
                }
                return null;
            }

            return File.Exists(physical) ? new FileInfo(physical) : null;
        }

        /// <summary>
        /// URL 路径 → 物理路径（含安全校验）：解码后逐段拒绝 . / .. / 空段 / 盘符冒号，
        /// 并保证结果仍位于 root 之内，防止目录穿越。
        /// </summary>
        private static string ResolvePhysicalPath(string root, string urlPath)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(urlPath ?? "/");
            }
            catch
            {
                return null;
            }

            decoded = decoded.Replace('\\', '/').Replace("\0", "");

            var segments = new List<string>();
            foreach (var part in decoded.Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == "..") return null;
                if (part.Contains(':')) return null;
                segments.Add(part);
            }

            var rootFull = Path.GetFullPath(root);
            var combined = segments.Count == 0
                ? rootFull
                : Path.GetFullPath(Path.Combine(rootFull, string.Join(Path.DirectorySeparatorChar, segments)));

            if (!string.Equals(combined, rootFull, StringComparison.OrdinalIgnoreCase) &&
                !combined.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return combined;
        }

        /// <summary>nginx try_files 近似实现：$uri → $uri/ → 字面路径（含 SPA 兜底）/ =code</summary>
        private static FileInfo ResolveTryFiles(List<string> patterns, string root, string urlPath, out int status)
        {
            status = 404;

            foreach (var raw in patterns)
            {
                var pattern = raw.Trim();
                if (pattern.Length == 0) continue;

                if (pattern.StartsWith("=", StringComparison.Ordinal))
                {
                    status = int.TryParse(pattern.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? code : 404;
                    continue;
                }

                if (pattern == "$uri")
                {
                    var physical = ResolvePhysicalPath(root, urlPath);
                    if (physical != null && File.Exists(physical)) { status = 200; return new FileInfo(physical); }
                    continue;
                }

                if (pattern == "$uri/")
                {
                    var directory = ResolvePhysicalPath(root, urlPath.EndsWith("/", StringComparison.Ordinal) ? urlPath : urlPath + "/");
                    if (directory != null && Directory.Exists(directory))
                    {
                        var indexFile = ResolveFile(root, urlPath + "/", DefaultIndex);
                        if (indexFile != null) { status = 200; return indexFile; }
                    }
                    continue;
                }

                // 字面路径（如 /index.html）→ SPA 兜底
                var fallback = ResolveFile(root, pattern, DefaultIndex);
                if (fallback != null) { status = 200; return fallback; }
            }

            return null;
        }

        private static async Task SendFileAsync(
            HttpRequestHead request,
            HttpResponseWriter writer,
            FileInfo file,
            LocationConfig location,
            string defaultType,
            CancellationToken token)
        {
            var length = file.Length;
            long start = 0;
            var count = length;
            var status = 200;
            var reason = "OK";

            var rangeHeader = request.Header("Range");
            if (!string.IsNullOrEmpty(rangeHeader) && TryParseRange(rangeHeader, length, out var rangeStart, out var rangeEnd))
            {
                start = rangeStart;
                count = rangeEnd - rangeStart + 1;
                status = 206;
                reason = "Partial Content";
            }

            var headers = new List<KeyValuePair<string, string>>
            {
                new("Content-Type", MimeTypes.Resolve(file.Extension) ?? defaultType),
                new("Accept-Ranges", "bytes")
            };

            if (status == 206)
            {
                headers.Add(new("Content-Range", $"bytes {start}-{start + count - 1}/{length}"));
            }

            AppendCacheHeaders(headers, location);

            await writer.StartAsync(status, reason, headers, count);

            if (count <= 0) return;

            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, true);
            if (start > 0) stream.Seek(start, SeekOrigin.Begin);

            var buffer = new byte[64 * 1024];
            var remaining = count;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), token);
                if (read <= 0) break;
                await writer.WriteBodyAsync(buffer, 0, read);
                remaining -= read;
            }
        }

        /// <summary>缓存相关响应头：add_header 原样追加；expires 映射为 max-age + Expires</summary>
        private static void AppendCacheHeaders(List<KeyValuePair<string, string>> headers, LocationConfig location)
        {
            if (location == null) return;

            var hasCacheControl = false;
            foreach (var header in location.AddHeaders)
            {
                if (header.Key.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase)) hasCacheControl = true;
                headers.Add(header);
            }

            if (location.Expires.HasValue && location.Expires.Value > TimeSpan.Zero)
            {
                var seconds = location.Expires.Value == TimeSpan.MaxValue
                    ? 31536000L
                    : (long)location.Expires.Value.TotalSeconds;

                if (!hasCacheControl)
                {
                    headers.Add(new("Cache-Control", $"max-age={seconds}"));
                }
                headers.Add(new("Expires", DateTime.UtcNow.AddSeconds(seconds).ToString("R", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>Range 解析（仅单段；多段或非法则回落整包 200）</summary>
        private static bool TryParseRange(string headerText, long length, out long start, out long end)
        {
            start = 0;
            end = 0;

            var text = headerText.Trim();
            if (!text.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            if (length <= 0) return false;

            var spec = text.Substring("bytes=".Length).Trim();
            if (spec.Contains(',')) return false;

            var dash = spec.IndexOf('-');
            if (dash < 0) return false;

            var startText = spec.Substring(0, dash).Trim();
            var endText = spec.Substring(dash + 1).Trim();

            if (startText.Length == 0)
            {
                if (!long.TryParse(endText, out var suffix) || suffix <= 0) return false;
                start = Math.Max(0, length - suffix);
                end = length - 1;
                return true;
            }

            if (!long.TryParse(startText, out start) || start < 0 || start >= length) return false;

            if (endText.Length == 0)
            {
                end = length - 1;
                return true;
            }

            if (!long.TryParse(endText, out end) || end < start) return false;
            if (end >= length) end = length - 1;
            return true;
        }

        private static Task SendStatusAsync(HttpResponseWriter writer, int status, string reason, string message) =>
            HttpFrontendServer.SendTextAsync(writer, status, reason, message);

        private static string ReasonOf(int status) => status switch
        {
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            500 => "Internal Server Error",
            502 => "Bad Gateway",
            503 => "Service Unavailable",
            _ => "Error"
        };
    }
}
