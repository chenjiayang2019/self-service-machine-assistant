using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ThisDLL.Core.Models;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Reporting.Hardware
{
    /// <summary>打印机状态采集（WMI Win32_Printer）</summary>
    public class PrinterStatusProvider : IHardwareStatusProvider
    {
        public string ModuleName => "printer";

        public ReportModuleStatus Collect()
        {
            var printers = new List<Dictionary<string, object>>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PrinterStatus, DetectedErrorState, WorkOffline FROM Win32_Printer");
                foreach (var o in searcher.Get())
                {
                    using var printer = (ManagementObject)o;
                    printers.Add(new Dictionary<string, object>
                    {
                        ["name"] = printer["Name"]?.ToString() ?? "",
                        ["printerStatus"] = ToInt(printer["PrinterStatus"]),
                        ["detectedErrorState"] = ToInt(printer["DetectedErrorState"]),
                        ["workOffline"] = ToBool(printer["WorkOffline"])
                    });
                }
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }

            // 状态判定：任一离线/严重错误 → warning；无打印机 → offline
            string status;
            if (printers.Count == 0)
            {
                status = "offline";
            }
            else if (printers.Any(p => Equals(p["workOffline"], true) || Equals(p["detectedErrorState"], 5)))
            {
                status = "warning";
            }
            else
            {
                status = "online";
            }

            return new ReportModuleStatus
            {
                Name = ModuleName,
                Status = status,
                Detail = new Dictionary<string, object> { ["count"] = printers.Count, ["printers"] = printers }
            };
        }

        private static int ToInt(object value) => value is null ? 0 : (int)Convert.ToInt64(value);

        private static bool ToBool(object value) => value is null ? false : Convert.ToBoolean(value);
    }

    /// <summary>读卡器/智能卡设备采集（WMI Win32_PnPEntity 关键字匹配）</summary>
    public class CardReaderStatusProvider : IHardwareStatusProvider
    {
        private static readonly string[] Keywords =
        {
            "读卡", "smart card", "ic reader", "card reader", "ic card"
        };

        public string ModuleName => "cardReader";

        public ReportModuleStatus Collect()
        {
            var names = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, Status, ConfigManagerErrorCode FROM Win32_PnPEntity");
                foreach (var o in searcher.Get())
                {
                    using var device = (ManagementObject)o;
                    var name = device["Name"]?.ToString() ?? "";
                    if (name.Length == 0) continue;

                    var match = Keywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
                    if (!match) continue;

                    names.Add(name);
                    // 命中即返回首个设备状态（避免全量枚举耗时）
                    var errorCode = device["ConfigManagerErrorCode"] == null
                        ? 0
                        : (int)Convert.ToUInt32(device["ConfigManagerErrorCode"]);
                    return new ReportModuleStatus
                    {
                        Name = ModuleName,
                        Status = errorCode == 0 ? "online" : "warning",
                        Detail = new Dictionary<string, object>
                        {
                            ["deviceCount"] = names.Count,
                            ["names"] = names,
                            ["errorCode"] = errorCode
                        }
                    };
                }
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }

            return new ReportModuleStatus
            {
                Name = ModuleName,
                Status = "offline",
                Detail = new Dictionary<string, object> { ["deviceCount"] = 0, ["names"] = names }
            };
        }
    }

    /// <summary>网络状态采集：网卡连通 + 网关延迟（Ping，超时 1 秒）</summary>
    public class NetworkStatusProvider : IHardwareStatusProvider
    {
        public string ModuleName => "network";

        public ReportModuleStatus Collect()
        {
            var detail = new Dictionary<string, object>();
            try
            {
                var gateway = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a != null && a.AddressFamily == AddressFamily.InterNetwork);

                detail["gateway"] = gateway?.ToString() ?? "";

                if (gateway == null)
                {
                    return new ReportModuleStatus
                    {
                        Name = ModuleName,
                        Status = "offline",
                        Detail = detail
                    };
                }

                long latencyMs = -1;
                using (var ping = new Ping())
                {
                    var reply = ping.Send(gateway, 1000);
                    latencyMs = reply.Status == IPStatus.Success ? reply.RoundtripTime : -1;
                    detail["pingStatus"] = reply.Status.ToString();
                }
                detail["latencyMs"] = latencyMs;

                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = latencyMs >= 0 ? "online" : "warning",
                    Detail = detail
                };
            }
            catch (Exception ex)
            {
                return new ReportModuleStatus
                {
                    Name = ModuleName,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }
        }
    }
}