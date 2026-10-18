using System.Net;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Infrastructure.Reporting;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 状态上报与远程升级路由：<c>GET /report/status</c>、<c>GET /upgrade/status</c>、
    /// <c>POST /upgrade/check-now</c>。自 HttpServer 抽出，行为不变。
    ///
    /// 上报服务是构造后注入的（<see cref="HttpServer.SetReportService"/>），
    /// 故这里用取值委托而不是实例，避免模块持有过期引用。
    /// </summary>
    internal sealed class ReportUpgradeRouteModule : HttpRouteModule
    {
        private readonly Func<StatusReportService> _reportService;
        private readonly UpgradeService _upgradeService;

        public ReportUpgradeRouteModule(Settings settings, Logger logger,
            Func<StatusReportService> reportService, UpgradeService upgradeService)
            : base(settings, logger)
        {
            _reportService = reportService;
            _upgradeService = upgradeService;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/report/status"] = HandleReportStatusAsync;
            routes["GET:/upgrade/status"] = HandleUpgradeStatusAsync;
            routes["POST:/upgrade/check-now"] = HandleUpgradeCheckNowAsync;
        }

        private async Task HandleReportStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var reportService = _reportService();
            if (reportService == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { enabled = false, reason = "report service not initialized" } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = reportService.GetStatus() });
        }

        private async Task HandleUpgradeStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_upgradeService == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { phase = "idle", reason = "upgrade service not initialized" } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = _upgradeService.GetStatus() });
        }

        private async Task HandleUpgradeCheckNowAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_upgradeService == null)
            {
                await SendBadRequestAsync(context, "Upgrade service not initialized");
                return;
            }

            _upgradeService.CheckNow();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", message = "Version check triggered" });
        }
    }
}
