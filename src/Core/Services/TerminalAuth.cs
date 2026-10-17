using System.Net.Http;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 终端出站请求的统一认证头（X-Terminal-Key）。
    /// 密钥来自 settings.xml 的 TerminalApiKey（运行时动态读取，改配置即生效）；为空则不发头
    /// （后台软模式放行、硬模式会 401）。
    ///
    /// 用法：把各服务的 `new HttpClient(new HttpClientHandler { UseProxy = false })`
    /// 换成 `new HttpClient(TerminalAuth.CreateHandler())`，即可**自动**附加密钥头，避免逐个调用点手改漏掉。
    /// </summary>
    public static class TerminalAuth
    {
        private static Func<string> _keyProvider = () => "";

        /// <summary>由 Program 在启动时注入（例如 () =&gt; settings.TerminalApiKey）</summary>
        public static void Configure(Func<string> keyProvider)
        {
            _keyProvider = keyProvider ?? (() => "");
        }

        /// <summary>给请求附加终端密钥头（密钥为空时不动；异常一律吞掉，认证头不能影响业务）</summary>
        public static void Apply(HttpRequestMessage request)
        {
            if (request == null) return;
            try
            {
                var key = (_keyProvider() ?? "").Trim();
                if (key.Length == 0) return;
                request.Headers.TryAddWithoutValidation("X-Terminal-Key", key);
            }
            catch { }
        }

        /// <summary>构造自动附加终端密钥头的 HttpClient 处理器（仍禁用系统代理，与控制面流量要求一致）</summary>
        public static HttpMessageHandler CreateHandler() =>
            new TerminalAuthHandler { InnerHandler = new HttpClientHandler { UseProxy = false } };

        private sealed class TerminalAuthHandler : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Apply(request);
                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
