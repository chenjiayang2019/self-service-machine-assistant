using System.Management;
using System.Security.Cryptography;
using System.Net.NetworkInformation;
using System.Text;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 终端唯一标识：优先取机器硬件序列号（BIOS 序列号 / 主板 UUID，不随系统重装变化），
    /// 取不到时回退为「机器名 + 首块物理网卡 MAC」的 SHA-256。统一以 SM- 前缀对外，便于管理端识别。
    /// </summary>
    public static class MachineId
    {
        private static string _cached;

        public static string Get()
        {
            if (_cached != null) return _cached;

            // 1) 硬件序列号（跨重装稳定）
            var serial = TryGetHardwareSerial();
            if (!string.IsNullOrEmpty(serial))
            {
                _cached = "SM-" + Normalize(serial);
                return _cached;
            }

            // 2) 回退：机器名 + 首块物理网卡 MAC 的哈希
            try
            {
                var mac = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .Select(n => n.GetPhysicalAddress().ToString())
                    .FirstOrDefault(a => !string.IsNullOrEmpty(a)) ?? "";

                var raw = $"{Environment.MachineName}|{mac}";
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
                _cached = "SM-" + Convert.ToHexString(hash)[..16];
            }
            catch
            {
                _cached = "SM-" + Environment.MachineName;
            }

            return _cached;
        }

        /// <summary>读取硬件序列号（主板 UUID 优先，其次 BIOS 序列号），无效时返回空</summary>
        private static string TryGetHardwareSerial()
        {
            var candidates = new[]
            {
                "SELECT UUID FROM Win32_ComputerSystemProduct",
                "SELECT SerialNumber FROM Win32_BIOS"
            };

            foreach (var query in candidates)
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(query);
                    foreach (var obj in searcher.Get())
                    {
                        var value = obj["UUID"] as string ?? obj["SerialNumber"] as string;
                        if (IsValidSerial(value))
                        {
                            return value.Trim();
                        }
                    }
                }
                catch
                {
                    // 忽略单条查询失败，继续尝试下一来源
                }
            }

            return "";
        }

        /// <summary>过滤空值、全 0、以及厂商未烧录的占位序列号</summary>
        private static bool IsValidSerial(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;

            var v = value.Trim();
            if (v.Length < 4) return false;

            // 全 0 / 全 F（部分厂商未写入时返回）
            if (v.All(c => c == '0' || c == 'F' || c == 'f' || c == '-' || c == ' ')) return false;

            var placeholders = new[]
            {
                "to be filled by o.e.m.", "to be filled", "default string",
                "system serial number", "none", "not specified", "oem",
                "system manufacturer", "system product name", "base board serial number"
            };
            var lower = v.ToLowerInvariant();
            return !placeholders.Any(p => lower == p || lower.Contains(p));
        }

        /// <summary>归一化为 ID 片段：仅保留字母数字，转大写</summary>
        private static string Normalize(string serial)
        {
            var sb = new StringBuilder(serial.Length);
            foreach (var c in serial)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
            }
            return sb.Length > 0 ? sb.ToString() : "UNKNOWN";
        }
    }
}
