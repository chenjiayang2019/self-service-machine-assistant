using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using OpenCvSharp;
using ThisDLL.Camera.Abstractions;

namespace ThisDLL.Camera.Plugins.UvcDshow
{
    /// <summary>
    /// USB UVC 摄像头插件（DirectShow 后端）。由 OpenCvSharp VideoCapture 驱动，
    /// 通过 DirectShow 枚举物理设备，索引与 VideoCapture.Open(index, DSHOW) 一致，
    /// 再经 WMI 兜底。一个实例对应一台已打开设备。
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
        private CameraCapabilities _capabilities;

        public string ProviderId => "uvc.dshow";

        public string DisplayName => "USB UVC 摄像头 (DirectShow)";

        public Version ContractVersion => new(1, 0);

        public CameraCapabilities GetCapabilities()
        {
            try
            {
                if (_capabilities != null) return _capabilities;
                _capabilities = QueryRealCapabilities();
                return _capabilities;
            }
            catch (Exception ex)
            {
                Diag($"GetCapabilities 异常：{ex.GetType().Name}: {ex.Message}");
                return FallbackCapabilities();
            }
        }

        /// <summary>探针兜底能力（设备查询失败时使用），保持与旧默认值一致。</summary>
        private static CameraCapabilities FallbackCapabilities() =>
            new CameraCapabilities
            {
                Resolutions = new[] { "640x480", "1280x720", "1920x1080" },
                FpsOptions = new[] { 30, 25, 15 },
                SupportsEnumeration = true
            };

        /// <summary>待探测的候选分辨率（设置后读回实际接受值，自然收敛到设备真实支持项）。</summary>
        private static readonly (int W, int H)[] CandidateResolutions =
        {
            (320, 240), (640, 360), (640, 480), (800, 600), (1024, 768),
            (1280, 720), (1280, 960), (1600, 1200), (1920, 1080),
            (2560, 1440), (3840, 2160)
        };

        /// <summary>
        /// 真实采集 UVC 设备支持的分辨率/帧率：按枚举到的设备索引，逐个用 OpenCvSharp VideoCapture
        /// 打开（DSHOW→MSMF 兜底），设置候选分辨率并读回实际接受值，读取相机原生帧率，取并集。
        /// 结果与设备绑定并缓存到实例（AcquireProbe 复用同一实例）；任何失败（设备被占/无设备/异常）
        /// 均回退默认值，绝不向主机抛出。规避 COM IAMStreamConfig 直查（本机 DShow 枚举被拦截）。
        /// </summary>
        private CameraCapabilities QueryRealCapabilities()
        {
            try
            {
                var indices = ResolveProbeIndices();
                var resSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var fpsSet = new HashSet<int>();

                foreach (var index in indices)
                {
                    ProbeDeviceCapabilities(index, resSet, fpsSet);
                }

                if (resSet.Count == 0 && fpsSet.Count == 0)
                {
                    return FallbackCapabilities();
                }

                return new CameraCapabilities
                {
                    Resolutions = resSet.OrderBy(ParseResolution).ToArray(),
                    FpsOptions = fpsSet.OrderBy(x => x).ToArray(),
                    SupportsEnumeration = true
                };
            }
            catch (Exception ex)
            {
                Diag($"GetCapabilities 查询失败：{ex.GetType().Name}: {ex.Message}");
                return FallbackCapabilities();
            }
        }

        /// <summary>确定要探测的设备索引：优先用枚举真实索引，DSHOW 不可用则 WMI 兜底索引，再不行直接探测 0..8。</summary>
        private List<int> ResolveProbeIndices()
        {
            var indices = new List<int>();
            try { foreach (var d in DshowVideoInputEnumerator.Enumerate()) indices.Add(d.Index); }
            catch { }

            if (indices.Count == 0)
            {
                try
                {
                    foreach (var d in EnumerateViaWmi())
                    {
                        if (int.TryParse(d.PhysicalId, out var i)) indices.Add(i);
                    }
                }
                catch { }
            }

            if (indices.Count == 0)
            {
                for (var i = 0; i <= 8; i++) indices.Add(i);
            }
            return indices;
        }

