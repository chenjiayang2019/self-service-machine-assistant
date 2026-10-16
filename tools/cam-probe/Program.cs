using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThisDLL.Camera.Abstractions;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace CamProbe
{
    /// <summary>
    /// uvc.winrt 红外链路诊断探针。
    /// 用与 CameraPluginLoadContext 完全一致的共享程序集规则加载插件，
    /// 依次执行 Enumerate → Open → ReadFrame，并回显插件自诊断日志。
    /// 报告同时写 %TEMP%\cam_probe_report.txt（UTF-8），避免控制台编码问题。
    /// </summary>
    internal static class Program
    {
        private static StreamWriter _report;
        private static readonly StringBuilder _buffer = new();

        /// <summary>复刻 CameraPluginLoadContext 的共享程序集规则，保证诊断结论与主程序一致。</summary>
        private sealed class ProbeLoadContext : AssemblyLoadContext
        {
            private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
            {
                "thisdll.camera.abstractions",
                "opencvsharp",
                "winrt.runtime",
                "microsoft.windows.sdk.net"
            };

            private readonly string _dir;

            public ProbeLoadContext(string dir) : base("cam-probe", isCollectible: false)
            {
                _dir = dir;
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                var simple = assemblyName.Name ?? "";

                foreach (var s in Shared)
                {
                    if (simple.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                        simple.StartsWith(s + ".", StringComparison.OrdinalIgnoreCase))
                    {
                        Log($"  [ALC] {simple} -> 委托默认上下文");
                        return null;
                    }
                }

                var candidate = Path.Combine(_dir, simple + ".dll");
                if (File.Exists(candidate))
                {
                    Log($"  [ALC] {simple} -> 载入插件上下文（{candidate}）");
                    return LoadFromAssemblyPath(candidate);
                }

                Log($"  [ALC] {simple} -> 未命中，回退默认上下文");
                return null;
            }
        }

        private static void Log(string line)
        {
            Console.WriteLine(line);
            _buffer.AppendLine(line);
        }

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            // 第一个参数若是模式关键字，则不当作插件目录
            var first = args.Length > 0 ? args[0] : "";
            var isMode = first.Equals("sensor", StringComparison.OrdinalIgnoreCase) ||
                         first.Equals("comenum", StringComparison.OrdinalIgnoreCase) ||
                         first.Equals("soak", StringComparison.OrdinalIgnoreCase) ||
                         first.Equals("enum-all", StringComparison.OrdinalIgnoreCase);
            var pluginDir = (args.Length > 0 && !isMode)
                ? Path.GetFullPath(args[0])
                : Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "plugins", "cameras", "uvc.winrt"));

            // soak：连续取流 N 秒（默认 20），每秒打印 fps / 工作集 / 线程数，用于定位“几秒后卡住”
            if (isMode && first.Equals("soak", StringComparison.OrdinalIgnoreCase))
            {
                var secs = 20;
                var si = Array.FindIndex(args, a => a.Equals("soak", StringComparison.OrdinalIgnoreCase));
                if (si >= 0 && si + 1 < args.Length) int.TryParse(args[si + 1], out secs);
                if (secs <= 0) secs = 20;
                var rc = Soak(pluginDir, secs);
                try
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "cam_probe_report.txt"),
                        _buffer.ToString(), new UTF8Encoding(false));
                }
                catch { }
                return rc;
            }

            Log("=== CamProbe · uvc.winrt 红外链路诊断 ===");
            Log($"时间      : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Log($"插件目录  : {pluginDir}");
            Log($"进程      : {(Environment.Is64BitProcess ? "x64" : "x86")} / .NET {Environment.Version} / 用户 {Environment.UserName}");
            Log($"当前线程  : MTA={Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA}");
            Log("");

            // 第二个参数为 enum-only 时只做枚举，不 Open 相机（避免与正在运行的主程序抢设备）
            var enumOnly = args.Any(a => a.Equals("enum-only", StringComparison.OrdinalIgnoreCase));

            // sensor：按 KSCATEGORY_SENSOR_CAMERA 枚举手势红外头（Windows Hello IR 所在类别）
            if (args.Any(a => a.Equals("sensor", StringComparison.OrdinalIgnoreCase)))
            {
                SensorProbe();
                var sp = Path.Combine(Path.GetTempPath(), "cam_probe_report.txt");
                try
                {
                    File.WriteAllText(sp, _buffer.ToString(), new UTF8Encoding(false));
                    Console.WriteLine($"\n报告已写入: {sp}");
                }
                catch { }
                return 0;
            }

            // comenum：单独跑 DirectShow COM moniker 枚举实验（定位 E_NOINTERFACE 根因）
            if (args.Any(a => a.Equals("comenum", StringComparison.OrdinalIgnoreCase)))
            {
                var t = new Thread(ComEnumExperiment);
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                t.Join();
                var p = Path.Combine(Path.GetTempPath(), "cam_probe_report.txt");
                try
                {
                    File.WriteAllText(p, _buffer.ToString(), new UTF8Encoding(false));
                    Console.WriteLine($"\n报告已写入: {p}");
                }
                catch { }
                return 0;
            }

            // enum-all：复刻 CameraPluginHost.EnumerateDevices 的跨插件 PnP 去重，
            // 验证方案 A（winrt 优先级高于 dshow，IR 死记录被丢弃）是否真实生效。
            if (args.Any(a => a.Equals("enum-all", StringComparison.OrdinalIgnoreCase)))
            {
                var rootIdx = Array.FindIndex(args, a => a.Equals("enum-all", StringComparison.OrdinalIgnoreCase));
                var root = (rootIdx >= 0 && rootIdx + 1 < args.Length)
                    ? Path.GetFullPath(args[rootIdx + 1])
                    : Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "publish", "plugins", "cameras"));
                var rc = EnumAll(root);
                try
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "cam_probe_report.txt"),
                        _buffer.ToString(), new UTF8Encoding(false));
                    Console.WriteLine($"\n报告已写入: {Path.Combine(Path.GetTempPath(), "cam_probe_report.txt")}");
                }
                catch { }
                return rc;
            }

            var exit = 0;
            try
            {
                exit = Run(pluginDir, enumOnly);
            }
            catch (Exception ex)
            {
                Log($"!! 探针未捕获异常: {ex.GetType().Name}: {ex.Message}");
                Log(ex.ToString());
                exit = 1;
            }
            finally
            {
                DumpDiag();
                var reportPath = Path.Combine(Path.GetTempPath(), "cam_probe_report.txt");
                try
                {
                    File.WriteAllText(reportPath, _buffer.ToString(), new UTF8Encoding(false));
                    Console.WriteLine($"\n报告已写入: {reportPath}");
                }
                catch { }
            }

            return exit;
        }

        private static int Run(string pluginDir, bool enumOnly)
        {
            if (!Directory.Exists(pluginDir))
            {
                Log($"!! 插件目录不存在: {pluginDir}");
                return 2;
            }

            var manifestPath = Path.Combine(pluginDir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                Log($"!! 缺少 manifest.json: {manifestPath}");
                return 2;
            }

            var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)).RootElement;
            var assemblyFile = manifest.GetProperty("assembly").GetString();
            var typeName = manifest.GetProperty("type").GetString();
            Log($"manifest  : id={manifest.GetProperty("id").GetString()} assembly={assemblyFile}");
            Log($"            type={typeName}");
            Log("");

            Log("--- 1. 加载插件（ALC 隔离规则与主程序一致）---");
            ICameraProvider provider;
            try
            {
                var ctx = new ProbeLoadContext(pluginDir);
                var assembly = ctx.LoadFromAssemblyPath(Path.Combine(pluginDir, assemblyFile));
                var type = assembly.GetType(typeName) ?? throw new InvalidOperationException($"未找到类型 {typeName}");
                provider = (ICameraProvider)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                Log($"!! 插件加载失败: {ex.GetType().Name}: {ex.Message}");
                Log(ex.ToString());
                return 3;
            }
            Log($"OK        : ProviderId={provider.ProviderId} / {provider.DisplayName} / 契约 v{provider.ContractVersion}");
            Log("");

            Log("--- 2. Enumerate（WinRT DeviceInformation）---");
            IReadOnlyList<CameraDeviceDescriptor> devices;
            try
            {
                devices = provider.Enumerate();
            }
            catch (Exception ex)
            {
                Log($"!! Enumerate 抛出异常: {ex.GetType().Name}: {ex.Message}");
                devices = Array.Empty<CameraDeviceDescriptor>();
            }
            Log($"设备数    : {devices.Count}");
            foreach (var d in devices)
            {
                Log($"  · PhysicalId = {d.PhysicalId}");
                Log($"    Name       = {d.Name}");
                Log($"    HardwareId = {d.HardwareId}");
            }
            Log("");

            if (devices.Count == 0)
            {
                Log("!! 未枚举到任何 IR 设备：后端看不到红外头，或插件 Enumerate 内部失败（见下方诊断日志）。");
                return 4;
            }

            if (enumOnly)
            {
                Log("(enum-only 模式：跳过 Open/ReadFrame，避免与运行中的主程序抢设备)");
                return 0;
            }

            var exit = 0;
            foreach (var d in devices)
            {
                Log($"--- 3. Open(\"{d.PhysicalId}\") ---");
                var sw = Stopwatch.StartNew();
                bool opened;
                try
                {
                    opened = provider.Open(d.PhysicalId, new CameraOpenOptions());
                }
                catch (Exception ex)
                {
                    Log($"!! Open 抛出异常: {ex.GetType().Name}: {ex.Message}");
                    opened = false;
                }
                sw.Stop();
                Log($"Open      : {opened}（{sw.ElapsedMilliseconds}ms）");

                if (!opened)
                {
                    Log("  -> 打开失败。若诊断日志显示 IR 被 Hello 独占，则 SharedReadOnly/ExclusiveControl 都拿不到。");
                    exit = 5;
                    Log("");
                    continue;
                }

                Log("--- 4. ReadFrame（轮询取帧）---");
                var got = 0;
                var t0 = Stopwatch.StartNew();
                while (got < 3 && t0.ElapsedMilliseconds < 8000)
                {
                    try
                    {
                        if (provider.ReadFrame(out var frame, 500) && frame?.Mat != null && !frame.Mat.Empty())
                        {
                            got++;
                            var mean = frame.Mat.Mean();
                            Log($"  Frame#{got}: {frame.Width}x{frame.Height} ch={frame.Mat.Channels()} type={frame.Mat.Type()}" +
                                $" mean(B,G,R)=({mean.Val0:F1},{mean.Val1:F1},{mean.Val2:F1})");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"  ReadFrame 异常: {ex.GetType().Name}: {ex.Message}");
                        break;
                    }
                    Thread.Sleep(30);
                }
                Log($"取到帧数  : {got}");

                if (got == 0)
                {
                    Log("  -> 打开成功但取不到帧：帧源未出流（可能被占用或格式不支持），见诊断日志。");
                    exit = 5;
                }

                try { provider.Close(); } catch { }
                Log("");
            }

            try { provider.Dispose(); } catch { }
            return exit;
        }

        // ==================== DirectShow COM moniker 枚举实验 ====================
        // 目的：定位 EnumerateCore 的 InvalidCastException（QI IEnumMoniker 报 E_NOINTERFACE）根因，
        //       区分「CLR out-interface 自动转换问题」与「COM 对象本身不支持该接口」。

        /// <summary>变体 A：与 DshowVideoInputEnumerator 完全相同的写法（CLR 自动转换 out 接口）。</summary>
        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnumAuto
        {
            void CreateClassEnumerator([In] ref Guid pType, [Out] out IEnumMonikerMarker ppEnum, [In] int dwFlags);
        }

        /// <summary>仅作为 out 目标类型使用（本实验不调用其方法，只验证能否完成 QI）。</summary>
        [ComImport, Guid("0000010E-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumMonikerMarker
        {
            void Next([In] int celt, [Out] out IntPtr rgelt, [Out] out int pceltFetched);
            void Skip([In] int celt);
            void Reset();
        }

        /// <summary>变体 B：PreserveSig + out IntPtr，绕过 CLR 的接口自动转换。</summary>
        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnumRaw
        {
            [PreserveSig] int CreateClassEnumerator([In] ref Guid pType, out IntPtr ppEnum, [In] int dwFlags);
        }

        private static void ComEnumExperiment()
        {
            Log("=== DirectShow COM moniker 枚举实验 ===");
            Log($"线程公寓: {Thread.CurrentThread.GetApartmentState()}");

            var clsidSde = new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
            var iidCreateDevEnum = new Guid("29840822-5B84-11D0-BD3B-00A0C911CE86");
            var iidEnumMoniker = new Guid("0000010E-0000-0000-C000-000000000046");
            var catVideoInput = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");

            object sde;
            try
            {
                sde = Activator.CreateInstance(Type.GetTypeFromCLSID(clsidSde, true));
                Log("CoCreateInstance(CLSID_SystemDeviceEnum) OK");
            }
            catch (Exception ex)
            {
                Log($"!! CoCreateInstance 失败: {ex.GetType().Name}: {ex.Message}");
                return;
            }

            // 变体 A：与插件相同的声明方式
            try
            {
                var auto = (ICreateDevEnumAuto)sde;
                var cat = catVideoInput;
                auto.CreateClassEnumerator(ref cat, out var enumMoniker, 0);
                Log($"变体 A：[Out] out IEnumMoniker -> {(enumMoniker == null ? "null" : "非空")}（未抛异常）");
            }
            catch (Exception ex)
            {
                Log($"变体 A：[Out] out IEnumMoniker -> {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
            }

            // 变体 B：PreserveSig + 手动 QI
            IntPtr ptrSde = IntPtr.Zero, ptrCde = IntPtr.Zero;
            try
            {
                ptrSde = Marshal.GetIUnknownForObject(sde);
                var hrQi = Marshal.QueryInterface(ptrSde, ref iidCreateDevEnum, out ptrCde);
                Log($"变体 B：QI(ICreateDevEnum) hr=0x{hrQi:X8}");

                var raw = (ICreateDevEnumRaw)Marshal.GetObjectForIUnknown(ptrCde);
                var cat = catVideoInput;
                var hr = raw.CreateClassEnumerator(ref cat, out var pEnum, 0);
                Log($"变体 B：CreateClassEnumerator hr=0x{hr:X8}（{(hr == 0 ? "S_OK" : hr == 1 ? "S_FALSE" : "FAILED")}），pEnum=0x{pEnum.ToInt64():X}");

                if (hr == 0 && pEnum != IntPtr.Zero)
                {
                    var hrQi2 = Marshal.QueryInterface(pEnum, ref iidEnumMoniker, out var pEnum2);
                    Log($"变体 B：QI(IEnumMoniker) hr=0x{hrQi2:X8}");
                    Log(hrQi2 == 0
                        ? "=> 结论：COM 正常，E_NOINTERFACE 来自 CLR 的 out 接口自动转换（可用 PreserveSig+IntPtr 修）"
                        : "=> 结论：COM 返回的对象确实不支持 IEnumMoniker（环境层拦截，非 C# 写法问题）");
                    if (pEnum2 != IntPtr.Zero) Marshal.Release(pEnum2);
                    Marshal.Release(pEnum);
                }
            }
            catch (Exception ex)
            {
                Log($"变体 B 异常: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                if (ptrCde != IntPtr.Zero) Marshal.Release(ptrCde);
                if (ptrSde != IntPtr.Zero) Marshal.Release(ptrSde);
            }
        }

        // ==================== KSCATEGORY_SENSOR_CAMERA 红外枚举 ====================
        // 参考开源实现（Cyclops / windows-ir-camera-viewer）：
        // Windows Hello 红外头注册在 KSCATEGORY_SENSOR_CAMERA 类别下，而非 KSCATEGORY_VIDEO_CAMERA，
        // 所以 DirectShow 与 DeviceClass.VideoCapture 都看不到它。GUID 取自本机 SDK 的 shared/ks.h。
        private static void SensorProbe()
        {
            var categories = new[]
            {
                ("KSCATEGORY_VIDEO_CAMERA (普通摄像头)", new Guid("E5323777-F976-4F5B-9B55-B94699C46E44")),
                ("KSCATEGORY_SENSOR_CAMERA (红外/Hello 传感器)", new Guid("24E552D7-6523-47F7-A647-D3465BF1F5CA"))
            };

            foreach (var entry in categories)
            {
                var guid = entry.Item2;
                Log($"=== {entry.Item1}  {guid} ===");
                var aqs = "System.Devices.InterfaceClassGuid:=\"{" + guid.ToString("D") + "}\"";
                Log($"AQS: {aqs}");

                IReadOnlyList<DeviceInformation> devices;
                try
                {
                    devices = DeviceInformation.FindAllAsync(aqs).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log($"!! 枚举异常: {ex.GetType().Name}: {ex.Message}");
                    Log("");
                    continue;
                }

                Log($"设备数: {devices.Count}");
                foreach (var d in devices)
                {
                    Log($"  · Name      = {d.Name}");
                    Log($"    Id        = {d.Id}");
                    Log($"    IsEnabled = {d.IsEnabled}");
                }
                Log("");

                foreach (var d in devices)
                {
                    TryMediaCapture(d);
                }
            }
        }

        private static void TryMediaCapture(DeviceInformation d)
        {
            Log($"  --- 尝试 MediaCapture 打开: {d.Name} ---");
            var modes = new[] { MediaCaptureSharingMode.SharedReadOnly, MediaCaptureSharingMode.ExclusiveControl };
            foreach (var mode in modes)
            {
                MediaCapture capture = null;
                try
                {
                    capture = new MediaCapture();
                    var settings = new MediaCaptureInitializationSettings
                    {
                        VideoDeviceId = d.Id,
                        MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                        StreamingCaptureMode = StreamingCaptureMode.Video,
                        SharingMode = mode
                    };
                    capture.InitializeAsync(settings).AsTask().GetAwaiter().GetResult();
                    Log($"    InitializeAsync({mode}) OK");

                    foreach (var src in capture.FrameSources.Values)
                    {
                        Log($"      帧源 Kind={src.Info.SourceKind}  StreamType={src.Info.MediaStreamType}  Id={src.Info.Id}");
                    }

                    MediaFrameSource ir = null;
                    foreach (var src in capture.FrameSources.Values)
                    {
                        if (src.Info.SourceKind == MediaFrameSourceKind.Infrared) { ir = src; break; }
                    }
                    if (ir == null)
                    {
                        Log("      !! 未发现 Infrared 帧源");
                        continue;
                    }

                    var reader = capture.CreateFrameReaderAsync(ir).AsTask().GetAwaiter().GetResult();
                    reader.StartAsync().AsTask().GetAwaiter().GetResult();
                    Log("      MediaFrameReader 已启动，尝试取帧...");
                    var got = 0;
                    var t0 = Stopwatch.StartNew();
                    while (got < 3 && t0.ElapsedMilliseconds < 6000)
                    {
                        var fr = reader.TryAcquireLatestFrame();
                        if (fr != null)
                        {
                            using (fr)
                            {
                                var sb = fr.VideoMediaFrame?.SoftwareBitmap;
                                if (sb != null)
                                {
                                    got++;
                                    Log($"      Frame#{got}: {sb.PixelWidth}x{sb.PixelHeight} fmt={sb.BitmapPixelFormat}");
                                }
                            }
                        }
                        Thread.Sleep(30);
                    }
                    Log($"      >>> 取到 IR 帧数: {got}");
                    try { reader.StopAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                    try { reader.Dispose(); } catch { }
                }
                catch (Exception ex)
                {
                    Log($"    InitializeAsync({mode}) 失败: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    try { capture?.Dispose(); } catch { }
                }
            }
            Log("");
        }

        // ==================== 长跑观测：定位“几秒后卡住” ====================
        // 每秒打印 fps / 工作集内存 / 线程数，用于区分「帧停了」「内存爆了」「线程泄漏了」。
        private static int Soak(string pluginDir, int seconds)
        {
            Log("=== CamProbe soak：连续取流观测 ===");
            Log($"插件目录: {pluginDir}");
            Log($"时长    : {seconds}s");

            if (!Directory.Exists(pluginDir))
            {
                Log("!! 插件目录不存在");
                return 2;
            }

            ICameraProvider provider;
            try
            {
                var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(pluginDir, "manifest.json"))).RootElement;
                var ctx = new ProbeLoadContext(pluginDir);
                var asm = ctx.LoadFromAssemblyPath(Path.Combine(pluginDir, manifest.GetProperty("assembly").GetString()));
                provider = (ICameraProvider)Activator.CreateInstance(asm.GetType(manifest.GetProperty("type").GetString()));
            }
            catch (Exception ex)
            {
                Log($"!! 加载失败: {ex.GetType().Name}: {ex.Message}");
                return 3;
            }

            var devices = provider.Enumerate();
            if (devices.Count == 0)
            {
                Log("!! 未枚举到设备");
                return 4;
            }
            Log($"设备    : {devices[0].Name}");

            var swOpen = Stopwatch.StartNew();
            var opened = provider.Open(devices[0].PhysicalId, new CameraOpenOptions());
            swOpen.Stop();
            Log($"Open    : {opened}（{swOpen.ElapsedMilliseconds}ms）");
            if (!opened) return 5;

            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            Log($"起始    : WS={proc.WorkingSet64 / 1048576}MB  threads={proc.Threads.Count}");
            Log("");
            Log("    t    fps  distinct   total    WS(MB)   GC(MB)  threads   noFrame");
            Log("  -----  ----  --------  ------  --------  -------  -------  --------");

            var total = 0;
            var tick = 0;
            var noFrame = 0;
            var distinct = 0;          // 内容发生变化的帧数（关键指标）
            var distinctInTick = 0;
            var lastSig = double.NaN;
            var sw = Stopwatch.StartNew();
            var lastMs = 0L;
            while (sw.ElapsedMilliseconds < seconds * 1000L)
            {
                var got = false;
                try
                {
                    if (provider.ReadFrame(out var f, 500) && f != null && f.Mat != null && !f.Mat.Empty())
                    {
                        got = true;
                        total++;
                        tick++;

                        // 用亮度均值当廉价签名：画面若冻住，签名会一直不变
                        var sig = f.Mat.Mean().Val0;
                        if (double.IsNaN(lastSig) || Math.Abs(sig - lastSig) > 1e-9)
                        {
                            distinct++;
                            distinctInTick++;
                            lastSig = sig;

                            // 打印前若干「内容变化帧」的亮度：用于判断红外补光灯是否隔帧点亮（亮/暗交替）
                            if (distinct <= 24)
                            {
                                Log($"     新帧#{distinct,2} brightness={sig,7:F2}  t={sw.ElapsedMilliseconds,6}ms");
                            }
                        }
                    }
                    try { f?.Dispose(); } catch { }
                }
                catch (Exception ex)
                {
                    Log($"  ReadFrame 异常: {ex.GetType().Name}: {ex.Message}");
                }

                if (!got) noFrame++;
                Thread.Sleep(got ? 2 : 5);

                if (sw.ElapsedMilliseconds - lastMs >= 1000)
                {
                    proc.Refresh();
                    Log($"  {sw.ElapsedMilliseconds / 1000,4}s  {tick,4}  {distinctInTick,8}  {total,6}  {proc.WorkingSet64 / 1048576,8}  {GC.GetTotalMemory(false) / 1048576,7}  {proc.Threads.Count,7}  {noFrame,8}");
                    tick = 0;
                    distinctInTick = 0;
                    lastMs = sw.ElapsedMilliseconds;
                }
            }

            Log("");
            var swc = Stopwatch.StartNew();
            provider.Close();
            swc.Stop();
            Log($"Close() 耗时 {swc.ElapsedMilliseconds}ms");
            proc.Refresh();
            Log($"结束    : WS={proc.WorkingSet64 / 1048576}MB  threads={proc.Threads.Count}  总读取={total}  内容变化帧={distinct}");

            try { provider.Dispose(); } catch { }
            DumpDiag();
            return 0;
        }

        // ==================== 跨插件 PnP 去重验证（复刻主机 EnumerateDevices） ====================
        // 目的：验证方案 A 真实生效 —— 同一物理 IR 头在 dshow(WMI 回退) 与 winrt 两侧都枚举到，
        //       归一化 PnP 键碰撞后由优先级裁决，winrt(110) 胜出、dshow(100) 的 IR 死记录被丢弃。
        private static int EnumAll(string pluginsRoot)
        {
            Log("=== CamProbe enum-all：跨插件 PnP 去重（复刻 CameraPluginHost.EnumerateDevices）===");
            Log($"插件根目录: {pluginsRoot}");
            Log("");

            if (!Directory.Exists(pluginsRoot))
            {
                Log($"!! 插件根目录不存在: {pluginsRoot}");
                return 2;
            }

            var raw = new List<(string ProviderId, string PhysicalId, string Name, string HardwareId)>();
            var prioById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in Directory.GetDirectories(pluginsRoot))
            {
                var manifestPath = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifestPath)) continue;

                JsonElement m;
                try { m = JsonDocument.Parse(File.ReadAllText(manifestPath)).RootElement; }
                catch (Exception ex) { Log($"!! 解析 manifest 失败 {manifestPath}: {ex.Message}"); continue; }

                var id = m.GetProperty("id").GetString();
                var priority = m.TryGetProperty("priority", out var p) ? p.GetInt32() : 100;
                prioById[id] = priority;
                var assemblyFile = m.GetProperty("assembly").GetString();
                var typeName = m.GetProperty("type").GetString();

                Log($"--- 插件 {id} (priority={priority}) ---");
                ICameraProvider provider;
                try
                {
                    var ctx = new ProbeLoadContext(dir);
                    var asm = ctx.LoadFromAssemblyPath(Path.Combine(dir, assemblyFile));
                    var t = asm.GetType(typeName) ?? throw new InvalidOperationException($"未找到类型 {typeName}");
                    provider = (ICameraProvider)Activator.CreateInstance(t);
                }
                catch (Exception ex)
                {
                    Log($"!! 加载失败: {ex.GetType().Name}: {ex.Message}");
                    continue;
                }

                IReadOnlyList<CameraDeviceDescriptor> devices;
                try { devices = provider.Enumerate(); }
                catch (Exception ex)
                {
                    Log($"!! 枚举异常: {ex.GetType().Name}: {ex.Message}");
                    devices = Array.Empty<CameraDeviceDescriptor>();
                }
                Log($"   枚举到 {devices.Count} 台");
                foreach (var d in devices)
                {
                    raw.Add((id, d.PhysicalId, d.Name, d.HardwareId));
                    Log($"   · [{id}] phys={d.PhysicalId} name=\"{d.Name}\" hw=\"{d.HardwareId}\"");
                }
                try { provider.Dispose(); } catch { }
                Log("");
            }

            Log("--- 去重后（host NormalizePnpInstance + 优先级裁决）---");
            var deduped = new List<(string ProviderId, string PhysicalId, string Name, string HardwareId)>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in raw)
            {
                var key = NormalizePnpInstance(d.HardwareId ?? d.PhysicalId ?? "");
                if (!string.IsNullOrEmpty(key))
                {
                    if (seen.TryGetValue(key, out var idx))
                    {
                        var existing = deduped[idx];
                        var curPrio = prioById.TryGetValue(d.ProviderId, out var cp) ? cp : 0;
                        var exPrio = prioById.TryGetValue(existing.ProviderId, out var ep) ? ep : 0;
                        if (curPrio > exPrio)
                        {
                            Log($"  去重(PnP {key}): 改用高优先级 {d.ProviderId} 提供（原 {existing.ProviderId}）");
                            deduped[idx] = d;
                        }
                        else
                        {
                            Log($"  去重(PnP {key}): 保留 {existing.ProviderId}，丢弃重复记录 {d.ProviderId}");
                        }
                        continue;
                    }
                    seen[key] = deduped.Count;
                    deduped.Add(d);
                }
                else
                {
                    deduped.Add(d); // 无法归一化（如 demo.sim）原样保留
                }
            }

            Log("");
            Log($"去重后共 {deduped.Count} 条设备记录：");
            foreach (var d in deduped)
            {
                Log($"  · 提供方={d.ProviderId}  phys={d.PhysicalId}  name=\"{d.Name}\"  hw=\"{d.HardwareId}\"");
            }

            // 断言：IR 头只应落在 uvc.winrt，dshow 的 IR 死记录不应出现
            var irUnderDshow = deduped.Any(d =>
                d.ProviderId.Equals("uvc.dshow", StringComparison.OrdinalIgnoreCase) &&
                d.Name != null && (d.Name.IndexOf("infrared", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   d.Name.IndexOf("红外", StringComparison.OrdinalIgnoreCase) >= 0));
            Log("");
            Log(irUnderDshow
                ? "!! 断言失败：去重后仍有 IR 设备挂在 uvc.dshow 下（方案 A 未生效）"
                : "OK：去重后 IR 设备全部由 uvc.winrt 提供，dshow 的 IR 死记录已被丢弃（方案 A 生效）。");
            return irUnderDshow ? 1 : 0;
        }

        /// <summary>复刻主机 NormalizePnpInstance：归一化各后端硬件 ID 为可比较的 PnP 实例键。</summary>
        private static string NormalizePnpInstance(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim().ToUpperInvariant();
            s = Regex.Replace(s, @"\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}", "");
            s = s.Replace('#', '\\');
            if (s.StartsWith("\\\\?\\", StringComparison.Ordinal)) s = s.Substring(4);
            if (s.EndsWith("\\GLOBAL", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 7);
            s = Regex.Replace(s, @"\\+", "\\").Trim('\\');
            return s.Contains("VID_") && s.Contains("PID_") ? s : string.Empty;
        }

        private static void DumpDiag()
        {
            Log("--- 5. 插件自诊断日志尾部 ---");
            DumpOne("uvc_winrt_diag.log");
            DumpOne("uvc_dshow_diag.log");
        }

        private static void DumpOne(string fileName)
        {
            Log($"  · {fileName}");
            try
            {
                var path = Path.Combine(Path.GetTempPath(), fileName);
                if (!File.Exists(path))
                {
                    Log("    (无日志文件)");
                    return;
                }
                var lines = File.ReadAllLines(path);
                foreach (var l in lines.Reverse().Take(25).Reverse())
                {
                    Log("    " + l);
                }
            }
            catch (Exception ex)
            {
                Log($"    (读取失败: {ex.Message})");
            }
        }
    }
}
