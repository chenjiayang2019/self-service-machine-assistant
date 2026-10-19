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

        /// <summary>
        /// 异步上报（调用即返回，不阻塞执行路径；失败只回调日志）。
        ///
        /// 可靠性：**带短重试**（默认 3 次，退避 200/500ms）。
        /// 原先只发一次，一次网络抖动或控制中心正在重启就把这条结果永久丢掉 ——
        /// 表现正是「任务永远停在执行中」（一天内被排查过三次的那类问题）。
        /// 重试只在传输失败或非 2xx 时发生；服务端按「设备 + 任务」取最新一条统计，
        /// 因此极端情况下重复上报不会污染任务结论。
        ///
        /// 同时**检查响应状态码**：原先忽略 PostAsync 的返回值，服务端返回 400/401
        /// （协议字段不匹配、令牌失效）也会被当作上报成功，问题被静默吞掉。
        /// </summary>
        public static void Post(HttpClient httpClient, string url, object payload,
            Action<string> onError = null, int maxAttempts = 3)
        {
            if (httpClient == null || string.IsNullOrEmpty(url) || payload == null) return;

            _ = Task.Run(async () =>
            {
                var json = JsonSerializer.Serialize(payload, JsonOptions);
                var maxTry = Math.Max(1, maxAttempts);
                string lastError = null;
                var attempt = 0;

                for (var i = 1; i <= maxTry; i++)
                {
                    attempt = i;
                    try
                    {
                        using var cts = new CancellationTokenSource(5000);
                        using var content = new StringContent(json, Encoding.UTF8, "application/json");
                        using var response = await httpClient.PostAsync(url, content, cts.Token);

                        if (response.IsSuccessStatusCode) return;

                        // 非 2xx：把状态码与响应体摘要带出来，否则 400 会被误当成功
                        var body = string.Empty;
                        try { body = await response.Content.ReadAsStringAsync(cts.Token); } catch { /* 摘要读不出不影响结论 */ }
                        if (body.Length > 200) body = body.Substring(0, 200) + "…";
                        lastError = $"HTTP {(int)response.StatusCode} {response.StatusCode}"
                                    + (string.IsNullOrWhiteSpace(body) ? "" : $"：{body}");

                        // 4xx 是调用方问题（字段/令牌），重试无意义，直接退出
                        if ((int)response.StatusCode >= 400 && (int)response.StatusCode < 500) break;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                    }

                    if (i < maxTry)
                    {
                        try { await Task.Delay(i == 1 ? 200 : 500); } catch { return; }
                    }
                }

                try { onError?.Invoke(attempt > 1 ? $"尝试 {attempt} 次仍失败：{lastError}" : lastError); }
                catch { /* 日志回调自身异常不得外溢 */ }
            });
        }
    }
}
