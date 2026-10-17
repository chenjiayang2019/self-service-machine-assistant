using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using ThisDLL.Camera.Abstractions;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using Windows.System;

namespace ThisDLL.Camera.Plugins.WinRt
{
    /// <summary>
    /// 红外相机 WinRT 插件：用 Windows.Media.Capture.MediaCapture 直接打开 IR/Depth 设备的红外帧源，
    /// 经 MediaFrameReader 轮询取帧并转为 BGR24 Mat，对接现有 VideoFrame 契约（下游检测/编码/推流不变）。
    /// 适用场景：DirectShow/MediaFoundation 拿不到 IR（被 Windows Hello / 厂商驱动锁死）的内置红外头。
    /// 依赖 net6.0-windows 自带的 WinRT 投影（无需额外 NuGet 包，满足离线部署）。
    /// </summary>
    public sealed class WinRtIrProvider : ICameraProvider
    {
        public string ProviderId => "uvc.winrt";

        public string DisplayName => "Windows IR 摄像头 (WinRT MediaCapture)";

        public Version ContractVersion => new(1, 0);

        private MediaCapture _capture;
        private MediaFrameReader _reader;
        private DispatcherQueueController _dispatcherController;
        private TaskCompletionSource<bool> _initTcs;
        private readonly TaskCompletionSource<bool> _stopped = new();
        private CancellationTokenSource _cts;
        private string _deviceId;
        private Mat _latest;
        private readonly object _lock = new();
        private bool _opened;
        private CameraCapabilities _capabilities;
        private int _frameArrivedCount;
        private DateTime _lastFrameDiag = DateTime.MinValue;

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
                Resolutions = new[] { "640x480", "1280x720" },
                FpsOptions = new[] { 30, 15 },
                SupportsEnumeration = true
            };

