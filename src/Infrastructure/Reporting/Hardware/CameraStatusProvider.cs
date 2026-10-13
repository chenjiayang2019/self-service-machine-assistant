using ThisDLL.Core.Models;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Reporting.Hardware
{
    /// <summary>摄像头状态采集（经 ICameraHandler 门面，Legacy 与 Plugin 引擎通用）</summary>
    public class CameraStatusProvider : IHardwareStatusProvider
    {
        private readonly ICameraHandler _cameraHandler;

        public string ModuleName => "camera";

        public CameraStatusProvider(ICameraHandler cameraHandler)
        {
            _cameraHandler = cameraHandler;
        }

        public ReportModuleStatus Collect()
        {
            try
            {
                var deviceIds = _cameraHandler?.GetActiveDeviceIds() ?? Array.Empty<string>();
                var cameras = new List<Dictionary<string, object>>();

                foreach (var deviceId in deviceIds)
                {
                    var ageMs = _cameraHandler.GetLastFrameAgeMs(deviceId);
                    cameras.Add(new Dictionary<string, object>
                    {
                        ["deviceId"] = deviceId,
                        ["running"] = true,
                        ["lastFrameAgeMs"] = ageMs < 0 ? -1 : (int)ageMs
                    });
                }

                // 状态判定：有取流中的摄像头 → online；离线帧龄超过 10 秒 → warning；无 → offline
                string status;
                if (cameras.Count == 0)
                {
                    status = "offline";
                }
                else if (cameras.Any(c => (int)c["lastFrameAgeMs"] > 10_000 || (int)c["lastFrameAgeMs"] < 0))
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
                    Detail = new Dictionary<string, object> { ["count"] = cameras.Count, ["cameras"] = cameras }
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