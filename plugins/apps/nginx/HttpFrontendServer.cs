using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>请求头解析结果</summary>
    internal sealed class HttpRequestHead
    {
        public string Method = "";
        public string RawTarget = "/";
        /// <summary>原始（未解码）路径，转发时原样拼接用</summary>
        public string RawPath = "/";
        /// <summary>URL 解码后的路径（不含查询串）</summary>
        public string Path = "/";
        /// <summary>含前导 ? 的查询串，无则为空串</summary>
        public string Query = "";
        /// <summary>客户端地址（用于 X-Forwarded-For / X-Real-IP）</summary>
        public string RemoteIp = "";
        public string Version = "HTTP/1.1";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public long? ContentLength;
        public bool IsChunked;
        public bool KeepAlive = true;

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
        public bool HasBody => (ContentLength ?? 0) > 0 || IsChunked;
    }

    /// <summary>响应写出器：统一处理 Content-Length / chunked / HEAD 与 Connection 头</summary>
    internal sealed class HttpResponseWriter
    {
        private readonly Stream _out;
        private readonly bool _headOnly;
        private bool _chunked;

        public HttpResponseWriter(Stream outStream, bool headOnly)
        {
            _out = outStream;
            _headOnly = headOnly;
        }

        public bool KeepAlive { get; set; } = true;
        /// <summary>是否已写出响应头（用于异常时判断能否补发 500）</summary>
        public bool Started { get; private set; }

        public async Task StartAsync(int status, string reason, IEnumerable<KeyValuePair<string, string>> headers, long? contentLength)
        {
            var sb = new StringBuilder(256);
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");

            if (headers != null)
            {
                foreach (var header in headers)
                {
                    if (string.IsNullOrWhiteSpace(header.Key) || header.Value == null) continue;
                    sb.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                }
            }

            if (contentLength.HasValue)
            {
                sb.Append("Content-Length: ").Append(contentLength.Value).Append("\r\n");
            }
            else
            {
                // 长度未知：分块传输（HEAD 时只声明分块、不发数据）
                _chunked = true;
                sb.Append("Transfer-Encoding: chunked\r\n");
            }

            sb.Append("Connection: ").Append(KeepAlive ? "keep-alive" : "close").Append("\r\n\r\n");

            Started = true;
            await _out.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        public async Task WriteBodyAsync(byte[] buffer, int offset, int count)
        {
            if (_headOnly || count <= 0) return;

            if (_chunked)
            {
                await _out.WriteAsync(Encoding.ASCII.GetBytes(count.ToString("x", CultureInfo.InvariantCulture) + "\r\n"));
            }

            await _out.WriteAsync(buffer.AsMemory(offset, count));

            if (_chunked)
            {
                await _out.WriteAsync(Encoding.ASCII.GetBytes("\r\n"));
            }
        }

        public async Task WriteBodyAsync(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await WriteBodyAsync(bytes, 0, bytes.Length);
        }

        public async Task FinishAsync()
        {
            if (_headOnly || !_chunked) return;
            await _out.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n"));
        }
    }

    /// <summary>
    /// 带缓冲的连接读取器：整个连接只由它读取字节流，避免「头/体边界」被预读破坏。
    /// </summary>
    internal sealed class BufferedNetworkReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[8192];
        private int _start;
        private int _end;

        public BufferedNetworkReader(Stream stream) => _stream = stream;

        public bool HasBuffered => _end > _start;

        /// <summary>优先消耗缓冲区，缓冲不足时才向 socket 读取</summary>
        public async Task<int> ReadAsync(byte[] dest, int offset, int count, CancellationToken token)
        {
            if (count <= 0) return 0;

            if (_start < _end)
            {
                var available = Math.Min(count, _end - _start);
                Array.Copy(_buffer, _start, dest, offset, available);
                _start += available;
                return available;
            }

            return await _stream.ReadAsync(dest.AsMemory(offset, count), token).ConfigureAwait(false);
        }

        public async Task<int> ReadByteAsync(CancellationToken token)
        {
            if (_start >= _end)
            {
                var read = await _stream.ReadAsync(_buffer.AsMemory(0, _buffer.Length), token).ConfigureAwait(false);
                if (read <= 0) return -1;
                _start = 0;
                _end = read;
            }

            return _buffer[_start++];
        }
    }

    /// <summary>按 Content-Length 限长的请求体流（剩余字节可用于判断连接能否复用）</summary>
    internal sealed class LengthLimitedStream : Stream
    {
        private readonly BufferedNetworkReader _reader;
        private long _remaining;

        public LengthLimitedStream(BufferedNetworkReader reader, long length)
        {
            _reader = reader;
            _remaining = length;
        }

        public long Remaining => _remaining;

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_remaining <= 0 || count <= 0) return 0;
            var want = (int)Math.Min(count, _remaining);
            var read = await _reader.ReadAsync(buffer, offset, want, cancellationToken).ConfigureAwait(false);
            if (read <= 0) return 0;
            _remaining -= read;
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Transfer-Encoding: chunked 请求体解码流</summary>
    internal sealed class ChunkedReadStream : Stream
    {
        private readonly BufferedNetworkReader _reader;
        private long _chunkRemaining;
        private bool _finished;

        public ChunkedReadStream(BufferedNetworkReader reader) => _reader = reader;

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_finished || count <= 0) return 0;

            if (_chunkRemaining == 0)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) { _finished = true; return 0; }

                var sizeText = line.Split(';')[0].Trim();
                if (!long.TryParse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size))
                {
                    _finished = true;
                    return 0;
                }

                if (size == 0)
                {
                    await SkipTrailersAsync(cancellationToken).ConfigureAwait(false);
                    _finished = true;
                    return 0;
                }

                _chunkRemaining = size;
            }

            var want = (int)Math.Min(count, _chunkRemaining);
            var read = await _reader.ReadAsync(buffer, offset, want, cancellationToken).ConfigureAwait(false);
            if (read <= 0) { _finished = true; return 0; }

            _chunkRemaining -= read;
            if (_chunkRemaining == 0)
            {
                await ReadLineAsync(cancellationToken).ConfigureAwait(false); // 吃掉块尾 CRLF
            }

            return read;
        }

        /// <summary>读一行（以 \n 结尾，返回去掉 CRLF 的内容；EOF 返回 null）</summary>
        private async Task<string> ReadLineAsync(CancellationToken token)
        {
            var sb = new StringBuilder(16);
            while (true)
            {
                var b = await _reader.ReadByteAsync(token).ConfigureAwait(false);
                if (b < 0) return sb.Length > 0 ? sb.ToString() : null;
                if (b == '\n') return sb.ToString();
                if (b == '\r') continue;
                sb.Append((char)b);
                if (sb.Length > 8192) return sb.ToString();
            }
        }

        private async Task SkipTrailersAsync(CancellationToken token)
        {
            while (true)
            {
                var line = await ReadLineAsync(token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(line)) return;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>HTTP/1.1 报文解析</summary>
    internal static class HttpProtocol
    {
        private const int MaxHeaderBytes = 64 * 1024;
        /// <summary>逐字节读取请求头，避免预读请求体</summary>
        public static async Task<HttpRequestHead> ReadRequestHeadAsync(BufferedNetworkReader reader, CancellationToken token)
        {
            var buffer = new byte[MaxHeaderBytes];
            var length = 0;

            while (length < MaxHeaderBytes)
            {
                var b = await reader.ReadByteAsync(token).ConfigureAwait(false);
                if (b < 0) return null;
                buffer[length++] = (byte)b;
                if (length >= 4 &&
                    buffer[length - 4] == '\r' && buffer[length - 3] == '\n' &&
                    buffer[length - 2] == '\r' && buffer[length - 1] == '\n')
                {
                    break;
                }
            }

            if (length >= MaxHeaderBytes) return null;
            return Parse(Encoding.UTF8.GetString(buffer, 0, length));
        }

        private static HttpRequestHead Parse(string headText)
        {
            var lines = headText.Split("\r\n");
            if (lines.Length == 0) return null;

            var requestLine = lines[0].Split(' ');
            if (requestLine.Length < 3) return null;

            var head = new HttpRequestHead
            {
                Method = requestLine[0].ToUpperInvariant(),
                RawTarget = requestLine[1],
                Version = requestLine[2]
            };

            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0) continue;

                var colon = line.IndexOf(':');
                if (colon <= 0) continue;

                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();
                head.Headers[name] = head.Headers.TryGetValue(name, out var existing)
                    ? existing + ", " + value
                    : value;
            }

            if (head.Headers.TryGetValue("Content-Length", out var contentLengthText) &&
                long.TryParse(contentLengthText, out var contentLength) && contentLength >= 0)
            {
                head.ContentLength = contentLength;
            }

            if (head.Headers.TryGetValue("Transfer-Encoding", out var transferEncoding) &&
                transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                head.IsChunked = true;
            }

            head.KeepAlive = EvaluateKeepAlive(head);

            // 目标拆分：兼容 origin-form（/path?q）与 absolute-form（http://host/path?q）
            var target = head.RawTarget;
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(target, UriKind.Absolute, out var absolute))
                {
                    target = absolute.PathAndQuery;
                }
            }

            var queryIndex = target.IndexOf('?');
            var rawPath = queryIndex >= 0 ? target.Substring(0, queryIndex) : target;
            if (!rawPath.StartsWith("/", StringComparison.Ordinal)) rawPath = "/" + rawPath;
            head.RawPath = rawPath;
            head.Query = queryIndex >= 0 ? target.Substring(queryIndex) : "";
            head.Path = DecodePath(rawPath);

            return head;
        }

        private static string DecodePath(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath)) return "/";
            try
            {
                var decoded = Uri.UnescapeDataString(rawPath);
                return decoded.StartsWith("/", StringComparison.Ordinal) ? decoded : "/" + decoded;
            }
            catch
            {
                return "/";
            }
        }

        private static bool EvaluateKeepAlive(HttpRequestHead head)
        {
            var connection = head.Header("Connection");
            var isHttp10 = head.Version.EndsWith("1.0", StringComparison.Ordinal);

            if (connection != null)
            {
                if (connection.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (connection.IndexOf("keep-alive", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }

            return !isHttp10;
        }
    }

    /// <summary>
    /// 内置前端服务：进程内 HTTP/1.1 静态托管 + 前缀转发，配置由 nginx 风格文本解析而来。
    /// 明确不支持：HTTPS、HTTP/2、压缩、WebSocket 升级转发、上游分组/重试。
    /// </summary>
    internal sealed class HttpFrontendServer
    {
        private const int MaxConnections = 64;
        private const int MaxRequestsPerConnection = 100;
        private const int BodyDrainLimit = 256 * 1024;

        private readonly IPluginLogger _logger;
        private readonly SemaphoreSlim _connections = new(MaxConnections, MaxConnections);
        private readonly object _sync = new();

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptTask;
        private ListenBinding _binding;
        private volatile NginxConfModel _current;

        public HttpFrontendServer(IPluginLogger logger, Action onUserActivity = null)
        {
            _logger = logger;
            _onUserActivity = onUserActivity;
        }

        /// <summary>页面活动心跳回调（由插件注入，指向宿主的空闲计时器）</summary>
        private readonly Action _onUserActivity;

        /// <summary>判定远端是否本机（IPv4 / IPv6 回环与 IPv4-mapped 回环均算）</summary>
        private static bool IsLoopbackRemote(string remoteIp)
        {
            if (string.IsNullOrWhiteSpace(remoteIp)) return false;
            if (!IPAddress.TryParse(remoteIp.Trim('[', ']'), out var ip)) return false;
            return IPAddress.IsLoopback(ip);
        }

        public bool IsRunning
        {
            get { lock (_sync) return _listener != null; }
        }

        public int BoundPort
        {
            get { lock (_sync) return _binding?.Port ?? 0; }
        }

        public ListenBinding CurrentBinding
        {
            get { lock (_sync) return _binding; }
        }

        public int ActiveConnections => MaxConnections - _connections.CurrentCount;

        public string EngineVersion => $"内置前端服务 1.0（.NET {Environment.Version}）";

        public bool Start(ListenBinding binding, NginxConfModel model, out string error)
        {
            error = "";
            TcpListener listener;

            lock (_sync)
            {
                if (_listener != null)
                {
                    _binding = binding;
                    _current = model;
                    return true;
                }

                try
                {
                    listener = new TcpListener(binding.Address, binding.Port);
                    listener.Start(128);
                }
                catch (SocketException ex) when (IsPortUnavailable(ex))
                {
                    error = PortUnavailableHint(binding.Port);
                    return false;
                }
                catch (Exception ex)
                {
                    error = $"监听 {binding} 失败：{ex.Message}";
                    return false;
                }

                _listener = listener;
                _binding = binding;
                _current = model;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _acceptTask = Task.Run(() => AcceptLoopAsync(listener, token));
            }

            return true;
        }

        public void Stop(TimeSpan drain)
        {
            TcpListener listener;
            Task acceptTask;
            CancellationTokenSource cts;

            lock (_sync)
            {
                if (_listener == null) return;
                listener = _listener;
                acceptTask = _acceptTask;
                cts = _cts;
                _listener = null;
                _acceptTask = null;
                _cts = null;
            }

            try { cts.Cancel(); } catch { }
            try { listener.Stop(); } catch { }
            try { acceptTask?.Wait(drain); } catch { }

            var sw = Stopwatch.StartNew();
            while (_connections.CurrentCount < MaxConnections && sw.Elapsed < drain)
            {
                Thread.Sleep(50);
            }

            _logger.Info("[WebServer] 已停止");
        }

        /// <summary>端口不可用：被占用（AddressAlreadyInUse）或被系统/其它组件保留（AccessDenied，如 http.sys 已占）</summary>
        private static bool IsPortUnavailable(SocketException ex) =>
            ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied;

        private static string PortUnavailableHint(int port) =>
            $"端口 {port} 无法绑定（已被占用或被系统保留）：请修改 nginx.conf 中的 listen，或释放该端口。";

        /// <summary>热替换路由表（配置仅涉及路由/静态规则时调用，连接不断开）</summary>
        public void SwapConfig(NginxConfModel model) => _current = model;

        /// <summary>
        /// 切换监听地址：先尝试绑定新监听，成功后才释放旧的（失败时保持原服务继续提供，避免配置写错导致服务下线）。
        /// </summary>
        public bool TryRebind(ListenBinding binding, NginxConfModel model, out string error)
        {
            error = "";
            TcpListener newListener;

            try
            {
                newListener = new TcpListener(binding.Address, binding.Port);
                newListener.Start(128);
            }
            catch (SocketException ex) when (IsPortUnavailable(ex))
            {
                error = PortUnavailableHint(binding.Port)
                        + $"（当前仍在 {CurrentBinding} 提供服务）";
                return false;
            }
            catch (Exception ex)
            {
                error = $"监听 {binding} 失败：{ex.Message}";
                return false;
            }

            TcpListener oldListener;
            CancellationTokenSource oldCts;
            Task oldAcceptTask;

            lock (_sync)
            {
                oldListener = _listener;
                oldCts = _cts;
                oldAcceptTask = _acceptTask;

                _listener = newListener;
                _binding = binding;
                _current = model;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _acceptTask = Task.Run(() => AcceptLoopAsync(newListener, token));
            }

            try { oldCts?.Cancel(); } catch { }
            try { oldListener?.Stop(); } catch { }
            try { oldAcceptTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }

            return true;
        }

        public NginxConfModel CurrentConfig => _current;

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (token.IsCancellationRequested) break; continue; }

                _ = HandleConnectionAsync(client, token);
            }
        }

        private async Task HandleConnectionAsync(TcpClient client, CancellationToken token)
        {
            await _connections.WaitAsync(token).ConfigureAwait(false);

            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var reader = new BufferedNetworkReader(stream);
                    var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address?.ToString() ?? "";

                    if (!await WaitForDataAsync(client, reader, TimeSpan.FromSeconds(10), token).ConfigureAwait(false))
                    {
                        return;
                    }

                    for (var served = 0; served < MaxRequestsPerConnection; served++)
                    {
                        if (token.IsCancellationRequested) return;

                        var head = await HttpProtocol.ReadRequestHeadAsync(reader, token).ConfigureAwait(false);
                        if (head == null) return;
                        head.RemoteIp = remoteIp;

                        var writer = new HttpResponseWriter(stream, head.Method == "HEAD") { KeepAlive = head.KeepAlive };

                        try
                        {
                            await DispatchAsync(head, reader, writer, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception ex)
                        {
                            _logger.Error($"[WebServer] 处理请求异常（{head.Method} {head.RawTarget}）", ex);
                            if (!writer.Started)
                            {
                                await SendTextAsync(writer, 500, "Internal Server Error", "内置前端服务处理请求失败").ConfigureAwait(false);
                            }
                        }

                        await writer.FinishAsync().ConfigureAwait(false);
                        await stream.FlushAsync(token).ConfigureAwait(false);

                        if (!writer.KeepAlive) return;

                        var timeout = TimeSpan.FromSeconds(Math.Max(1, _current?.KeepAliveTimeoutSec ?? 65));
                        if (!await WaitForDataAsync(client, reader, timeout, token).ConfigureAwait(false)) return;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.Debug($"[WebServer] 连接结束：{ex.Message}");
            }
            finally
            {
                _connections.Release();
            }
        }

        /// <summary>等待连接上有新数据（用于 keep-alive 空闲超时，避免长连接泄漏）</summary>
        private static async Task<bool> WaitForDataAsync(TcpClient client, BufferedNetworkReader reader, TimeSpan timeout, CancellationToken token)
        {
            if (reader.HasBuffered) return true;

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (token.IsCancellationRequested) return false;

                try
                {
                    if (client.Available > 0 || reader.HasBuffered) return true;
                }
                catch
                {
                    return false;
                }

                try
                {
                    await Task.Delay(25, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }

            return false;
        }

        private async Task DispatchAsync(HttpRequestHead head, BufferedNetworkReader reader, HttpResponseWriter writer, CancellationToken token)
        {
            // 页面活动心跳：同源 POST /kiosk/activity（仅回环）→ 直接喂给宿主空闲计时器。
            // 触摸屏没有键鼠，"没输入"≠"没人"；页面内的触摸/滚动/点击才是可靠信号。
            if (string.Equals(head.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && string.Equals(head.Path, "/kiosk/activity", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsLoopbackRemote(head.RemoteIp))
                {
                    await SendTextAsync(writer, 403, "Forbidden", "仅允许本机调用").ConfigureAwait(false);
                    return;
                }
                try { _onUserActivity?.Invoke(); } catch { /* 心跳失败不得影响请求 */ }
                await SendTextAsync(writer, 200, "OK", "{\"status\":\"success\"}").ConfigureAwait(false);
                return;
            }

            var model = _current;
            var server = model?.PrimaryServer;
            if (server == null)
            {
                await SendTextAsync(writer, 503, "Service Unavailable", "内置前端服务尚未就绪").ConfigureAwait(false);
                return;
            }

            if (head.ContentLength.HasValue && head.ContentLength.Value > model.ClientMaxBodySize)
            {
                await SendTextAsync(writer, 413, "Payload Too Large",
                    $"请求体超过 client_max_body_size（{model.ClientMaxBodySize} 字节）").ConfigureAwait(false);
                return;
            }

            Stream body = null;
            if (head.IsChunked) body = new ChunkedReadStream(reader);
            else if ((head.ContentLength ?? 0) > 0) body = new LengthLimitedStream(reader, head.ContentLength.Value);

            var location = SelectLocation(server, head.Path);
            if (location != null && location.IsProxy)
            {
                await ProxyHandler.HandleAsync(head, body, writer, location, _logger, token).ConfigureAwait(false);
            }
            else
            {
                await StaticFileHandler.HandleAsync(head, writer, server, location, model.DefaultType, _logger, token).ConfigureAwait(false);
            }

            // 未读尽的请求体：尽力排空，否则本连接不可复用
            if (body != null && !await DrainAsync(body, BodyDrainLimit, token).ConfigureAwait(false))
            {
                writer.KeepAlive = false;
            }
        }

        /// <summary>排空请求体（上限限制，超限则放弃复用连接）</summary>
        private static async Task<bool> DrainAsync(Stream body, int limit, CancellationToken token)
        {
            var buffer = new byte[8192];
            var total = 0;

            while (true)
            {
                var read = await body.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                if (read <= 0) return true;
                total += read;
                if (total > limit) return false;
            }
        }

        /// <summary>location 选择：精确 → 最长前缀（^~ 命中即终止）→ 正则按序首个命中</summary>
        private static LocationConfig SelectLocation(ServerConfig server, string path)
        {
            foreach (var location in server.Locations)
            {
                if (location.Kind == LocationMatchKind.Exact && location.Matches(path)) return location;
            }

            LocationConfig bestPrefix = null;
            foreach (var location in server.Locations)
            {
                if (location.Kind != LocationMatchKind.Prefix && location.Kind != LocationMatchKind.PrefixOnly) continue;
                if (!location.Matches(path)) continue;
                if (bestPrefix == null || location.Prefix.Length > bestPrefix.Prefix.Length) bestPrefix = location;
            }

            if (bestPrefix != null && bestPrefix.Kind == LocationMatchKind.PrefixOnly) return bestPrefix;

            foreach (var location in server.Locations)
            {
                if (location.Kind != LocationMatchKind.Regex && location.Kind != LocationMatchKind.RegexInsensitive) continue;
                if (location.Matches(path)) return location;
            }

            return bestPrefix;
        }

        internal static async Task SendTextAsync(HttpResponseWriter writer, int status, string reason, string message, bool keepAlive = true)
        {
            writer.KeepAlive = writer.KeepAlive && keepAlive;
            var bytes = Encoding.UTF8.GetBytes(message);
            await writer.StartAsync(status, reason,
                new[] { new KeyValuePair<string, string>("Content-Type", "text/plain; charset=utf-8") }, bytes.Length).ConfigureAwait(false);
            await writer.WriteBodyAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }
    }
}
