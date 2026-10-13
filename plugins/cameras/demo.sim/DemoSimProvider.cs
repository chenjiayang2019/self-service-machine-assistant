using OpenCvSharp;
using ThisDLL.Camera.Abstractions;

namespace ThisDLL.Camera.Plugins.DemoSim
{
    /// <summary>
    /// 模拟摄像头插件（接入模板示例）：不依赖真实硬件，按私有配置生成测试图案。
    /// 私有配置存于本插件目录 config.json，通过主程序
    /// GET/POST /camera/plugins/{id}/config 读写，修改下一帧即生效。
    /// </summary>
    public sealed class DemoSimProvider : ICameraProvider
    {
        private sealed class SimConfig
        {
            public string Pattern { get; set; } = "gradient";
            public int Width { get; set; } = 640;
            public int Height { get; set; } = 480;
            public int[] AccentBgr { get; set; } = new[] { 255, 140, 80 };
            public bool ShowTimestamp { get; set; } = true;
        }

        private const string ConfigFileName = "config.json";

        private Mat _frame;
        private bool _opened;
        private int _tick;

        public string ProviderId => "demo.sim";

        public string DisplayName => "模拟摄像头 (测试图案)";

        public Version ContractVersion => new(1, 0);

        public CameraCapabilities GetCapabilities()
        {
            return new CameraCapabilities
            {
                Resolutions = new[] { "640x480", "1280x720" },
                FpsOptions = new[] { 30, 25, 15 },
                SupportsEnumeration = true
            };
        }

        public IReadOnlyList<CameraDeviceDescriptor> Enumerate()
        {
            // 虚拟设备固定一台：physicalId = "0"
            return new List<CameraDeviceDescriptor>
            {
                new CameraDeviceDescriptor
                {
                    PhysicalId = "0",
                    Name = "模拟摄像头 (测试图案)",
                    HardwareId = $"demo.sim://virtual/0",
                    ProviderId = ProviderId
                }
            };
        }

        public bool Open(string physicalId, CameraOpenOptions options)
        {
            // 虚拟设备只有一台（"0"），其余拒绝
            if (physicalId != "0") return false;
            _opened = true;
            _tick = 0;
            return true;
        }

        public bool ReadFrame(out VideoFrame frame, int timeoutMs)
        {
            frame = null;
            if (!_opened) return false;

            try
            {
                var config = LoadConfig();
                var width = Math.Clamp(config.Width, 160, 1920);
                var height = Math.Clamp(config.Height, 120, 1080);
                var accent = new Scalar(
                    config.AccentBgr?.Length == 3 ? config.AccentBgr[0] : 255,
                    config.AccentBgr?.Length == 3 ? config.AccentBgr[1] : 140,
                    config.AccentBgr?.Length == 3 ? config.AccentBgr[2] : 80);

                DrawPattern(config.Pattern?.ToLowerInvariant() ?? "gradient", width, height, accent);
                OverlayInfo(config);

                frame = new VideoFrame(_frame); // Mat 由本插件持有并复用
                _tick++;
                return true;
            }
            catch
            {
                frame = null;
                return false;
            }
        }

        private void DrawPattern(string pattern, int width, int height, Scalar accent)
        {
            _frame?.Dispose();
            _frame = new Mat(height, width, MatType.CV_8UC3, new Scalar(24, 24, 28));

            switch (pattern)
            {
                case "checkerboard":
                    var cell = Math.Max(40, width / 10);
                    for (var y = 0; y < height; y += cell)
                    {
                        for (var x = 0; x < width; x += cell)
                        {
                            if (((x / cell) + (y / cell)) % 2 == 0)
                            {
                                Cv2.Rectangle(_frame, new Rect(x, y, cell, cell), new Scalar(52, 52, 60), -1);
                            }
                        }
                    }
                    // 移动高亮块
                    var bx = (int)((_tick * 3) % (width - cell));
                    Cv2.Rectangle(_frame, new Rect(bx, height / 2 - cell / 2, cell, cell), accent, -1);
                    break;

                case "bouncing":
                    var t = _tick % 120;
                    var cx = (int)(width * (t < 60 ? t / 60.0 : (120 - t) / 60.0));
                    var cy = height / 2 + (int)(height * 0.2 * Math.Sin(_tick * 0.08));
                    Cv2.Circle(_frame, cx, cy, Math.Min(width, height) / 8, accent, -1);
                    Cv2.Line(_frame, 0, height / 2, width, height / 2, new Scalar(70, 70, 80), 1);
                    break;

                default: // gradient：滚动渐变条纹
                    var bandHeight = Math.Max(30, height / 10);
                    var offset = (_tick * 4) % (bandHeight * 2);
                    for (var y = -bandHeight * 2; y < height + bandHeight; y += bandHeight * 2)
                    {
                        Cv2.Rectangle(_frame, new Rect(0, y + offset, width, bandHeight), accent, -1);
                    }
                    break;
            }
        }

        private void OverlayInfo(SimConfig config)
        {
            Cv2.PutText(_frame, $"DEMO SIM  pattern={config.Pattern}", new OpenCvSharp.Point(16, 34),
                HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
            if (config.ShowTimestamp)
            {
                Cv2.PutText(_frame, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), new OpenCvSharp.Point(16, 64),
                    HersheyFonts.HersheySimplex, 0.6, new Scalar(180, 220, 255), 1);
            }
        }

        private SimConfig LoadConfig()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "plugins", "cameras", ProviderId, ConfigFileName);
                if (!File.Exists(path)) return new SimConfig();
                return System.Text.Json.JsonSerializer.Deserialize<SimConfig>(
                    File.ReadAllText(path), new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    }) ?? new SimConfig();
            }
            catch
            {
                return new SimConfig(); // 配置损坏时按默认渲染
            }
        }

        public void Close()
        {
            _opened = false;
        }

        public void Dispose()
        {
            Close();
            _frame?.Dispose();
        }
    }
}