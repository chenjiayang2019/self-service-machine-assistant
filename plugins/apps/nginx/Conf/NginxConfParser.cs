using System.Net;
using System.Text.RegularExpressions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// nginx 风格配置解析器（内置服务的权威校验，取代 nginx -t）。
    /// 只解析内置服务真正支持的指令子集：未知指令记 warning 并忽略，结构性错误记 error 并中止。
    /// </summary>
    internal static class NginxConfParser
    {
        /// <summary>校验并解析：通过时返回模型，失败时返回可回传后台的错误文案</summary>
        public static bool Validate(string text, out NginxConfModel model, out string errorMessage)
        {
            var result = Parse(text);
            if (result.HasErrors)
            {
                model = null;
                errorMessage = result.ErrorSummary();
                return false;
            }

            model = result.Model;
            errorMessage = "";
            return true;
        }

        public static NginxConfParseResult Parse(string text)
        {
            var result = new NginxConfParseResult();
            var lexErrors = new List<Diagnostic>();
            var tokens = NginxConfLexer.Tokenize(text ?? "", lexErrors);
            result.Errors.AddRange(lexErrors);
            if (result.Errors.Count > 0) return result;

            try
            {
                result.Model = new Parser(tokens, result).ParseModel();
                result.Model.Warnings.AddRange(result.Warnings);
            }
            catch (ConfParseException ex)
            {
                result.Errors.Add(ex.Diagnostic);
            }

            return result;
        }

        private sealed class ConfParseException : Exception
        {
            public readonly Diagnostic Diagnostic;
            public ConfParseException(Diagnostic diagnostic) : base(diagnostic.Message) => Diagnostic = diagnostic;
        }

        private sealed class Directive
        {
            public ConfToken Name;
            public List<ConfToken> Args = new();
            public List<Directive> Block;      // null 表示该指令无块
            public bool HasBlock => Block != null;
        }

        private sealed class Parser
        {
            private readonly List<ConfToken> _tokens;
            private readonly NginxConfParseResult _result;
            private readonly NginxConfModel _model = new();
            private int _index;

            public Parser(List<ConfToken> tokens, NginxConfParseResult result)
            {
                _tokens = tokens;
                _result = result;
            }

            private ConfToken Cur => _tokens[_index];
            private ConfToken Take() => _tokens[_index++];

            private void Warn(ConfToken token, string message) =>
                _result.Warnings.Add(Diagnostic.Warning(token.Line, token.Column, message));

            private static ConfParseException Error(ConfToken token, string message) =>
                new(Diagnostic.Error(token.Line, token.Column, message));

            public NginxConfModel ParseModel()
            {
                while (Cur.Kind != ConfTokenKind.End)
                {
                    if (Cur.Kind == ConfTokenKind.RBrace)
                        throw Error(Cur, "多余的右花括号 }");

                    ApplyTop(ReadDirective());
                }

                if (_model.Servers.Count == 0)
                    throw Error(_tokens[0], "未找到 server 块：配置中至少需要一个 server");

                return _model;
            }

            /// <summary>读取一条指令：NAME [ARGS...] ; 或 NAME [ARGS...] { ... }</summary>
            private Directive ReadDirective()
            {
                if (Cur.Kind != ConfTokenKind.Word)
                    throw Error(Cur, "此处应为指令名");

                var directive = new Directive { Name = Take() };
                while (Cur.Kind == ConfTokenKind.Word) directive.Args.Add(Take());

                if (Cur.Kind == ConfTokenKind.Semicolon)
                {
                    Take();
                    return directive;
                }

                if (Cur.Kind == ConfTokenKind.LBrace)
                {
                    Take();
                    directive.Block = new List<Directive>();
                    while (Cur.Kind != ConfTokenKind.RBrace)
                    {
                        if (Cur.Kind == ConfTokenKind.End)
                            throw Error(directive.Name, $"指令块 {directive.Name.Text} 缺少右花括号 }}");

                        directive.Block.Add(ReadDirective());
                    }
                    Take();
                    return directive;
                }

                throw Error(Cur, $"指令 {directive.Name.Text} 之后缺少 ; 或 {{");
            }

            // ---------- 顶层 ----------

            private void ApplyTop(Directive d)
            {
                switch (d.Name.Text)
                {
                    case "worker_processes":
                    case "error_log":
                    case "pid":
                    case "events":      // 并发模型由内置服务托管，接受即可
                        return;

                    case "http":
                        if (!d.HasBlock) throw Error(d.Name, "http 需要配置块");
                        foreach (var sub in d.Block) ApplyHttp(sub);
                        return;

                    default:
                        Warn(d.Name, $"顶层指令 {d.Name.Text} 暂不支持，已忽略");
                        return;
                }
            }

            private void ApplyHttp(Directive d)
            {
                switch (d.Name.Text)
                {
                    case "include":
                        Warn(d.Name, "include 已忽略：内置服务自带 MIME 映射，无需 mime.types");
                        return;

                    case "default_type":
                        if (d.Args.Count > 0) _model.DefaultType = d.Args[0].Text;
                        else Warn(d.Name, "default_type 缺少参数，已忽略");
                        return;

                    case "keepalive_timeout":
                        if (d.Args.Count > 0 && int.TryParse(d.Args[0].Text, out var keepAlive) && keepAlive > 0)
                            _model.KeepAliveTimeoutSec = keepAlive;
                        else
                            Warn(d.Name, "keepalive_timeout 参数非法，已忽略");
                        return;

                    case "client_max_body_size":
                        if (d.Args.Count > 0 && TryParseSize(d.Args[0].Text, out var maxBody))
                            _model.ClientMaxBodySize = maxBody;
                        else
                            Warn(d.Name, "client_max_body_size 参数非法，已忽略");
                        return;

                    case "sendfile":
                    case "tcp_nopush":
                    case "tcp_nodelay":
                    case "server_tokens":
                    case "access_log":
                    case "charset":
                        return;

                    case "server":
                        if (!d.HasBlock) throw Error(d.Name, "server 需要配置块");
                        ApplyServerBlock(d);
                        return;

                    case "gzip":
                    case "gzip_types":
                    case "gzip_min_length":
                        Warn(d.Name, "响应压缩未实现，已忽略（响应不会被压缩）");
                        return;

                    case "upstream":
                    case "map":
                    case "log_format":
                    case "limit_req":
                    case "limit_conn":
                    case "proxy_cache_path":
                        Warn(d.Name, $"{d.Name.Text} 暂不支持，已忽略（上游分组/缓存/限流不会生效）");
                        return;

                    default:
                        Warn(d.Name, $"http 指令 {d.Name.Text} 暂不支持，已忽略");
                        return;
                }
            }

            private void ApplyServerBlock(Directive d)
            {
                var server = new ServerConfig();
                var hasListen = false;

                foreach (var sub in d.Block)
                {
                    switch (sub.Name.Text)
                    {
                        case "listen":
                            server.Listen = ParseListen(sub);
                            hasListen = true;
                            break;

                        case "server_name":
                            break;

                        case "root":
                            if (sub.Args.Count > 0) server.Root = sub.Args[0].Text;
                            else Warn(sub.Name, "root 缺少参数，已忽略");
                            break;

                        case "index":
                            if (sub.Args.Count > 0) server.Index = sub.Args.Select(a => a.Text).ToList();
                            else Warn(sub.Name, "index 缺少参数，已忽略");
                            break;

                        case "location":
                            ApplyLocation(sub, server);
                            break;

                        case "rewrite":
                        case "return":
                        case "if":
                        case "auth_basic":
                        case "deny":
                        case "allow":
                            Warn(sub.Name, $"{sub.Name.Text} 暂不支持，已忽略（请求不会按预期跳转或鉴权）");
                            break;

                        case "ssl_certificate":
                        case "ssl_certificate_key":
                            Warn(sub.Name, "HTTPS 未实现，已忽略");
                            break;

                        case "proxy_pass":
                            Warn(sub.Name, "proxy_pass 需写在 location 块内，已忽略");
                            break;

                        default:
                            Warn(sub.Name, $"server 指令 {sub.Name.Text} 暂不支持，已忽略");
                            break;
                    }
                }

                if (!hasListen)
                {
                    server.Listen = new ListenBinding { Address = IPAddress.Any, Port = 80, Raw = "80" };
                    Warn(d.Name, "server 未指定 listen，按 nginx 默认使用 80 端口");
                }

                _model.Servers.Add(server);
            }

            private ListenBinding ParseListen(Directive d)
            {
                if (d.Args.Count == 0) throw Error(d.Name, "listen 缺少端口");

                var token = d.Args[0];
                var raw = token.Text;
                var host = "";
                var portText = raw;

                var colon = raw.LastIndexOf(':');
                if (colon >= 0)
                {
                    host = raw.Substring(0, colon).Trim();
                    portText = raw.Substring(colon + 1).Trim();
                }

                if (!int.TryParse(portText, out var port) || port < 1 || port > 65535)
                    throw Error(token, $"listen 端口非法：{raw}");

                var binding = new ListenBinding { Port = port, Raw = raw, Address = ResolveListenHost(host, token) };

                for (var i = 1; i < d.Args.Count; i++)
                {
                    var arg = d.Args[i].Text;
                    if (arg.Equals("default_server", StringComparison.OrdinalIgnoreCase)) continue;
                    Warn(d.Args[i], $"listen 参数 {arg} 已忽略");
                }

                return binding;
            }

            private IPAddress ResolveListenHost(string host, ConfToken token)
            {
                if (string.IsNullOrWhiteSpace(host) || host == "*" || host == "+" || host == "0.0.0.0")
                    return IPAddress.Any;
                if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                    return IPAddress.Loopback;
                if (host == "[::]" || host == "::")
                    return IPAddress.Any;
                if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
                    return ip;

                Warn(token, $"listen 主机 {host} 无法识别，按全接口 0.0.0.0 处理");
                return IPAddress.Any;
            }

            private void ApplyLocation(Directive d, ServerConfig server)
            {
                if (!d.HasBlock) throw Error(d.Name, "location 需要配置块");

                var location = ResolveLocationSpec(d);
                foreach (var sub in d.Block) ApplyLocationDirective(sub, location);
                server.Locations.Add(location);
            }

            private LocationConfig ResolveLocationSpec(Directive d)
            {
                if (d.Args.Count == 0) throw Error(d.Name, "location 缺少匹配表达式");

                var location = new LocationConfig();
                var first = d.Args[0].Text;
                var needsValue = false;

                switch (first)
                {
                    case "=":
                        location.Kind = LocationMatchKind.Exact;
                        needsValue = true;
                        break;
                    case "^~":
                        location.Kind = LocationMatchKind.PrefixOnly;
                        needsValue = true;
                        break;
                    case "~":
                        location.Kind = LocationMatchKind.Regex;
                        needsValue = true;
                        break;
                    case "~*":
                        location.Kind = LocationMatchKind.RegexInsensitive;
                        needsValue = true;
                        break;
                    default:
                        location.Kind = LocationMatchKind.Prefix;
                        location.Prefix = first;
                        break;
                }

                if (needsValue)
                {
                    if (d.Args.Count < 2) throw Error(d.Name, $"location {first} 缺少匹配表达式");
                    var value = d.Args[1].Text;
                    if (location.Kind == LocationMatchKind.Exact || location.Kind == LocationMatchKind.PrefixOnly)
                    {
                        location.Prefix = value;
                    }
                    else
                    {
                        location.RegexPattern = value;
                        try
                        {
                            location.Regex = new Regex(
                                value,
                                location.Kind == LocationMatchKind.RegexInsensitive ? RegexOptions.IgnoreCase : RegexOptions.None,
                                TimeSpan.FromMilliseconds(200));
                        }
                        catch (Exception ex)
                        {
                            throw Error(d.Args[1], $"location 正则无法编译：{ex.Message}");
                        }
                    }
                }

                if (location.Kind == LocationMatchKind.Prefix || location.Kind == LocationMatchKind.PrefixOnly)
                {
                    if (!location.Prefix.StartsWith("/", StringComparison.Ordinal))
                        Warn(d.Args[0], $"location 前缀 {location.Prefix} 未以 / 开头，可能无法命中请求");
                }

                var expectedArgs = needsValue ? 2 : 1;
                for (var i = expectedArgs; i < d.Args.Count; i++)
                    Warn(d.Args[i], $"location 多余参数 {d.Args[i].Text} 已忽略");

                return location;
            }

            private void ApplyLocationDirective(Directive d, LocationConfig location)
            {
                switch (d.Name.Text)
                {
                    case "proxy_pass":
                        if (d.Args.Count == 0) throw Error(d.Name, "proxy_pass 缺少上游地址");
                        var url = d.Args[0].Text;
                        if (!Uri.TryCreate(url, UriKind.Absolute, out var upstream) ||
                            (upstream.Scheme != Uri.UriSchemeHttp && upstream.Scheme != Uri.UriSchemeHttps))
                        {
                            throw Error(d.Args[0], $"proxy_pass 需为 http(s):// 开头的绝对地址：{url}");
                        }
                        location.ProxyPass = url;
                        location.ProxyPassUri = upstream;
                        // nginx 语义：proxy_pass 带 URI（含末尾 "/"）→ 替换 location 前缀；不带 URI → 原样转发
                        location.ProxyPassHasPath = HasUriPartAfterAuthority(url);
                        return;

                    case "try_files":
                        if (d.Args.Count == 0) Warn(d.Name, "try_files 缺少参数，已忽略");
                        else location.TryFiles.AddRange(d.Args.Select(a => a.Text));
                        return;

                    case "expires":
                        location.Expires = ParseExpires(d);
                        return;

                    case "add_header":
                        if (d.Args.Count >= 2)
                            location.AddHeaders.Add(new KeyValuePair<string, string>(d.Args[0].Text, d.Args[1].Text));
                        else
                            Warn(d.Name, "add_header 缺少参数，已忽略");
                        return;

                    case "root":
                        if (d.Args.Count > 0) location.Root = d.Args[0].Text;
                        else Warn(d.Name, "root 缺少参数，已忽略");
                        return;

                    case "proxy_set_header":
                        if (d.Args.Count >= 2)
                            location.ProxySetHeaders.Add(new KeyValuePair<string, string>(d.Args[0].Text, d.Args[1].Text));
                        else
                            Warn(d.Name, "proxy_set_header 缺少参数，已忽略");
                        return;

                    case "proxy_http_version":
                    case "proxy_connect_timeout":
                    case "proxy_read_timeout":
                    case "proxy_send_timeout":
                    case "proxy_buffering":
                    case "proxy_redirect":
                    case "proxy_cookie_path":
                        Warn(d.Name, $"{d.Name.Text} 暂不支持，已忽略（使用内置默认行为）");
                        return;

                    case "rewrite":
                    case "return":
                    case "if":
                        Warn(d.Name, $"{d.Name.Text} 暂不支持，已忽略（请求不会按预期改写或跳转）");
                        return;

                    case "autoindex":
                        Warn(d.Name, "目录列表未实现，已忽略");
                        return;

                    default:
                        Warn(d.Name, $"location 指令 {d.Name.Text} 暂不支持，已忽略");
                        return;
                }
            }

            /// <summary>expires 解析：7d/24h/30m/10s/纯数字(秒)/max/off</summary>
            private TimeSpan? ParseExpires(Directive d)
            {
                if (d.Args.Count == 0)
                {
                    Warn(d.Name, "expires 缺少参数，已忽略");
                    return null;
                }

                var text = d.Args[0].Text.Trim().ToLowerInvariant();
                if (text == "off" || text == "0") return TimeSpan.Zero;
                if (text == "max") return TimeSpan.MaxValue;

                double value;
                var unit = text[text.Length - 1];
                if (unit == 'd' || unit == 'h' || unit == 'm' || unit == 's')
                {
                    if (!double.TryParse(text.Substring(0, text.Length - 1), out value))
                    {
                        Warn(d.Args[0], $"expires 参数非法：{text}");
                        return null;
                    }
                    return unit switch
                    {
                        'd' => TimeSpan.FromDays(value),
                        'h' => TimeSpan.FromHours(value),
                        'm' => TimeSpan.FromMinutes(value),
                        _ => TimeSpan.FromSeconds(value)
                    };
                }

                if (double.TryParse(text, out value)) return TimeSpan.FromSeconds(value);

                Warn(d.Args[0], $"expires 参数非法：{text}");
                return null;
            }

            /// <summary>
            /// 判断 proxy_pass 是否带 URI 部分：跳过 authority 后若出现 / ? # 任一，即视为带 URI
            /// （用于区分 http://host:port 与 http://host:port/ 这两种 nginx 语义不同的写法）
            /// </summary>
            private static bool HasUriPartAfterAuthority(string raw)
            {
                var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
                if (schemeEnd < 0) return false;

                var rest = raw.Substring(schemeEnd + 3);
                return rest.IndexOfAny(new[] { '/', '?', '#' }) >= 0;
            }

            /// <summary>字节数解析：支持 k/K/m/M/g/G 后缀</summary>
            private static bool TryParseSize(string text, out long bytes)
            {
                bytes = 0;
                if (string.IsNullOrWhiteSpace(text)) return false;

                text = text.Trim();
                long multiplier = 1;
                var last = text[text.Length - 1];
                switch (last)
                {
                    case 'k':
                    case 'K':
                        multiplier = 1024L;
                        text = text.Substring(0, text.Length - 1);
                        break;
                    case 'm':
                    case 'M':
                        multiplier = 1024L * 1024;
                        text = text.Substring(0, text.Length - 1);
                        break;
                    case 'g':
                    case 'G':
                        multiplier = 1024L * 1024 * 1024;
                        text = text.Substring(0, text.Length - 1);
                        break;
                }

                if (!long.TryParse(text, out var value) || value < 0) return false;
                bytes = value * multiplier;
                return true;
            }
        }
    }
}
