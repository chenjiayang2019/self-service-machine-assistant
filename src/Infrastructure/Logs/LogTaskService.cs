using System.Text.Json;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Logs;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Infrastructure.Logs
{
    /// <summary>
    /// 日志采集任务服务（终端侧）——R1 首个迁移目标：轮询/门控/退避/上报/密钥头已交给通用
    /// <see cref="RemoteTaskWorker"/>，本类只保留「怎么执行」（列日志清单 / 取指定日志文件）。
    /// 只读白名单见 <see cref="LogCatalog"/>；未配置服务器地址时 worker 自动空转不发请求。
    /// </summary>
    public sealed class LogTaskService : IDisposable
    {
        private readonly RemoteTaskWorker _worker;

        public LogTaskService(Settings settings, Logger logger, ServerConfigService serverConfigService)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (logger == null) throw new ArgumentNullException(nameof(logger));
            if (serverConfigService == null) throw new ArgumentNullException(nameof(serverConfigService));

            _worker = new RemoteTaskWorker(new RemoteTaskOptions
            {
                Name = "LogTask",
                BaseUrlProvider = () => serverConfigService.ResolveBaseUrl(),
                DeviceIdProvider = () => MachineId.Get(),
                TasksPath = "/api/terminal/logs/tasks",
                ReportPath = "/api/terminal/logs/report",
                IntervalSecProvider = () => 20,
                EnabledProvider = () => true,
                TimeoutMs = Math.Max(settings.Reporting?.TimeoutMs ?? 5000, 5000),
                Log = logger.Info,
                Executor = ExecuteAsync
            });
        }

        public void Start() => _worker.Start();

        public void Dispose() => _worker.Dispose();

        /// <summary>执行单个日志任务：inventory=列清单，file=取文件（安全约束全在 LogCatalog 内）</summary>
        private static Task<RemoteTaskResult> ExecuteAsync(JsonElement task, CancellationToken token)
        {
            var taskId = task.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            var kind = task.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "") : "";
            var type = task.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;

            // 兼容 file / fileName 两种命名（后台契约用 file，早期字段名曾用 fileName）
            string file = null;
            if (task.TryGetProperty("file", out var fEl) && fEl.ValueKind == JsonValueKind.String) file = fEl.GetString();
            else if (task.TryGetProperty("fileName", out var fnEl) && fnEl.ValueKind == JsonValueKind.String) file = fnEl.GetString();

            var ok = true;
            var message = "";
            object payload;

            try
            {
                if (string.Equals(kind, "inventory", StringComparison.OrdinalIgnoreCase))
                {
                    payload = new { files = LogCatalog.Inventory(type) };
                }
                else if (string.Equals(kind, "file", StringComparison.OrdinalIgnoreCase))
                {
                    var content = LogCatalog.Read(type, file, out var error);
                    ok = content != null;
                    message = error ?? "";
                    payload = new
                    {
                        type,
                        file,
                        content = content ?? "",
                        truncated = content != null && content.StartsWith("[已截断]", StringComparison.Ordinal)
                    };
                }
                else
                {
                    ok = false;
                    message = $"未知任务类型：{kind}";
                    payload = new { };
                }
            }
            catch (Exception ex)
            {
                ok = false;
                message = ex.Message;
                payload = new { };
            }

            return Task.FromResult(new RemoteTaskResult { TaskId = taskId, Ok = ok, Message = message, Payload = payload });
        }
    }
}
