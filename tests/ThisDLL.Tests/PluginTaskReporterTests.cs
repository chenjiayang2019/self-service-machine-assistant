using System.Net;
using System.Net.Sockets;
using ThisDLL.Plugin.Abstractions;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 任务结果上报的传输语义。
    ///
    /// 为什么值得测：上报失败不会报错，只会让后台「永远看不到这条结果」——
    /// 表现是任务一直停在执行中（这类问题在项目里反复出现过）。
    /// 两条关键规则：5xx/网络故障要重试；4xx 是调用方问题，重试没意义且会掩盖故障。
    /// </summary>
    public class PluginTaskReporterTests
    {
        private static int GetFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>起一个本地服务，按脚本返回状态码，并统计收到的请求数</summary>
        private static (HttpListener Listener, Func<int> Hits, int Port) StartServer(Func<int, int> statusForHit)
        {
            var port = GetFreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            var hits = 0;
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); }
                    catch (ObjectDisposedException) { return; }
                    catch { return; }

                    var n = Interlocked.Increment(ref hits);
                    try
                    {
                        ctx.Response.StatusCode = statusForHit(n);
                        ctx.Response.Close();
                    }
                    catch { /* 客户端已断开 */ }
                }
            });

            return (listener, () => Volatile.Read(ref hits), port);
        }

        [Fact]
        public async Task Post_服务端5xx时重试_第二次成功即停止()
        {
            var (listener, hits, port) = StartServer(n => n == 1 ? 500 : 200);
            try
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                PluginTaskReporter.Post(http, $"http://127.0.0.1:{port}/report", new { taskId = "t1" }, maxAttempts: 3);

                await Task.Delay(1200);
                Assert.True(hits() >= 2, $"应至少重试一次，实际请求 {hits()} 次");
                Assert.True(hits() <= 3, $"不应超过 maxAttempts，实际 {hits()} 次");
            }
            finally { listener.Stop(); }
        }

        [Fact]
        public async Task Post_服务端4xx时不重试()
        {
            var (listener, hits, port) = StartServer(_ => 400);
            var errors = new List<string>();
            try
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                PluginTaskReporter.Post(http, $"http://127.0.0.1:{port}/report", new { taskId = "t2" },
                    err => { lock (errors) errors.Add(err); }, maxAttempts: 3);

                await Task.Delay(1200);
                Assert.Equal(1, hits());
                lock (errors)
                {
                    Assert.Single(errors);
                    Assert.Contains("400", errors[0]);   // 错误信息要带状态码，否则问题会被静默吞掉
                }
            }
            finally { listener.Stop(); }
        }

        [Fact]
        public async Task Post_全部失败时回调一次且带次数()
        {
            var (listener, _, port) = StartServer(_ => 503);
            var errors = new List<string>();
            try
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                PluginTaskReporter.Post(http, $"http://127.0.0.1:{port}/report", new { taskId = "t3" },
                    err => { lock (errors) errors.Add(err); }, maxAttempts: 2);

                await Task.Delay(1500);
                lock (errors)
                {
                    Assert.Single(errors);
                    Assert.Contains("2 次", errors[0]);
                }
            }
            finally { listener.Stop(); }
        }

        [Fact]
        public async Task Post_参数不全时直接返回不发请求()
        {
            var (listener, hits, port) = StartServer(_ => 200);
            try
            {
                using var http = new HttpClient();
                PluginTaskReporter.Post(http, "", new { a = 1 });
                PluginTaskReporter.Post(http, $"http://127.0.0.1:{port}/report", null);

                await Task.Delay(400);
                Assert.Equal(0, hits());
            }
            finally { listener.Stop(); }
        }
    }
}
