using System.Diagnostics;
using System.Management;
using ThisDLL.Core.Models;

namespace ThisDLL.Core.Services
{
    public class DeviceManager : IDisposable
    {
        private readonly Logger _logger;
        private Dictionary<string, string> _driverVersionCache;
        private List<DeviceInfo> _cachedDevices;
        private DateTime _lastRefreshTime;
        private readonly int _cacheExpirationMs = 5000;
        private readonly object _cacheLock = new();

        public DeviceManager(Logger logger)
        {
            _logger = logger;
            _driverVersionCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _cachedDevices = new List<DeviceInfo>();
            _lastRefreshTime = DateTime.MinValue;
        }

        public List<DeviceInfo> GetAllDevices()
        {
            lock (_cacheLock)
            {
                if (_cachedDevices.Count > 0 && (DateTime.Now - _lastRefreshTime).TotalMilliseconds < _cacheExpirationMs)
                {
                    return _cachedDevices;
                }

                _cachedDevices = RefreshDevicesInternal();
                _lastRefreshTime = DateTime.Now;
                return _cachedDevices;
            }
        }

        public void RefreshDevices()
        {
            lock (_cacheLock)
            {
                _cachedDevices = RefreshDevicesInternal();
                _lastRefreshTime = DateTime.Now;
            }
        }

        private List<DeviceInfo> RefreshDevicesInternal()
        {
            var devices = new List<DeviceInfo>();
            try
            {
                _driverVersionCache.Clear();
                
                using var driverSearcher = new ManagementObjectSearcher("SELECT DeviceID, DriverVersion FROM Win32_PnPSignedDriver");
                foreach (ManagementObject driver in driverSearcher.Get())
                {
                    var deviceId = driver["DeviceID"]?.ToString();
                    if (!string.IsNullOrEmpty(deviceId))
                    {
                        _driverVersionCache[deviceId] = driver["DriverVersion"]?.ToString() ?? string.Empty;
                    }
                }

                using var deviceSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_PnPEntity");
                foreach (ManagementObject device in deviceSearcher.Get())
                {
                    var deviceId = device["DeviceID"]?.ToString() ?? string.Empty;
                    var deviceInfo = new DeviceInfo
                    {
                        DeviceID = deviceId,
                        Name = device["Name"]?.ToString() ?? string.Empty,
                        Description = device["Description"]?.ToString() ?? string.Empty,
                        Status = device["Status"]?.ToString() ?? string.Empty,
                        HardwareID = GetHardwareID(device),
                        DriverVersion = _driverVersionCache.TryGetValue(deviceId, out var version) ? version : string.Empty,
                        ConnectionType = device["PNPClass"]?.ToString() ?? string.Empty,
                        IsEnabled = device["Status"]?.ToString()?.Equals("OK", StringComparison.OrdinalIgnoreCase) ?? false
                    };
                    devices.Add(deviceInfo);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error getting devices", ex);
            }
            return devices;
        }

        public bool EnableDevice(string deviceId)
        {
            return SetDeviceStatus(deviceId, true);
        }

        public bool DisableDevice(string deviceId)
        {
            return SetDeviceStatus(deviceId, false);
        }

        private bool SetDeviceStatus(string deviceId, bool enable)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;

            try
            {
                var action = enable ? "Enable" : "Disable";
                var psCommand = enable 
                    ? $"Enable-PnpDevice -InstanceId '{deviceId}' -Confirm:$false"
                    : $"Disable-PnpDevice -InstanceId '{deviceId}' -Confirm:$false";

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{psCommand}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = Process.Start(psi);
                if (process == null) return false;

                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit(30000);

                if (process.ExitCode == 0)
                {
                    _logger.Info($"Successfully {action.ToLower()}d device: {deviceId}");
                    return true;
                }
                else
                {
                    _logger.Warning($"Failed to {action.ToLower()} device: {deviceId}, ExitCode: {process.ExitCode}, Error: {error}");
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Error {(enable ? "enabling" : "disabling")} device", ex);
            }
            return false;
        }

        private string EscapeDeviceId(string deviceId)
        {
            return deviceId.Replace("\\", "\\\\").Replace("'", "''");
        }

        private string GetHardwareID(ManagementObject device)
        {
            try
            {
                var hardwareIds = device["HardwareID"] as string[];
                return hardwareIds?.Length > 0 ? hardwareIds[0] : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public DeviceInfo GetDeviceInfo(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return null;

            try
            {
                var safeDeviceId = EscapeDeviceId(deviceId);
                using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_PnPEntity WHERE DeviceID = '{safeDeviceId}'");
                foreach (ManagementObject device in searcher.Get())
                {
                    var devId = device["DeviceID"]?.ToString() ?? string.Empty;
                    return new DeviceInfo
                    {
                        DeviceID = devId,
                        Name = device["Name"]?.ToString() ?? string.Empty,
                        Description = device["Description"]?.ToString() ?? string.Empty,
                        Status = device["Status"]?.ToString() ?? string.Empty,
                        HardwareID = GetHardwareID(device),
                        DriverVersion = _driverVersionCache.TryGetValue(devId, out var version) ? version : string.Empty,
                        ConnectionType = device["PNPClass"]?.ToString() ?? string.Empty,
                        IsEnabled = device["Status"]?.ToString()?.Equals("OK", StringComparison.OrdinalIgnoreCase) ?? false
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Error getting device info", ex);
            }
            return null;
        }

        public void Dispose()
        {
        }
    }
}
