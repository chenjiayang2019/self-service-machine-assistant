using System.Net;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 系统类只读路由：<c>GET /system/info</c>、<c>/system/logs</c>、<c>/system/errors</c>、
    /// <c>/system/metrics</c>。前三者自 HttpServer 抽出（行为不变）；
    /// metrics 为新增：把内存里已有的运行期指标一次性暴露，供巡检页判断「终端是不是变慢/变卡」。
    /// </summary>
    internal sealed class SystemRouteModule : HttpRouteModule
    {
        private const int DefaultLogCount = 100;

        private readonly SystemInfoProvider _systemInfoProvider;
        private readonly Func<HttpServer.ServerStatistics> _statistics;
        private readonly ICameraHandler _cameraHandler;

        public SystemRouteModule(Settings settings, Logger logger, SystemInfoProvider systemInfoProvider,
            Func<HttpServer.ServerStatistics> statistics, ICameraHandler cameraHandler)
            : base(settings, logger)
        {
            _systemInfoProvider = systemInfoProvider;
            _statistics = statistics;
            _cameraHandler = cameraHandler;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/system/info"] = HandleSystemInfoRequestAsync;
            routes["GET:/system/logs"] = HandleSystemLogsRequestAsync;
            routes["GET:/system/errors"] = HandleSystemErrorsRequestAsync;
            routes["GET:/system/metrics"] = HandleMetricsRequestAsync;
        }

        /// <summary>
        /// 运行期指标：HTTP 统计 + 活跃设备与帧龄 + 进程资源。
        /// 帧龄（距最近一帧的毫秒数）是「画面卡住」最直接的信号：
        /// 相机被占用或采集中断时，它会持续增大，而其他指标看起来一切正常。
        /// </summary>
        private async Task HandleMetricsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var stats = _statistics?.Invoke();

            var frameAge = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            string[] activeDevices = Array.Empty<string>();
            try
            {
                activeDevices = _cameraHandler?.GetActiveDeviceIds() ?? Array.Empty<string>();
                foreach (var id in activeDevices)
                {
                    frameAge[id] = Math.Round(_cameraHandler.GetLastFrameAgeMs(id), 1);
                }
            }
            catch (Exception ex)
            {
                // 指标接口本身不能因为某个设备状态异常而整体失败
                Logger.Debug($"[Metrics] 采集设备帧龄失败：{ex.Message}");
            }

            using var process = System.Diagnostics.Process.GetCurrentProcess();

            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    uptimeSec = (long)(stats?.Uptime.TotalSeconds ?? 0),
                    totalRequests = stats?.TotalRequests ?? 0,
                    failedRequests = stats?.FailedRequests ?? 0,
                    failureRate = (stats?.TotalRequests ?? 0) > 0
                        ? Math.Round((double)(stats.FailedRequests) / stats.TotalRequests, 4)
                        : 0.0,
                    avgResponseTimeMs = Math.Round(stats?.AverageResponseTimeMs ?? 0, 1),
                    activeRequests = stats?.ActiveConnections ?? 0,
                    activeDevices,
                    frameAgeMs = frameAge,
                    process = new
                    {
                        workingSetMB = Math.Round(process.WorkingSet64 / 1024.0 / 1024.0, 1),
                        gcHeapMB = Math.Round(GC.GetTotalMemory(false) / 1024.0 / 1024.0, 1),
                        threadCount = process.Threads.Count,
                        handleCount = process.HandleCount
                    }
                }
            });
        }

        private async Task HandleSystemInfoRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var queryString = context.Request.Url.Query;

            if (string.IsNullOrEmpty(queryString) || !queryString.StartsWith("?name="))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.BadRequest,
                    new { status = "error", message = "Missing required parameter: name", available = _systemInfoProvider.GetAvailableNames() });
                return;
            }

            var requestedInfo = Uri.UnescapeDataString(queryString.Substring(6));

            try
            {
                var result = _systemInfoProvider.GetInfo(requestedInfo);
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", data = result });
            }
            catch (ArgumentException ex)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.BadRequest,
                    new { status = "error", message = ex.Message, available = _systemInfoProvider.GetAvailableNames() });
            }
        }

        private async Task HandleSystemLogsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            // ?category=NginxTaskService —— 按日志行里的 [分类] 段过滤，排障时不必在混合日志里肉眼翻
            var category = GetQueryValue(context.Request.Url.Query, "category");
            var logs = Logger.GetRecentLogs(count, category: category);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = logs.Count, category = category ?? "", data = logs });
        }

        private async Task HandleSystemErrorsRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var count = GetCountFromQuery(context.Request.Url.Query, DefaultLogCount);
            var errors = Logger.GetErrors(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = errors.Count, data = errors });
        }
    }
}
