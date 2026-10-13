using System.Security.Cryptography;
using System.Net.NetworkInformation;
using System.Text;

namespace ThisDLL.Core.Services
{
    /// <summary>终端唯一标识：机器名 + 首块物理网卡 MAC 的 SHA-256（稳定，不随重装变化）</summary>
    public static class MachineId
    {
        private static string _cached;

        public static string Get()
        {
            if (_cached != null) return _cached;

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
    }
}