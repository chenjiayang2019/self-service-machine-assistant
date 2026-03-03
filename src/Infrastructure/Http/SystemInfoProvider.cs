using System.Management;

namespace ThisDLL.Infrastructure.Http
{
    public class SystemInfoProvider
    {
        private readonly Dictionary<string, Func<object>> _providers;
        private readonly Dictionary<string, string> _wmiCache = new();

        public SystemInfoProvider()
        {
            _providers = new Dictionary<string, Func<object>>
            {
                { "computerName", () => Environment.MachineName },
                { "userName", () => Environment.UserName },
                { "osVersion", () => Environment.OSVersion.ToString() },
                { "processorCount", () => Environment.ProcessorCount },
                { "systemDirectory", () => Environment.SystemDirectory },
                { "dotnetVersion", () => Environment.Version.ToString() },
                { "is64BitOperatingSystem", () => Environment.Is64BitOperatingSystem },
                { "systemUptime", () => TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"dd\.hh\:mm\:ss") },
                { "currentTime", () => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                { "localTimeZone", () => TimeZoneInfo.Local.DisplayName },
                { "memoryInfo", () => {
                    var gcMemory = GC.GetGCMemoryInfo();
                    return new { 
                        totalGB = Math.Round(gcMemory.TotalAvailableMemoryBytes / 1073741824.0, 1),
                        heapGB = Math.Round(gcMemory.HeapSizeBytes / 1073741824.0, 1)
                    };
                }},
                { "processPath", () => Environment.ProcessPath },
                { "currentProcessId", () => Environment.ProcessId },
                { "Caption", () => GetWmiInfo("Caption") },
                { "BuildNumber", () => GetWmiInfo("BuildNumber") },
                { "OSArchitecture", () => GetWmiInfo("OSArchitecture") },
                { "SerialNumber", () => GetWmiInfo("SerialNumber") },
                { "Version", () => GetWmiInfo("Version") },
                { "InstallDate", () => GetWmiInfo("InstallDate") },
                { "Manufacturer", () => GetWmiInfo("Manufacturer") },
                { "BootDevice", () => GetWmiInfo("BootDevice") }
            };
        }

        public IReadOnlyList<string> GetAvailableNames() => _providers.Keys.ToList();

        public Dictionary<string, object> GetInfo(string names)
        {
            var result = new Dictionary<string, object>();
            var unknown = new List<string>();

            foreach (var name in names.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (_providers.TryGetValue(name, out var provider))
                {
                    result[name] = provider();
                }
                else
                {
                    unknown.Add(name);
                }
            }

            if (unknown.Count > 0)
                throw new ArgumentException($"Unknown: {string.Join(", ", unknown)}");

            return result;
        }

        private string GetWmiInfo(string property)
        {
            if (_wmiCache.TryGetValue(property, out var cached))
                return cached;

            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM Win32_OperatingSystem");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var value = obj[property]?.ToString();
                    _wmiCache[property] = value;
                    return value;
                }
            }
            catch { }
            return null;
        }
    }
}
