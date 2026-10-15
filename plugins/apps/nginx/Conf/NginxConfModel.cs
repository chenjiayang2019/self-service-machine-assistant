using System.Net;
using System.Text.RegularExpressions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>诊断级别：Warning 仅提示忽略，Error 表示配置不可用</summary>
    internal enum DiagnosticSeverity
    {
        Warning,
        Error
    }

    /// <summary>配置诊断信息（带行列号，供后台展示可操作的报错文案）</summary>
    internal sealed class Diagnostic
    {
        public DiagnosticSeverity Severity;
        public int Line;
        public int Column;
        public string Message;

        public static Diagnostic Error(int line, int col, string message) =>
            new() { Severity = DiagnosticSeverity.Error, Line = line, Column = col, Message = message };

        public static Diagnostic Warning(int line, int col, string message) =>
            new() { Severity = DiagnosticSeverity.Warning, Line = line, Column = col, Message = message };

        public override string ToString() => Severity == DiagnosticSeverity.Error
            ? $"第 {Line} 行 第 {Column} 列：{Message}"
            : $"第 {Line} 行：{Message}";
    }

    /// <summary>监听地址与端口（listen 指令解析结果）</summary>
    internal sealed class ListenBinding
    {
        public IPAddress Address = IPAddress.Any;
        public int Port = 80;
        public string Raw = "";

        public override string ToString() => $"{Address}:{Port}";

        public bool SameAs(ListenBinding other) =>
            other != null && Port == other.Port && Address.Equals(other.Address);
    }

    /// <summary>location 匹配方式（优先级：Exact > Regex > Prefix）</summary>
    internal enum LocationMatchKind
    {
        /// <summary>普通前缀匹配</summary>
        Prefix,
        /// <summary>^~ 前缀匹配，命中后不再尝试正则</summary>
        PrefixOnly,
        /// <summary>= 精确匹配</summary>
        Exact,
        /// <summary>~ 正则（区分大小写）</summary>
        Regex,
        /// <summary>~* 正则（忽略大小写）</summary>
        RegexInsensitive
    }

    /// <summary>单个 location 配置</summary>
    internal sealed class LocationConfig
    {
        public LocationMatchKind Kind = LocationMatchKind.Prefix;
        /// <summary>前缀/精确匹配的路径</summary>
        public string Prefix = "/";
        /// <summary>正则原文</summary>
        public string RegexPattern;
        /// <summary>编译后的正则</summary>
        public Regex Regex;

        /// <summary>proxy_pass 原文</summary>
        public string ProxyPass;
        /// <summary>解析后的上游绝对地址（含可选路径部分）</summary>
        public Uri ProxyPassUri;
        /// <summary>proxy_pass 是否带路径部分（决定是否替换 location 前缀）</summary>
        public bool ProxyPassHasPath;

        public List<string> TryFiles = new();
        /// <summary>expires 指令解析结果；null 表示未配置或不缓存</summary>
        public TimeSpan? Expires;
        public List<KeyValuePair<string, string>> AddHeaders = new();
        public string Root;
        public List<KeyValuePair<string, string>> ProxySetHeaders = new();

        public bool IsProxy => ProxyPassUri != null;

        public override string ToString() => Kind switch
        {
            LocationMatchKind.Exact => "= " + Prefix,
            LocationMatchKind.Regex => "~ " + RegexPattern,
            LocationMatchKind.RegexInsensitive => "~* " + RegexPattern,
            LocationMatchKind.PrefixOnly => "^~ " + Prefix,
            _ => Prefix
        };

        /// <summary>该 location 是否命中指定请求路径</summary>
        public bool Matches(string path)
        {
            switch (Kind)
            {
                case LocationMatchKind.Exact:
                    return string.Equals(path, Prefix, StringComparison.Ordinal);
                case LocationMatchKind.Regex:
                case LocationMatchKind.RegexInsensitive:
                    return Regex != null && Regex.IsMatch(path);
                default:
                    return path.StartsWith(Prefix, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>server 块配置</summary>
    internal sealed class ServerConfig
    {
        public ListenBinding Listen = new();
        public string Root;
        public List<string> Index = new() { "index.html" };
        public List<LocationConfig> Locations = new();
    }

    /// <summary>配置模型（由文本解析得到，供内置服务执行）</summary>
    internal sealed class NginxConfModel
    {
        /// <summary>未知扩展名时使用的 Content-Type</summary>
        public string DefaultType = "application/octet-stream";
        /// <summary>keepalive_timeout 映射的连接空闲超时（秒）</summary>
        public int KeepAliveTimeoutSec = 65;
        /// <summary>client_max_body_size 映射的请求体上限（字节）</summary>
        public long ClientMaxBodySize = 200L * 1024 * 1024;
        public List<ServerConfig> Servers = new();
        /// <summary>解析期间的忽略项提示（供启动/热加载日志集中输出）</summary>
        public List<Diagnostic> Warnings = new();

        public ServerConfig PrimaryServer => Servers.Count > 0 ? Servers[0] : null;
    }

    /// <summary>解析结果：模型 + 诊断</summary>
    internal sealed class NginxConfParseResult
    {
        public NginxConfModel Model;
        public List<Diagnostic> Errors = new();
        public List<Diagnostic> Warnings = new();

        public bool HasErrors => Errors.Count > 0;

        /// <summary>汇总为面向运维的可读报错文案（最多列举前 5 条）</summary>
        public string ErrorSummary(int maxItems = 5)
        {
            if (!HasErrors) return "";
            var lines = Errors.Take(maxItems).Select(d => d.ToString());
            var suffix = Errors.Count > maxItems ? $"；另有 {Errors.Count - maxItems} 条错误" : "";
            return "配置校验失败：" + string.Join("；", lines) + suffix;
        }
    }
}
