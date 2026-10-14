using ThisDLL.Core.Models;
using ThisDLL.Infrastructure.Reporting;

namespace ThisDLL.Infrastructure.Plugin
{
    /// <summary>
    /// 插件状态采集器适配器：把插件侧的 IPluginStatusProvider 适配为主程序上报 SPI
    /// （IHardwareStatusProvider），使插件无需感知上报协议类型。
    /// 采集器恒上报同一模块名，插件未启动或采集失败时回落 offline，保证后台状态不断流。
    /// </summary>
    public sealed class PluginStatusProviderAdapter : IHardwareStatusProvider
    {
        private readonly AppPluginHost _host;
        private readonly string _pluginId;

        public PluginStatusProviderAdapter(AppPluginHost host, string pluginId)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _pluginId = pluginId ?? throw new ArgumentNullException(nameof(pluginId));
        }

        public string ModuleName => _pluginId;

        public ReportModuleStatus Collect()
        {
            try
            {
                var provider = _host.ResolveStatusProvider(_pluginId);
                if (provider == null)
                {
                    return new ReportModuleStatus
                    {
                        Name = _pluginId,
                        Status = "offline",
                        Detail = new Dictionary<string, object> { ["error"] = "plugin not started" }
                    };
                }

                var status = provider.Collect();
                return new ReportModuleStatus
                {
                    Name = string.IsNullOrWhiteSpace(status?.Name) ? _pluginId : status.Name,
                    Status = string.IsNullOrWhiteSpace(status?.Status) ? "offline" : status.Status,
                    Detail = status?.Detail ?? new Dictionary<string, object>()
                };
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = _pluginId,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }
        }
    }
}
