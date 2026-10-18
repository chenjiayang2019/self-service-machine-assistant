using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 路由处理签名（与原 HttpServer 内部委托一致，抽到此处以便路由模块复用）。
    /// 参数 path 是已 Trim('/') 的原始大小写路径。
    /// </summary>
    internal delegate Task HttpRouteHandler(HttpListenerContext context, string path);

    /// <summary>
    /// 路由模块基类：一组内聚的接口，自带上报/读体/鉴权等公共动作。
    ///
    /// 拆分动机：HttpServer 原先 2,275 行、35 个 handler 全挤在一个类里，任何改动都要
    /// 回归整条链路且无法单测。抽出模块后，HttpServer 只保留「监听 → 鉴权 → 分发 → 指标」，
    /// 各业务接口按域独立成文件，新增接口不需要再动 HttpServer。
    ///
    /// 约定：模块只通过 <see cref="Register"/> 往路由表登记精确路由，**不改动请求管道**
    /// （鉴权、并发闸门、耗时统计、异常兜底仍由 HttpServer 统一负责），保证拆分零行为变化。
    /// </summary>
    internal abstract class HttpRouteModule
    {
        protected const string ApiKeyHeader = "Api-Key";

        protected static readonly JsonSerializerOptions CamelCaseOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        protected static readonly JsonSerializerOptions PascalCaseOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        protected readonly Settings Settings;
        protected readonly Logger Logger;

        protected HttpRouteModule(Settings settings, Logger logger)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>把本模块的路由登记到路由表（键格式：<c>METHOD:/path</c>，路径小写）</summary>
        public abstract void Register(IDictionary<string, HttpRouteHandler> routes);

        /// <summary>
        /// 前缀式（动态）路由：需要按路径片段分派的接口（如 /overlay/images/{id}）在此处理。
        /// 返回 true 表示已处理。主机在精确路由未命中后按注册顺序依次询问各模块。
        /// </summary>
        public virtual Task<bool> TryHandleDynamic(HttpListenerContext context, string path, string pathLower)
            => Task.FromResult(false);

        protected bool ValidateApiKey(HttpListenerRequest request)
        {
            var apiKey = request.Headers[ApiKeyHeader];
            return !string.IsNullOrEmpty(apiKey) && apiKey == Settings.ApiKey;
        }

        /// <summary>统一 JSON 响应：禁止浏览器启发式缓存（接口均为实时数据）</summary>
        protected async Task SendJsonResponseAsync(HttpListenerContext context, HttpStatusCode statusCode,
            object data, bool useCamelCase = true)
        {
            try
            {
                var options = useCamelCase ? CamelCaseOptions : PascalCaseOptions;
                var json = JsonSerializer.Serialize(data, options);
                var buffer = Encoding.UTF8.GetBytes(json);

                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength64 = buffer.Length;
                context.Response.StatusCode = (int)statusCode;
                context.Response.Headers["Cache-Control"] = "no-store";
                await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            catch (Exception ex)
            {
                Logger.Error("[SendResponseAsync] Error", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        protected Task SendBadRequestAsync(HttpListenerContext context, string message)
            => SendJsonResponseAsync(context, HttpStatusCode.BadRequest, new { status = "error", message });

        protected Task SendNotFoundAsync(HttpListenerContext context, string message)
            => SendJsonResponseAsync(context, HttpStatusCode.NotFound, new { status = "error", message });

        protected Task SendInternalErrorAsync(HttpListenerContext context)
            => SendJsonResponseAsync(context, HttpStatusCode.InternalServerError,
                new { status = "error", message = "Internal server error" });


        /// <summary>查询串取值（大小写不敏感）；key 不存在返回 null</summary>
        protected static string GetQueryValue(string query, string key)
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

        protected Task SendMethodNotAllowedAsync(HttpListenerContext context)
            => SendJsonResponseAsync(context, HttpStatusCode.MethodNotAllowed,
                new { status = "error", message = "Method not allowed" });

        protected static async Task<string> ReadRequestBodyAsync(HttpListenerContext context)
        {
            using var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding);
            return await reader.ReadToEndAsync();
        }

        protected static int GetCountFromQuery(string query, int defaultValue)
        {
            if (string.IsNullOrEmpty(query) || !query.Contains("count=")) return defaultValue;

            var countStr = query.Split("count=")[1].Split("&")[0];
            return int.TryParse(countStr, out var count) ? count : defaultValue;
        }

        protected static void SafeCloseResponse(HttpListenerContext context)
        {
            try { context.Response.Close(); }
            catch { /* 客户端已断开：关闭响应失败不影响主流程 */ }
        }
    }
}
