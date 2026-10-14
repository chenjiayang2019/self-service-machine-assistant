using OpenCvSharp;

namespace ThisDLL.Camera.Abstractions
{
    /// <summary>
    /// 摄像头插件契约版本。主机与插件各自声明实现版本，
    /// 兼容规则：主版本必须一致，插件次版本不得高于主机（主机向后兼容旧插件）。
    /// </summary>
    public static class CameraContract
    {
        public const int SupportedMajor = 1;
        public const int SupportedMinor = 0;

        /// <summary>判断插件契约版本是否与主机兼容</summary>
        public static bool IsCompatible(Version pluginVersion)
        {
            return pluginVersion != null &&
                   pluginVersion.Major == SupportedMajor &&
                   pluginVersion.Minor <= SupportedMinor;
        }
    }

    /// <summary>
    /// 摄像头硬件适配插件契约（SPI）。一个实例对应一台已打开的物理设备：
    /// Enumerate/GetCapabilities 可在未打开时调用，Open 成功后 ReadFrame/Close 可用。
    /// 实现要求：所有方法内部消化硬件异常（返回 false/空列表），不得向主机抛出。
    /// </summary>
    public interface ICameraProvider : IDisposable
    {
        /// <summary>插件唯一标识（与 manifest.id 一致），如 "uvc.dshow"</summary>
        string ProviderId { get; }

        /// <summary>展示名</summary>
        string DisplayName { get; }

        /// <summary>插件实现的契约版本</summary>
        Version ContractVersion { get; }

        /// <summary>插件能力描述（支持的分辨率/帧率等）</summary>
        CameraCapabilities GetCapabilities();

        /// <summary>枚举该后端可用的物理设备（未打开设备时也可调用）</summary>
        IReadOnlyList<CameraDeviceDescriptor> Enumerate();

        /// <summary>按物理设备标识打开相机（重复打开同一设备应返回 true 以支持复用）</summary>
        bool Open(string physicalId, CameraOpenOptions options);

        /// <summary>
        /// 读取一帧（BGR24）。返回的 Mat 由插件内部复用：
        /// 消费方必须在下次 ReadFrame 前完成处理，如需跨帧持有必须自行 Clone。
        /// </summary>
        bool ReadFrame(out VideoFrame frame, int timeoutMs);

        /// <summary>关闭当前设备</summary>
        void Close();
    }

    /// <summary>物理设备描述</summary>
    public sealed class CameraDeviceDescriptor
    {
        /// <summary>插件内物理设备标识（如 DSHOW 索引 "0"）</summary>
        public string PhysicalId { get; set; }

        /// <summary>设备展示名</summary>
        public string Name { get; set; }

        /// <summary>硬件匹配标识（WMI DeviceID 等，供按硬件路由；可为空）</summary>
        public string HardwareId { get; set; }

        /// <summary>所属插件标识</summary>
        public string ProviderId { get; set; }
    }

    /// <summary>打开参数</summary>
    public sealed class CameraOpenOptions
    {
        public int Width { get; set; } = 640;
        public int Height { get; set; } = 480;
        public int Fps { get; set; } = 30;
    }

    /// <summary>插件能力</summary>
    public sealed class CameraCapabilities
    {
        /// <summary>支持的分辨率（"宽x高"）</summary>
        public IReadOnlyList<string> Resolutions { get; set; } = Array.Empty<string>();

        /// <summary>支持的帧率选项</summary>
        public IReadOnlyList<int> FpsOptions { get; set; } = Array.Empty<int>();

        /// <summary>是否支持 Enumerate 精确枚举</summary>
        public bool SupportsEnumeration { get; set; } = true;
    }

    /// <summary>视频帧（BGR24）。Mat 由插件内部复用，消费方跨帧持有必须 Clone。</summary>
    public sealed class VideoFrame : IDisposable
    {
        public Mat Mat { get; }
        public DateTime Timestamp { get; }
        public int Width => Mat?.Cols ?? 0;
        public int Height => Mat?.Rows ?? 0;

        public VideoFrame(Mat mat)
        {
            Mat = mat;
            Timestamp = DateTime.Now;
        }

        public void Dispose()
        {
            // Mat 由插件内部持有与复用，此处分隔所有权：Dispose 仅标记消费完成，不释放 Mat。
        }
    }
}