        /// <summary>打开单个索引（DSHOW→MSMF），探测其真实支持的分辨率与帧率，写入并集集合。</summary>
        private void ProbeDeviceCapabilities(int index, HashSet<string> resSet, HashSet<int> fpsSet)
        {
            VideoCapture capture = null;
            try
            {
                capture = OpenWithBackend(index, VideoCaptureAPIs.DSHOW)
                       ?? OpenWithBackend(index, VideoCaptureAPIs.MSMF);
                if (capture == null) return;

                // 帧率：读取相机原生帧率（多数 UVC 设备会回报真实值），失败不影响分辨率探测
                try
                {
                    var fps = (int)Math.Round(capture.Get(VideoCaptureProperties.Fps));
                    if (fps > 0) fpsSet.Add(fps);
                }
                catch { }

                // 分辨率：逐候选设置并读回实际接受值（设备不支持时会吸附到原生分辨率，自然收敛到真实支持项）
                using var test = new Mat();
                foreach (var (w, h) in CandidateResolutions)
                {
                    try
                    {
                        capture.Set(VideoCaptureProperties.FrameWidth, w);
                        capture.Set(VideoCaptureProperties.FrameHeight, h);
                        capture.Read(test); // 强制提交分辨率设置
                        var aw = (int)Math.Round(capture.Get(VideoCaptureProperties.FrameWidth));
                        var ah = (int)Math.Round(capture.Get(VideoCaptureProperties.FrameHeight));
                        if (aw > 0 && ah > 0)
                        {
                            resSet.Add($"{aw}x{ah}");
                        }
                    }
                    catch { }
                }
            }
            catch
            {
                // 单设备探测失败不影响其它设备
            }
            finally
            {
                try { capture?.Release(); } catch { }
                try { capture?.Dispose(); } catch { }
            }
        }

