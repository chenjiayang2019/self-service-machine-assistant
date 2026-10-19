using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 插件任务结果上报的公共实现：把「序列化 + 5s 超时 + 后台 fire-and-forget + 失败只记日志」
    /// 这段样板收拢到一处（nginx / system 两个插件服务原本各抄一份，改超时或加重试要改两遍）。
    ///
    /// 只统一**传输层**：上报载荷（字段与语义）仍由各服务自己拼——它们的 stage/result 约定不同，
    /// 强行统一载荷等于制造一个更大的耦合点。这也是为什么没有把整套「轮询→执行→上报」并成一个基类：
    /// system 插件还有「重启/关机前写 pending、下次开机补报」的两阶段链路，套不进通用轮询模型。
    /// </summary>
    public static class PluginTaskReporter
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
        };

        /// <summary>异步上报（调用即返回，不阻塞执行路径；失败只回调日志）</summary>
        public static void Post(HttpClient httpClient, string url, object payload, Action<string> onError = null)
        {
            if (httpClient == null || string.IsNullOrEmpty(url) || payload == null) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    var json = JsonSerializer.Serialize(payload, JsonOptions);
                    using var cts = new CancellationTokenSource(5000);
                    using var content = new StringContent(json, Encoding.UTF8, "application/json");
                    await httpClient.PostAsync(url, content, cts.Token);
                }
                catch (Exception ex)
                {
                    try { onError?.Invoke(ex.Message); } catch { /* 日志回调自身异常不得外溢 */ }
                }
            });
        }
    }
}
