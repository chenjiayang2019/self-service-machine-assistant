using System.Management;
using OpenCvSharp;
using ThisDLL.Camera.Abstractions;

namespace ThisDLL.Camera.Plugins.UvcDshow
{
    /// <summary>
    /// USB UVC 摄像头插件（DirectShow 后端）。由 OpenCvSharp VideoCapture 驱动，
    /// 通过 WMI 枚举物理设备并按序号映射 DSHOW 索引。一个实例对应一台已打开设备。
    /// </summary>
    public sealed class UvcDshowProvider : ICameraProvider
    {
        private const int DefaultWidth = 640;
        private const int DefaultHeight = 480;
        private const int DefaultFps = 30;

        private VideoCapture _capture;
        private readonly Mat _frame = new();
        private bool _opened;
        private string _openPhysicalId;

        public string ProviderId => "uvc.dshow";

        public string DisplayName => "USB UVC 摄像头 (DirectShow)";

        public Version ContractVersion => new(1, 0);

        public CameraCapabilities GetCapabilities()
        {
            return new CameraCapabilities
            {
                Resolutions = new[] { "640x480", "1280x720", "1920x1080" },
                FpsOptions = new[] { 30, 25, 15 },
                SupportsEnumeration = true
            };
        }

        public IReadOnlyList<CameraDeviceDescriptor> Enumerate()
        {
            var list = new List<CameraDeviceDescriptor>();
            try
            {
                // WMI 枚举相机类 PnP 设备；PhysicalId = 枚举序号（映射 DSHOW 索引）
                using var searcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, Name, PNPClass FROM Win32_PnPEntity");
                var index = 0;
                foreach (var o in searcher.Get())
                {
                    using var device = (ManagementObject)o;
                    var pnpClass = device["PNPClass"]?.ToString() ?? "";
                    var name = device["Name"]?.ToString() ?? "";
                    var hardwareId = device["DeviceID"]?.ToString() ?? "";

                    var isCamera = pnpClass.Equals("Camera", StringComparison.OrdinalIgnoreCase) ||
                                   pnpClass.Equals("Image", StringComparison.OrdinalIgnoreCase);
                    if (!isCamera || hardwareId.Length == 0) continue;

                    list.Add(new CameraDeviceDescriptor
                    {
                        PhysicalId = index.ToString(),
                        Name = name,
                        HardwareId = hardwareId,
                        ProviderId = ProviderId
                    });
                    index++;
                }
            }
            catch
            {
                // 枚举失败返回空列表，交由主机侧降级处理
            }
            return list;
        }

        public bool Open(string physicalId, CameraOpenOptions options)
        {
            try
            {
                if (_opened && _openPhysicalId == physicalId)
                {
                    return true; // 复用已打开设备
                }
                if (_opened)
                {
                    Close(); // 切换设备
                }

                if (!int.TryParse(physicalId, out var index))
                {
                    index = 0;
                }

                var capture = new VideoCapture();
                capture.Set(VideoCaptureProperties.BufferSize, 1);
                capture.Open(index, VideoCaptureAPIs.DSHOW);

                if (!capture.IsOpened())
                {
                    capture.Dispose();
                    return false;
                }

                capture.Set(VideoCaptureProperties.FrameWidth, options?.Width ?? DefaultWidth);
                capture.Set(VideoCaptureProperties.FrameHeight, options?.Height ?? DefaultHeight);
                capture.Set(VideoCaptureProperties.Fps, options?.Fps ?? DefaultFps);
                capture.Set(VideoCaptureProperties.BufferSize, 1);
                capture.Set(VideoCaptureProperties.AutoFocus, 1);
                capture.Set(VideoCaptureProperties.AutoExposure, 1);

                // 预热：等待首帧稳定（与 Legacy 引擎行为一致）
                using var warmup = new Mat();
                for (var i = 0; i < 3; i++)
                {
                    capture.Read(warmup);
                    if (!warmup.Empty()) break;
                    Thread.Sleep(50);
                }

                _capture = capture;
                _openPhysicalId = physicalId;
                _opened = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool ReadFrame(out VideoFrame frame, int timeoutMs)
        {
            frame = null;
            if (!_opened || _capture == null || !_capture.IsOpened())
            {
                return false;
            }

            try
            {
                if (!_capture.Read(_frame) || _frame.Empty())
                {
                    return false;
                }
                frame = new VideoFrame(_frame); // Mat 由本插件持有并复用
                return true;
            }
            catch
            {
                frame = null;
                return false;
            }
        }

        public void Close()
        {
            try
            {
                _capture?.Release();
                _capture?.Dispose();
            }
            catch { }
            _capture = null;
            _opened = false;
            _openPhysicalId = null;
        }

        public void Dispose()
        {
            Close();
            _frame?.Dispose();
        }
    }
}