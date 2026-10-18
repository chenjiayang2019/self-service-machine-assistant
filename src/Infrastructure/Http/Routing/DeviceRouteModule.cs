using System.Net;
using System.Text;
using ThisDLL.Core.Models;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Camera.Plugin;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 设备类路由：<c>GET /devices</c>、<c>POST /device/start</c>、<c>POST /device/stop</c>。
    ///
    /// 自 HttpServer 抽出（原 L512-687 + 设备类型判定辅助方法）。行为保持不变：
    /// 插件引擎枚举结果优先，WMI 结果按硬件 ID 去重后兜底。
    /// </summary>
    internal sealed class DeviceRouteModule : HttpRouteModule
    {
        private static readonly Dictionary<string, List<string>> TypeKeywords = new()
        {
            { "摄像头", new List<string> { "摄像头", "Camera", "USB Video", "Webcam", "视频设备", "Video" } },
            { "USB设备", new List<string> { "USB", "USB Device" } }
        };

        private static readonly Dictionary<string, string> TypeNameMapping = new()
        {
            { "摄像头", "Camera" },
            { "USB设备", "USB" }
        };

        private readonly DeviceManager _deviceManager;
        private readonly CameraPluginHost _pluginHost;
        private readonly Dictionary<string, IDeviceHandler> _deviceHandlers;

        public DeviceRouteModule(Settings settings, Logger logger, DeviceManager deviceManager,
            CameraPluginHost pluginHost, Dictionary<string, IDeviceHandler> deviceHandlers)
            : base(settings, logger)
        {
            _deviceManager = deviceManager;
            _pluginHost = pluginHost;
            _deviceHandlers = deviceHandlers;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/devices"] = HandleDevicesRequestAsync;
            routes["POST:/device/start"] = HandleDeviceStartAsync;
            routes["POST:/device/stop"] = HandleDeviceStopAsync;
        }

        private async Task HandleDevicesRequestAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var resultDevices = new List<DeviceInfo>();

            // 插件引擎：设备以插件自己枚举的结果为准（DeviceID = providerId::physicalId，所见即可开）
            if (_pluginHost != null)
            {
                foreach (var pd in _pluginHost.EnumerateDevices())
                {
                    var deviceId = $"{pd.ProviderId}::{pd.PhysicalId}";
                    resultDevices.Add(new DeviceInfo
                    {
                        DeviceID = deviceId,
                        Name = string.IsNullOrEmpty(pd.Name) ? deviceId : pd.Name,
                        Status = "OK",
                        ConnectionType = "Camera",
                        HardwareID = pd.HardwareId,
                        Description = pd.ProviderId,
                        Provider = pd.ProviderId,
                        SettingsPage = _pluginHost.GetSettingsPage(pd.ProviderId),
                        IsEnabled = true
                    });
                }
            }

            // WMI 兜底：Legacy 引擎全量；插件引擎下去重（已被插件覆盖的设备不再重复列出）
            if (_deviceManager != null)
            {
                var filteredDevices = FilterDevices(_deviceManager.GetAllDevices());
                foreach (var device in filteredDevices)
                {
                    device.ConnectionType = NormalizeDeviceType(device.ConnectionType);

                    if (_pluginHost != null && resultDevices.Any(p =>
                            !string.IsNullOrEmpty(p.HardwareID) && !string.IsNullOrEmpty(device.DeviceID) &&
                            (device.DeviceID.Equals(p.HardwareID, StringComparison.OrdinalIgnoreCase) ||
                             device.DeviceID.StartsWith(p.HardwareID, StringComparison.OrdinalIgnoreCase))))
                    {
                        continue; // 已被插件设备覆盖
                    }

                    resultDevices.Add(device);
                }
            }
            else if (_pluginHost == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new List<object>(), message = "Device manager not available" }, useCamelCase: false);
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = resultDevices }, useCamelCase: false);
        }

        private async Task HandleDeviceStartAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_deviceManager == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.ServiceUnavailable,
                    new { status = "error", message = "Device manager not available" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                if (!doc.RootElement.TryGetProperty("deviceId", out var devId) || string.IsNullOrEmpty(devId.GetString()))
                {
                    await SendBadRequestAsync(context, "deviceId is required");
                    return;
                }

                var deviceId = devId.GetString();
                var connectionType = DetermineDeviceType(deviceId);

                if (_deviceHandlers.TryGetValue(connectionType, out var handler))
                {
                    var result = handler.Start(deviceId);
                    if (result.Success)
                    {
                        var streamUrl = BuildStreamUrl(deviceId);
                        await SendJsonResponseAsync(context, HttpStatusCode.OK,
                            new { status = "success", deviceId, deviceType = connectionType, streamUrl });
                    }
                    else
                    {
                        await SendBadRequestAsync(context, result.Message);
                    }
                }
                else
                {
                    await SendNotFoundAsync(context, $"No handler for device type: {connectionType}");
                }
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("Error starting device", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleDeviceStopAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_deviceManager == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.ServiceUnavailable,
                    new { status = "error", message = "Device manager not available" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                if (!doc.RootElement.TryGetProperty("deviceId", out var devId) || string.IsNullOrEmpty(devId.GetString()))
                {
                    await SendBadRequestAsync(context, "deviceId is required");
                    return;
                }

                var deviceId = devId.GetString();
                var connectionType = DetermineDeviceType(deviceId);

                if (_deviceHandlers.TryGetValue(connectionType, out var handler))
                {
                    var result = handler.Stop(deviceId);
                    await SendJsonResponseAsync(context, result.Success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                        result.Success
                            ? new { status = "success", message = "Device stopped", deviceId }
                            : new { status = "error", message = result.Message });
                }
                else
                {
                    await SendNotFoundAsync(context, $"No handler for device type: {connectionType}");
                }
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("Error stopping device", ex);
                await SendInternalErrorAsync(context);
            }
        }

        // ---------- 设备类型判定与流地址（自 HttpServer 迁移） ----------

        private List<DeviceInfo> FilterDevices(List<DeviceInfo> allDevices)
        {
            var deviceTypes = Settings.DeviceTypes;
            if (deviceTypes == null || deviceTypes.Count == 0)
                return new List<DeviceInfo>();

            var keywords = deviceTypes
                .Where(t => TypeKeywords.ContainsKey(t))
                .SelectMany(t => TypeKeywords[t])
                .Select(k => k.ToLowerInvariant())
                .ToHashSet();

            if (keywords.Count == 0)
                return new List<DeviceInfo>();

            return allDevices.Where(d =>
            {
                var searchText = $"{d.Name} {d.Description} {d.DeviceID} {d.ConnectionType}".ToLowerInvariant();
                return keywords.Any(k => searchText.Contains(k));
            }).ToList();
        }

        private static string NormalizeDeviceType(string deviceType)
        {
            if (string.IsNullOrEmpty(deviceType)) return "Unknown";
            return TypeNameMapping.TryGetValue(deviceType, out var normalized) ? normalized : deviceType;
        }

        private string DetermineDeviceType(string deviceId)
        {
            // 插件引擎：直连格式（providerId::physicalId）或硬件 ID 能被插件路由 → Camera
            if (_pluginHost != null && _pluginHost.TryResolveForDevice(deviceId, out _, out _))
            {
                return "Camera";
            }

            var searchText = deviceId.ToLowerInvariant();

            if (_deviceManager != null)
            {
                var device = _deviceManager.GetDeviceInfo(deviceId);
                if (device != null)
                {
                    searchText = $"{device.Name} {device.Description} {device.ConnectionType} {device.DeviceID}".ToLowerInvariant();
                }
            }

            foreach (var type in TypeKeywords)
            {
                if (type.Value.Any(k => searchText.Contains(k.ToLowerInvariant())))
                {
                    return TypeNameMapping.TryGetValue(type.Key, out var mapped) ? mapped : type.Key;
                }
            }

            return "Unknown";
        }

        private string BuildStreamUrl(string deviceId)
        {
            var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(deviceId))
                .Replace("+", "-")
                .Replace("/", "_")
                .TrimEnd('=');
            return $"http://localhost:{Settings.HttpPort}/stream/{base64}";
        }
    }
}