        private static (int Width, int Height) ParseResolution(string resolution)
        {
            var parts = resolution.Split('x');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var w) &&
                int.TryParse(parts[1], out var h))
            {
                return (w, h);
            }
            return (0, 0);
        }

        public IReadOnlyList<CameraDeviceDescriptor> Enumerate()
        {
            // 优先用 DirectShow 枚举：返回的索引与 Open(index, DSHOW) 一致，避免索引错位
            var dshowDevices = DshowVideoInputEnumerator.Enumerate();
            if (dshowDevices.Count > 0)
            {
                var list = new List<CameraDeviceDescriptor>(dshowDevices.Count);
                foreach (var d in dshowDevices)
                {
                    list.Add(new CameraDeviceDescriptor
                    {
                        PhysicalId = d.Index.ToString(),
                        Name = string.IsNullOrWhiteSpace(d.Name) ? $"相机 {d.Index}" : d.Name,
                        HardwareId = d.PnpId,
                        ProviderId = ProviderId
                    });
                }
                return list;
            }

            // 回退：DSHOW 枚举不可用（COM 异常等）时退回 WMI 枚举
            return EnumerateViaWmi();
        }

        private static IReadOnlyList<CameraDeviceDescriptor> EnumerateViaWmi()
        {
            var list = new List<CameraDeviceDescriptor>();
            try
            {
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
                        ProviderId = "uvc.dshow"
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

                Diag($"Open 入参 physicalId={physicalId} -> 解析索引={index}。先尝试该索引（DSHOW→MSMF）。");

                // 先试 DirectShow，失败再试 Media Foundation（部分 IR/工业相机仅 MF 可用）
                var capture = OpenWithBackend(index, VideoCaptureAPIs.DSHOW)
                           ?? OpenWithBackend(index, VideoCaptureAPIs.MSMF);

                if (capture == null)
                {
                    // 关键诊断：请求的索引在两个后端都打不开（IsOpened=false 或抛异常）。
                    // 多相机机器上，本插件 DSHOW 枚举顺序与 OpenCV 内部 cap_dshow 索引可能错位，
                    // 因此自动探测 0..N 全部索引，找出真正能打开且出帧的设备，并优先选用疑似红外头。
                    Diag($"索引 {index} 在 DSHOW 与 MSMF 下均无法打开。启动全索引探测...");
                    var map = ProbeAllIndices(index);
                    foreach (var r in map)
                    {
                        Diag($"  探测 index={r.Index} api={r.Api} name=\"{r.Name}\" opened={r.Opened} frameOk={r.FrameOk}");
                    }

                    var pick = PickIrCamera(map);
                    if (pick.HasValue)
                    {
                        Diag($"自动选用疑似红外相机：index={pick.Value.Index} api={pick.Value.Api} name=\"{pick.Value.Name}\"（原请求索引 {index} 不可用）。");
                        index = pick.Value.Index;
                        capture = OpenWithBackend(pick.Value.Index, pick.Value.Api);
                    }
                    else
                    {
                        var working = map.Where(r => r.Opened && r.FrameOk).ToList();
                        var hint = working.Count == 0
                            ? "所有索引在 DSHOW 与 MSMF 下均无法打开——红外头很可能被 Windows Hello/生物识别服务锁定，OpenCvSharp 拿不到标准 UVC 视频 pin。"
                            : $"仅 {string.Join(", ", working.Select(w => $"index={w.Index}(\"{w.Name}\")"))} 可打开（通常为 RGB 相机），未发现可用的红外设备。" +
                              "若要取 IR，请先停用 Windows Hello 生物识别（或停止 WbioSrvc 服务）释放红外头，或改用 WinRT MediaCapture / 厂商 SDK 路径。";
                        Diag($"未找到可自动选用的红外相机。{hint} 返回失败。");
                        return false;
                    }
                }

                if (capture == null)
                {
                    return false;
                }

                // 采集参数尽力设置；不支持时静默忽略（相机回退默认），不致命
                TrySet(capture, VideoCaptureProperties.FrameWidth, options?.Width ?? DefaultWidth);
                TrySet(capture, VideoCaptureProperties.FrameHeight, options?.Height ?? DefaultHeight);
                TrySet(capture, VideoCaptureProperties.Fps, options?.Fps ?? DefaultFps);
                TrySet(capture, VideoCaptureProperties.BufferSize, 1);
                TrySet(capture, VideoCaptureProperties.AutoFocus, 1);
                TrySet(capture, VideoCaptureProperties.AutoExposure, 1);

                // 预热：必须真正读到一帧才算打开成功（避免“打开成功但黑屏/无数据”的假成功）
                using var warmup = new Mat();
                var gotFrame = false;
                for (var i = 0; i < 5; i++)
                {
                    capture.Read(warmup);
                    if (!warmup.Empty())
                    {
                        gotFrame = true;
                        break;
                    }
                    Thread.Sleep(50);
                }

                if (!gotFrame)
                {
                    Diag($"相机已打开（index={index}）但预热 5 次均读不到帧，视为不可用并关闭。");
                    capture.Release();
                    capture.Dispose();
                    return false;
                }

                _capture = capture;
                _openPhysicalId = physicalId;
                _opened = true;
                Diag($"Open 成功：physicalId={physicalId} 实际索引={index}。");
                return true;
            }
            catch (Exception ex)
            {
                Diag($"Open 抛异常：{ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private static VideoCapture OpenWithBackend(int index, VideoCaptureAPIs api)
        {
            try
            {
                var capture = new VideoCapture();
                capture.Set(VideoCaptureProperties.BufferSize, 1);
                capture.Open(index, api);
                if (!capture.IsOpened())
                {
                    capture.Dispose();
                    return null;
                }
                return capture;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 探测 0..maxIndex 全部索引，记录每个索引在 DSHOW / MSMF 下能否打开并出帧。
        /// 每个索引测试后立即关闭，避免占用多个设备句柄。返回结果用于诊断与自动优选。
        /// </summary>
        private static IReadOnlyList<ProbeEntry> ProbeAllIndices(int preferredIndex)
        {
            var maxIndex = Math.Max(preferredIndex + 2, 8);
            var friendly = new Dictionary<int, string>();
            try
            {
                foreach (var d in DshowVideoInputEnumerator.Enumerate())
                {
                    friendly[d.Index] = d.Name;
                }
            }
            catch { }

            // DSHOW moniker 枚举不可用时（例如被安全软件拦截 IEnumMoniker → E_NOINTERFACE）退回 WMI 取友好名。
            // 否则探测表全是 "(未知)"，日志里无法判断哪个索引才是红外头。
            if (friendly.Count == 0)
            {
                try
                {
                    foreach (var d in EnumerateViaWmi())
                    {
                        if (int.TryParse(d.PhysicalId, out var wmiIndex) && !string.IsNullOrWhiteSpace(d.Name))
                        {
                            friendly[wmiIndex] = d.Name;
                        }
                    }
                }
                catch { }
            }

            var results = new List<ProbeEntry>();
            for (var i = 0; i <= maxIndex; i++)
            {
                // 先 DSHOW
                var name = friendly.TryGetValue(i, out var n) ? n : "(未知)";
                var dshow = TryOpenAndProbeFrame(i, VideoCaptureAPIs.DSHOW, name);
                results.Add(dshow);
                if (dshow.Opened && dshow.FrameOk) continue; // 该索引 DSHOW 已可用，无需再试 MSMF

                var msmf = TryOpenAndProbeFrame(i, VideoCaptureAPIs.MSMF, name);
                results.Add(msmf);
            }
            return results;
        }

        private static ProbeEntry TryOpenAndProbeFrame(int index, VideoCaptureAPIs api, string name)
        {
            VideoCapture capture = null;
            try
            {
                capture = new VideoCapture();
                capture.Set(VideoCaptureProperties.BufferSize, 1);
                capture.Open(index, api);
                if (!capture.IsOpened())
                {
                    capture.Dispose();
                    return new ProbeEntry(index, api, name, false, false);
                }

                using var test = new Mat();
                var frameOk = false;
                for (var k = 0; k < 5; k++)
                {
                    capture.Read(test);
                    if (!test.Empty()) { frameOk = true; break; }
                    Thread.Sleep(50);
                }
                capture.Release();
                capture.Dispose();
                return new ProbeEntry(index, api, name, true, frameOk);
            }
            catch
            {
                try { capture?.Dispose(); } catch { }
                return new ProbeEntry(index, api, name, false, false);
            }
        }

        /// <summary>
        /// 在探测结果中优先选用“疑似红外/深度/热成像”设备：仅当存在恰好可用的、名称命中红外关键词的设备时返回。
        /// 命中多个或不明确时返回 null（不擅自抢占 RGB 相机），交由日志与人工确认。
        /// </summary>
        private static (int Index, VideoCaptureAPIs Api, string Name)? PickIrCamera(IReadOnlyList<ProbeEntry> map)
        {
            var candidates = map
                .Where(r => r.Opened && r.FrameOk && LooksLikeIr(r.Name))
                .ToList();
            if (candidates.Count == 1)
            {
                var c = candidates[0];
                return (c.Index, c.Api, c.Name);
            }
            // 多候选或不明：不自动选，避免抢错设备
            return null;
        }

        private static bool LooksLikeIr(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var n = name;
            return n.IndexOf("infrared", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("thermal", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("tof", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("depth", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("红外", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("热成像", StringComparison.OrdinalIgnoreCase) >= 0
                || Regex.IsMatch(n, @"\bir\b", RegexOptions.IgnoreCase); // 独立词 "IR"，避免匹配 Fire/Wire
        }

        private sealed class ProbeEntry
        {
            public int Index;
            public VideoCaptureAPIs Api;
            public string Name;
            public bool Opened;
            public bool FrameOk;

            public ProbeEntry(int index, VideoCaptureAPIs api, string name, bool opened, bool frameOk)
            {
                Index = index;
                Api = api;
                Name = name;
                Opened = opened;
                FrameOk = frameOk;
            }
        }

        private static void TrySet(VideoCapture capture, VideoCaptureProperties prop, double value)
        {
            try { capture.Set(prop, value); } catch { }
        }

        /// <summary>
        /// 自诊断日志：写入临时目录 uvc_dshow_diag.log 并输出到 Trace（调试器/控制台可见）。
        /// 不依赖主机 Logger，保持插件 ALC 隔离；用于定位“Failed to open camera”的真实原因。
        /// </summary>
        private static void Diag(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [uvc.dshow] {message}";
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "uvc_dshow_diag.log");
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { }
            Trace.WriteLine(line);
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
