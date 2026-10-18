using System.Net;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 系统类只读路由：<c>GET /system/info</c>、<c>/system/logs</c>、<c>/system/errors</c>。
    /// 自 HttpServer 抽出（原 L1461-1519），行为不变。
    /// </summary>
    internal sealed class SystemRouteModule : HttpRouteModule
    {
        private const int DefaultLogCount = 100;

        private readonly SystemInfoProvider _systemInfoProvider;

        public SystemRouteModule(Settings settings, Logger logger, SystemInfoProvider systemInfoProvider)
            : base(settings, logger)
        {
            _systemInfoProvider = systemInfoProvider;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/system/info"] = HandleSystemInfoRequestAsync;
            routes["GET:/system/logs"] = HandleSystemLogsRequestAsync;
            routes["GET:/system/errors"] = HandleSystemErrorsRequestAsync;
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
            var logs = Logger.GetRecentLogs(count);
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new { status = "success", count = logs.Count, data = logs });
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
