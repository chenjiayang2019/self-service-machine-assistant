using System.Net.Http;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// 接口转发（前缀匹配 → 上游）：透传方法/头/体，剥离逐跳头，追加 X-Forwarded-*，
    /// 上游不可达映射 502、响应超时映射 504。明确不支持：WebSocket 升级、上游分组与重试。
    /// </summary>
    internal static class ProxyHandler
    {
        private const int ResponseTimeoutSec = 30;

        /// <summary>逐跳头：转发时需剥离（含上游响应回写时）</summary>
        private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
            "TE", "Trailer", "Transfer-Encoding", "Upgrade"
        };

        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AllowAutoRedirect = false,
                UseProxy = false
            };

            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public static async Task HandleAsync(
            HttpRequestHead request,
            Stream requestBody,
            HttpResponseWriter writer,
            LocationConfig location,
            IPluginLogger logger,
            CancellationToken token)
        {
            var upstream = location.ProxyPassUri;
            var url = BuildUpstreamUri(request, location, upstream);

            using var message = new HttpRequestMessage(new HttpMethod(request.Method), url);

            if (request.HasBody && requestBody != null)
            {
                message.Content = new StreamContent(requestBody, 64 * 1024);
                // 长度已知时按原样透传 Content-Length（避免退化为 chunked，与 nginx 行为一致）
                if (request.ContentLength.HasValue)
                {
                    message.Content.Headers.ContentLength = request.ContentLength.Value;
                }
            }

            CopyRequestHeaders(request, message);

            // proxy_set_header 覆盖/补充上游请求头
            foreach (var header in location.ProxySetHeaders)
            {
                if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    message.Headers.Host = header.Value;
                    continue;
                }

                message.Headers.Remove(header.Key);
                message.Content?.Headers.Remove(header.Key);

                if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value) && message.Content != null)
                {
                    message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            if (!HasHeader(location, "X-Forwarded-For"))
            {
                message.Headers.TryAddWithoutValidation("X-Forwarded-For",
                    string.IsNullOrEmpty(request.RemoteIp) ? "unknown" : request.RemoteIp);
            }
            if (!HasHeader(location, "X-Real-IP"))
            {
                message.Headers.TryAddWithoutValidation("X-Real-IP",
                    string.IsNullOrEmpty(request.RemoteIp) ? "unknown" : request.RemoteIp);
            }
            if (!HasHeader(location, "X-Forwarded-Proto"))
            {
                message.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "http");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(ResponseTimeoutSec));

            HttpResponseMessage response;
            try
            {
                response = await Client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                logger.Warning($"[WebServer] 上游响应超时：{url}");
                await HttpFrontendServer.SendTextAsync(writer, 504, "Gateway Timeout", $"上游响应超时：{upstream.Authority}");
                return;
            }
            catch (HttpRequestException ex)
            {
                logger.Warning($"[WebServer] 上游不可达：{url}（{ex.Message}）");
                await HttpFrontendServer.SendTextAsync(writer, 502, "Bad Gateway", $"上游不可达：{upstream.Authority}");
                return;
            }

            using (response)
            {
                var headers = new List<KeyValuePair<string, string>>();

                foreach (var header in response.Headers)
                {
                    if (HopByHopHeaders.Contains(header.Key)) continue;
                    headers.Add(new(header.Key, string.Join(", ", header.Value)));
                }

                foreach (var header in response.Content.Headers)
                {
                    if (HopByHopHeaders.Contains(header.Key)) continue;
                    // 长度由写出器统一决定（未知长度自动分块）
                    if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    headers.Add(new(header.Key, string.Join(", ", header.Value)));
                }

                var contentLength = response.Content.Headers.ContentLength;
                await writer.StartAsync((int)response.StatusCode, response.ReasonPhrase ?? "", headers, contentLength);

                if (request.Method == "HEAD") return;

                await using var upstreamStream = await response.Content.ReadAsStreamAsync(token);
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    var read = await upstreamStream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                    if (read <= 0) break;
                    await writer.WriteBodyAsync(buffer, 0, read);
                }
            }
        }

        private static bool HasHeader(LocationConfig location, string name) =>
            location.ProxySetHeaders.Any(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));

        private static void CopyRequestHeaders(HttpRequestHead request, HttpRequestMessage message)
        {
            foreach (var header in request.Headers)
            {
                if (HopByHopHeaders.Contains(header.Key)) continue;
                if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
                if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                if (header.Key.Equals("Expect", StringComparison.OrdinalIgnoreCase)) continue;

                if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value) && message.Content != null)
                {
                    message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            // Host 重写为上游地址（nginx proxy_pass 的默认行为）
            message.Headers.Host = message.RequestUri.Authority;
        }

        /// <summary>
        /// 构造上游 URL：proxy_pass 无路径 → 原样转发原始 URI；
        /// 含路径 → 用该路径替换命中的 location 前缀（nginx 语义）。
        /// </summary>
        private static Uri BuildUpstreamUri(HttpRequestHead request, LocationConfig location, Uri upstream)
        {
            var rawPath = string.IsNullOrEmpty(request.RawPath) ? "/" : request.RawPath;
            var rawQuery = request.Query ?? "";

            string targetPath;
            if (location.ProxyPassHasPath)
            {
                var basePath = upstream.AbsolutePath;
                var rest = rawPath.Length > location.Prefix.Length ? rawPath.Substring(location.Prefix.Length) : "";
                targetPath = rest.Length == 0
                    ? basePath
                    : basePath.TrimEnd('/') + "/" + rest.TrimStart('/');
            }
            else
            {
                targetPath = rawPath;
            }

            return new Uri($"{upstream.Scheme}://{upstream.Authority}{targetPath}{rawQuery}");
        }
    }
}