        /// <summary>
        /// 真实采集 IR 设备支持的分辨率/帧率：临时初始化一个 SharedReadOnly 的 MediaCapture，
        /// 经 GetAvailableMediaStreamPropertiesAsync 枚举 VideoRecord 媒体属性，解析宽高与帧率。
        /// 结果与设备绑定并缓存到实例（AcquireProbe 复用同一实例）；任何失败（设备被占/无 IR 帧源/超时）
        /// 均回退默认值，绝不向主机抛出。
        /// </summary>
        private CameraCapabilities QueryRealCapabilities()
        {
            DispatcherQueueController dqc = null;
            try
            {
                var tcs = new TaskCompletionSource<CameraCapabilities>();
                dqc = DispatcherQueueController.CreateOnDedicatedThread();
                dqc.DispatcherQueue.TryEnqueue(async () =>
                {
                    MediaCapture capture = null;
                    try
                    {
                        var devices = DeviceInformation.FindAllAsync(SensorCameraAqs).AsTask().GetAwaiter().GetResult();
                        if (devices.Count == 0)
                        {
                            tcs.TrySetResult(FallbackCapabilities());
                            return;
                        }

                        capture = new MediaCapture();
                        var settings = new MediaCaptureInitializationSettings
                        {
                            VideoDeviceId = devices[0].Id,
                            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                            StreamingCaptureMode = StreamingCaptureMode.Video,
                            SharingMode = MediaCaptureSharingMode.SharedReadOnly
                        };
                        await capture.InitializeAsync(settings);

                        // 注意：本机 C#/WinRT 投影把 WinRT 的 GetAvailableMediaStreamPropertiesAsync
                        // 投影为同步方法 GetAvailableMediaStreamProperties（返回 IReadOnlyList，无需 await）。
                        var props = capture.VideoDeviceController.GetAvailableMediaStreamProperties(MediaStreamType.VideoRecord);
                        var resSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var fpsSet = new HashSet<int>();
                        foreach (var prop in props)
                        {
                            if (prop is VideoEncodingProperties vp)
                            {
                                if (vp.Width > 0 && vp.Height > 0)
                                {
                                    resSet.Add($"{(int)vp.Width}x{(int)vp.Height}");
                                }
                                if (vp.FrameRate != null && vp.FrameRate.Denominator > 0)
                                {
                                    var fps = (int)Math.Round((double)vp.FrameRate.Numerator / vp.FrameRate.Denominator);
                                    if (fps > 0) fpsSet.Add(fps);
                                }
                            }
                        }

                        if (resSet.Count == 0 && fpsSet.Count == 0)
                        {
                            tcs.TrySetResult(FallbackCapabilities());
                            return;
                        }

                        tcs.TrySetResult(new CameraCapabilities
                        {
                            Resolutions = resSet.OrderBy(ParseResolution).ToArray(),
                            FpsOptions = fpsSet.OrderBy(x => x).ToArray(),
                            SupportsEnumeration = true
                        });
                    }
                    catch (Exception ex)
                    {
                        Diag($"GetCapabilities 查询失败：{ex.GetType().Name}: {ex.Message}");
                        tcs.TrySetResult(FallbackCapabilities());
                    }
                    finally
                    {
                        try { capture?.Dispose(); } catch { }
                    }
                });

                if (tcs.Task.Wait(TimeSpan.FromSeconds(15)))
                {
                    return tcs.Task.Result ?? FallbackCapabilities();
                }
                Diag("GetCapabilities 查询超时");
                return FallbackCapabilities();
            }
            catch (Exception ex)
            {
                Diag($"GetCapabilities 调度失败：{ex.GetType().Name}: {ex.Message}");
                return FallbackCapabilities();
            }
            finally
            {
                try { dqc?.ShutdownQueueAsync().AsTask().GetAwaiter().GetResult(); } catch { }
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

        /// <summary>
        /// Windows Hello 红外头的设备接口注册在 KSCATEGORY_SENSOR_CAMERA 类别下
        /// （GUID 24E552D7-6523-47F7-A647-D3465BF1F5CA，取自 Windows SDK shared/ks.h）。
        /// 它**不在** DeviceClass.VideoCapture / KSCATEGORY_VIDEO_CAMERA 里，
        /// 所以 DirectShow、OpenCV 和 DeviceClass.VideoCapture 都看不到它——
        /// 必须以该类别做 AQS 枚举才能拿到可用的红外设备 Id。
        /// </summary>
        private const string SensorCameraAqs =
            "System.Devices.InterfaceClassGuid:=\"{24E552D7-6523-47F7-A647-D3465BF1F5CA}\"";

        public IReadOnlyList<CameraDeviceDescriptor> Enumerate()
        {
            var list = new List<CameraDeviceDescriptor>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // 主来源：传感器相机类别（Windows Hello 红外头就在这）
                foreach (var d in FindAll(SensorCameraAqs))
                {
                    if (AddOne(d, list, seen))
                    {
                        Diag($"  · 红外设备（SENSOR_CAMERA）: \"{d.Name}\"");
                    }
                }

                // 兜底：少数机型把红外直接暴露成普通视频设备，按名字筛出来
                foreach (var d in FindAll(null))
                {
                    if (LooksLikeIr(d.Name) && AddOne(d, list, seen))
                    {
                        Diag($"  · 红外设备（VideoCapture 兜底）: \"{d.Name}\"");
                    }
                }

                Diag($"WinRT 红外设备枚举完成：{list.Count} 台。");
            }
            catch (Exception ex)
            {
                Diag($"WinRT Enumerate 异常：{ex.GetType().Name}: {ex.Message}");
            }
            return list;
        }

        /// <summary>按 AQS 枚举设备；aqs 为 null 时退回普通视频摄像头类别。</summary>
        private static IReadOnlyList<DeviceInformation> FindAll(string aqs)
        {
            try
            {
                return aqs == null
                    ? DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask().GetAwaiter().GetResult()
                    : DeviceInformation.FindAllAsync(aqs).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Diag($"枚举失败（{aqs ?? "VideoCapture"}）：{ex.GetType().Name}: {ex.Message}");
                return Array.Empty<DeviceInformation>();
            }
        }

        private bool AddOne(DeviceInformation d, List<CameraDeviceDescriptor> list, HashSet<string> seen)
        {
            if (d == null || string.IsNullOrWhiteSpace(d.Id) || !seen.Add(d.Id)) return false;
            var name = d.Name ?? "";
            list.Add(new CameraDeviceDescriptor
            {
                PhysicalId = d.Id,
                Name = string.IsNullOrWhiteSpace(name) ? "红外相机" : name,
                HardwareId = d.Id,
                ProviderId = ProviderId
            });
            return true;
        }

        public bool Open(string physicalId, CameraOpenOptions options)
        {
            try
            {
                if (_opened) Close();
                if (string.IsNullOrWhiteSpace(physicalId)) return false;
                _deviceId = physicalId;
                _initTcs = new TaskCompletionSource<bool>();
                _cts = new CancellationTokenSource();

                _dispatcherController = DispatcherQueueController.CreateOnDedicatedThread();
                _dispatcherController.DispatcherQueue.TryEnqueue(async () => await InitAndRun());

                var ready = _initTcs.Task.Wait(TimeSpan.FromSeconds(12));
                if (!ready || !_initTcs.Task.Result)
                {
                    Diag($"WinRT IR 初始化超时或失败（ready={ready}）。");
                    return false;
                }
                _opened = true;
                Diag($"WinRT IR 打开成功：deviceId={_deviceId}");
                return true;
            }
            catch (Exception ex)
            {
                Diag($"Open 异常：{ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private async Task InitAndRun()
        {
            try
            {
                _capture = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = _deviceId,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu, // 强制 CPU 内存，便于取 SoftwareBitmap
                    StreamingCaptureMode = StreamingCaptureMode.Video
                };

                // 先尝试共享只读（与 Windows Hello 等占用方共存）；失败再试独占。
                // 注意：必须把 settings 传给 InitializeAsync —— 无参重载会忽略 VideoDeviceId，
                // 转而去开默认摄像头，表现为 UnauthorizedAccessException（拒绝访问）。
                settings.SharingMode = MediaCaptureSharingMode.SharedReadOnly;
                try
                {
                    await _capture.InitializeAsync(settings);
                }
                catch
                {
                    settings.SharingMode = MediaCaptureSharingMode.ExclusiveControl;
                    await _capture.InitializeAsync(settings);
                }

                // 找红外/深度帧源
                MediaFrameSource source = _capture.FrameSources.Values
                    .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Infrared)
                                  ?? _capture.FrameSources.Values
                    .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Depth);

                if (source == null)
                {
                    Diag("未找到 Infrared/Depth 帧源：该设备可能不是 IR 相机，或驱动未暴露 IR 帧源。");
                    _initTcs.TrySetResult(false);
                    return;
                }
                Diag($"找到 IR 帧源：SourceKind={source.Info.SourceKind}，启用并创建帧读取器。");

                _reader = await _capture.CreateFrameReaderAsync(source);
                // 用 FrameArrived 事件驱动取帧（WinRT 官方模式）。
                // 实测教训：轮询 TryAcquireLatestFrame() 在本机 IR 传感器上只出几秒新帧就静默停住，
                // 之后永远返回同一帧 —— 表现为宿主预览画面冻住、FPS 计数却照跑（抓流比对逐帧字节完全相同）。
                _reader.FrameArrived += OnFrameArrived;
                try
                {
                    await _reader.StartAsync();
                }
                catch (Exception ex)
                {
                    Diag($"MediaFrameReader 启动失败：{ex.GetType().Name}: {ex.Message}");
                    _initTcs.TrySetResult(false);
                    return;
                }

                _initTcs.TrySetResult(true);

                // 读取器由事件驱动；这里只需让会话存活到被取消
                try { await Task.Delay(Timeout.Infinite, _cts.Token); }
                catch (OperationCanceledException) { }

                try { _reader.FrameArrived -= OnFrameArrived; } catch { }
                try { await _reader.StopAsync(); } catch { }
                try { _reader.Dispose(); } catch { }
                try { _capture.Dispose(); } catch { }
                _reader = null;
                _capture = null;
            }
            catch (Exception ex)
            {
                Diag($"InitAndRun 异常：{ex.GetType().Name}: {ex.Message}");
                _initTcs.TrySetResult(false);
            }
            finally
            {
                try { _dispatcherController?.ShutdownQueueAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                _dispatcherController = null;
                try { _stopped.TrySetResult(true); } catch { }
            }
        }

        /// <summary>
        /// FrameArrived 回调（WinRT 在任意线程触发）：取帧 → 转 BGR24 Mat → 复用缓冲写入 _latest。
        /// 复用缓冲而非每帧新建：整帧 640x360x3 ≈ 690KB，30fps 下是 ~20MB/s 的无谓分配。
        /// </summary>
        private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
        {
            try
            {
                using var frameRef = sender.TryAcquireLatestFrame();
                var sb = frameRef?.VideoMediaFrame?.SoftwareBitmap;
                if (sb == null) return;

                var mat = ConvertToBgrMat(sb);
                if (mat == null) return;

                lock (_lock)
                {
                    if (_latest == null ||
                        _latest.Rows != mat.Rows ||
                        _latest.Cols != mat.Cols ||
                        _latest.Type() != mat.Type())
                    {
                        _latest = mat;          // 首帧或几何/格式变化：直接接管
                    }
                    else
                    {
                        mat.CopyTo(_latest);    // 同规格：复用已有缓冲
                        mat.Dispose();
                    }
                }

                var n = ++_frameArrivedCount;
                if ((DateTime.Now - _lastFrameDiag).TotalSeconds >= 5)
                {
                    _lastFrameDiag = DateTime.Now;
                    Diag($"FrameArrived 累计 {n} 帧");
                }
            }
            catch (Exception ex)
            {
                Diag($"OnFrameArrived 异常：{ex.GetType().Name}: {ex.Message}");
            }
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
                || System.Text.RegularExpressions.Regex.IsMatch(n, @"\bir\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static int BytesPerPixel(BitmapPixelFormat fmt)
        {
            switch (fmt)
            {
                case BitmapPixelFormat.Gray8: return 1;
                case BitmapPixelFormat.Gray16: return 2;
                case BitmapPixelFormat.Bgra8: return 4;
                case BitmapPixelFormat.Rgba8: return 4;
                default: return 0;
            }
        }

        private static Mat ConvertToBgrMat(SoftwareBitmap sb)
        {
            try
            {
                var w = (int)sb.PixelWidth;
                var h = (int)sb.PixelHeight;
                var fmt = sb.BitmapPixelFormat;
                var bpp = BytesPerPixel(fmt);
                if (bpp <= 0)
                {
                    Diag($"WinRT IR 帧格式暂不支持：{fmt}。");
                    return null;
                }

                var bytes = GetPixels(sb, w, h, bpp);
                if (bytes == null || bytes.Length < w * h * bpp) return null;

                switch (fmt)
                {
                    case BitmapPixelFormat.Gray16:
                    {
                        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                        try
                        {
                            using var gray16 = new Mat(h, w, MatType.CV_16UC1, handle.AddrOfPinnedObject());
                            using var gray8 = new Mat();
                            Cv2.ConvertScaleAbs(gray16, gray8, 1.0 / 256.0);
                            using var bgr = new Mat();
                            Cv2.CvtColor(gray8, bgr, ColorConversionCodes.GRAY2BGR);
                            return bgr.Clone();
                        }
                        finally { handle.Free(); }
                    }
                    case BitmapPixelFormat.Gray8:
                    {
                        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                        try
                        {
                            using var gray = new Mat(h, w, MatType.CV_8UC1, handle.AddrOfPinnedObject());
                            using var bgr = new Mat();
                            Cv2.CvtColor(gray, bgr, ColorConversionCodes.GRAY2BGR);
                            return bgr.Clone();
                        }
                        finally { handle.Free(); }
                    }
                    case BitmapPixelFormat.Bgra8:
                    {
                        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                        try
                        {
                            using var bgra = new Mat(h, w, MatType.CV_8UC4, handle.AddrOfPinnedObject());
                            using var bgr = new Mat();
                            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
                            return bgr.Clone();
                        }
                        finally { handle.Free(); }
                    }
                    case BitmapPixelFormat.Rgba8:
                    {
                        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                        try
                        {
                            using var rgba = new Mat(h, w, MatType.CV_8UC4, handle.AddrOfPinnedObject());
                            using var bgr = new Mat();
                            Cv2.CvtColor(rgba, bgr, ColorConversionCodes.RGBA2BGR);
                            return bgr.Clone();
                        }
                        finally { handle.Free(); }
                    }
                    default:
                        Diag($"WinRT IR 帧格式 {fmt} 未实现转换。");
                        return null;
                }
            }
            catch (Exception ex)
            {
                Diag($"ConvertToBgrMat 异常：{ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        /// <summary>IMemoryBufferByteAccess::GetBuffer 的 ABI 签名（vtable 第 3 槽，前 3 槽为 IUnknown）。</summary>
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetBufferDelegate(IntPtr thisPtr, out IntPtr buffer, out uint capacity);

        // IID 取自本机 Windows SDK：winrt/MemoryBuffer.h 与 cppwinrt/winrt/base.h
        // {5b0d3235-4dba-4d44-865e-8f1d0e4fd04d} —— 不要凭记忆改写，写错就是 E_NOINTERFACE。
        private static readonly Guid IidMemoryBufferByteAccess = new("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D");

        /// <summary>
        /// 取 SoftwareBitmap 原始像素。
        /// CsWinRT 投影对象不能用 [ComImport] 强转拿非投影接口，必须经 IWinRTObject.NativeObject.ThisPtr
        /// 取到底层 ABI IInspectable，再 QueryInterface(IMemoryBufferByteAccess) 手动走 vtable。
        /// </summary>
        private static byte[] GetPixels(SoftwareBitmap sb, int w, int h, int bpp)
        {
            IntPtr pByteAccess = IntPtr.Zero;
            try
            {
                using var bitmapBuffer = sb.LockBuffer(BitmapBufferAccessMode.Read);
                using var reference = bitmapBuffer.CreateReference();
                var plane = bitmapBuffer.GetPlaneDescription(0);

                var inspectable = ((WinRT.IWinRTObject)reference).NativeObject.ThisPtr;
                var iid = IidMemoryBufferByteAccess;
                var hr = Marshal.QueryInterface(inspectable, ref iid, out pByteAccess);
                if (hr != 0)
                {
                    Diag($"QI IMemoryBufferByteAccess 失败 hr=0x{hr:X8}");
                    return null;
                }

                var vtable = Marshal.ReadIntPtr(pByteAccess);
                var fn = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
                var getBuffer = Marshal.GetDelegateForFunctionPointer<GetBufferDelegate>(fn);
                var hr2 = getBuffer(pByteAccess, out var pData, out var capacity);
                if (hr2 != 0 || pData == IntPtr.Zero)
                {
                    Diag($"IMemoryBufferByteAccess.GetBuffer 失败 hr=0x{hr2:X8}");
                    return null;
                }

                int rowStride = plane.Stride > 0 ? plane.Stride : w * bpp;
                int baseOffset = (int)plane.StartIndex;
                var managed = new byte[w * h * bpp];
                if (rowStride == w * bpp)
                {
                    var need = managed.Length;
                    if (need > capacity) need = (int)capacity;
                    Marshal.Copy(IntPtr.Add(pData, baseOffset), managed, 0, need);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(pData, baseOffset + y * rowStride), managed, y * w * bpp, w * bpp);
                    }
                }
                return managed;
            }
            catch (Exception ex)
            {
                Diag($"GetPixels 异常：{ex.GetType().Name}: {ex.Message}");
                return null;
            }
            finally
            {
                if (pByteAccess != IntPtr.Zero) Marshal.Release(pByteAccess);
            }
        }

        public bool ReadFrame(out VideoFrame frame, int timeoutMs)
        {
            frame = null;
            if (!_opened) return false;
            lock (_lock)
            {
                if (_latest == null || _latest.Empty()) return false;
                frame = new VideoFrame(_latest.Clone()); // 返回副本，避免与轮询线程共享 Mat 竞态
            }
            return true;
        }

        public void Close()
        {
            try { _cts?.Cancel(); } catch { }
            try { _stopped.Task.Wait(TimeSpan.FromSeconds(3)); } catch { }
            lock (_lock)
            {
                _latest?.Dispose();
                _latest = null;
            }
            _capture = null;
            _reader = null;
            _dispatcherController = null;
            _opened = false;
        }

        public void Dispose()
        {
            Close();
        }

        private static void Diag(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [uvc.winrt] {message}";
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "uvc_winrt_diag.log");
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { }
            Trace.WriteLine(line);
        }
    }
}
