namespace ThisDLL.Core.Services
{
    /// <summary>服务器地址配置（内网/外网）</summary>
    public class ServerConfigSettings
    {
        public string IntranetUrl { get; set; } = "";
        public string ExtranetUrl { get; set; } = "";
        /// <summary>通道策略：auto（内网优先、外网兜底）/ intranet / extranet</summary>
        public string Channel { get; set; } = "auto";
    }

    /// <summary>状态上报配置</summary>
    public class ReportingSettings
    {
        /// <summary>是否启用状态上报（默认开启：后台设备台账的在线状态依赖它）</summary>
        public bool Enabled { get; set; } = true;
        public int IntervalSec { get; set; } = 60;
        public int TimeoutMs { get; set; } = 5000;
        public int OfflineQueueMax { get; set; } = 1000;
        /// <summary>终端显示名称：随状态上报发送给管理端用于识别，留空则管理端仅显示设备 ID</summary>
        public string DeviceName { get; set; } = "";
    }

    /// <summary>远程升级配置</summary>
    public class UpgradeSettings
    {
        public bool Enabled { get; set; } = false;
        public int CheckIntervalMin { get; set; } = 30;
        /// <summary>下载限速（KB/s），0 表示不限速</summary>
        public int DownloadSpeedLimitKBps { get; set; } = 0;
    }

    /// <summary>退出防护与管理员验证配置</summary>
    public class SecuritySettings
    {
        /// <summary>管理员密码哈希（PBKDF2-SHA256），为空时使用初始密码</summary>
        public string AdminPasswordHash { get; set; } = "";
        public int MaxPasswordAttempts { get; set; } = 5;
        public int LockoutMinutes { get; set; } = 10;
    }

    /// <summary>通知提示配置</summary>
    public class NotificationSettings
    {
        /// <summary>是否显示右下角连接状态提示（与控制中心断开/恢复时弹出）</summary>
        public bool ShowConnectionToast { get; set; } = true;
    }

    /// <summary>远程配置下发（控制中心集中管控相关配置项）</summary>
    public class RemoteConfigSettings
    {
        /// <summary>是否启用远程配置拉取：关闭后不发任何请求，行为与本地单机一致</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>运行期重新拉取周期（分钟），用于发现控制中心的配置版本变更</summary>
        public int CheckIntervalMin { get; set; } = 5;
    }

    public class Settings
    {
        private const string SettingsFile = "settings.xml";

        /// <summary>
        /// 配置文件路径解析：优先使用 exe 同级目录（部署场景，publish/settings.xml 真正生效），
        /// 不存在时回落当前工作目录（开发场景从仓库根启动）。
        /// </summary>
        private static string ResolveSettingsPath()
        {
            var besideExe = Path.Combine(AppContext.BaseDirectory, SettingsFile);
            if (File.Exists(besideExe)) return besideExe;
            return SettingsFile;
        }

        public int HttpPort { get; set; } = 8080;
        public bool EnableCors { get; set; } = true;
        public string ApiKey { get; set; } = "default-api-key";

        /// <summary>
        /// 控制中心终端接口共享密钥（对应后台 admin/data/terminal-key）。
        /// 留空 = 不发送；后台未配置该密钥时不校验（向后兼容）。
        /// </summary>
        public string TerminalApiKey { get; set; } = "";
        public bool AutoStart { get; set; } = false;
        public bool AutoOpenBrowser { get; set; } = true;
        public int WindowWidth { get; set; } = 800;
        public int WindowHeight { get; set; } = 600;
        public int WindowX { get; set; } = 100;
        public int WindowY { get; set; } = 100;

        /// <summary>首页/设置窗口的最大尺寸上限（像素）：防止辅助窗口被拖大或最大化占满整屏；任一 ≤0 表示不限制</summary>
        public int WindowMaxWidth { get; set; } = 1920;
        public int WindowMaxHeight { get; set; } = 1200;

        /// <summary>
        /// 窗口尺寸自适应（默认开启）：按**屏幕工作区**等比收敛到 7:4，不再依赖写死的 1920×1200。
        /// 现场分辨率混装（1080p / 2K / 2880×1800）且存在 125%/150% 缩放，
        /// 写死上限的后果是 2.8K 屏上窗口只占 2/3 面积；关掉本项则回退到 WindowMaxWidth/Height 的固定上限行为。
        /// </summary>
        public bool WindowAutoFit { get; set; } = true;

        /// <summary>
        /// 自适应时窗口占工作区的百分比（30-100，默认 88）：留一圈边距，避免贴边/被任务栏压住。
        /// 仅在 WindowAutoFit=true 时生效。
        /// </summary>
        public int WindowFitPercent { get; set; } = 88;

        
        public List<string> DeviceTypes { get; set; } = new List<string>
        {
            "摄像头"
        };
        
        public bool IsKioskMode { get; set; } = false;
        public string KioskAddress { get; set; } = "";

        /// <summary>
        /// 摄像头引擎：Plugin（默认，插件化）/ Legacy（一期实现，已弃用，计划下个版本移除）。
        /// 默认值必须与出厂 settings.xml 保持一致——此前代码默认 Legacy、配置文件写 Plugin，
        /// 导致「缺配置的新机器」会走到一条没人验证的路径上。
        /// </summary>
        public string CameraEngine { get; set; } = "Plugin";

        public ServerConfigSettings ServerConfig { get; set; } = new ServerConfigSettings();
        public ReportingSettings Reporting { get; set; } = new ReportingSettings();
        public UpgradeSettings Upgrade { get; set; } = new UpgradeSettings();
        public SecuritySettings Security { get; set; } = new SecuritySettings();
        public NotificationSettings Notification { get; set; } = new NotificationSettings();
        public RemoteConfigSettings RemoteConfig { get; set; } = new RemoteConfigSettings();
        // ---------- 持久化与自启（实现见 Settings/SettingsStore.cs） ----------

        public void Load() => SettingsStore.LoadInto(this);
        public void Save() => SettingsStore.SaveFrom(this);
        public void SetAutoStart(bool enable) => SettingsStore.SetAutoStart(this, enable);

        // ---------- 远端下发覆盖（实现见 Settings/RemoteOverrideRegistry.cs） ----------

        private readonly RemoteOverrideRegistry _remoteOverrides;

        public Settings()
        {
            _remoteOverrides = new RemoteOverrideRegistry(this);
        }

        /// <summary>供 SettingsStore 写盘时临时回落基线</summary>
        internal RemoteOverrideRegistry RemoteOverrides => _remoteOverrides;

        /// <summary>当前被控制中心接管的配置键（供状态展示/排查）</summary>
        public IReadOnlyList<string> RemoteManagedKeys => _remoteOverrides.ManagedKeys;

        /// <summary>
        /// 应用一批远程配置（仅内存生效）。未出现在本次 items 中的受管键按本地基线回落，
        /// 从而满足「控制中心没有的走本地」。返回实际生效的键数。
        /// </summary>
        public int ApplyRemoteBatch(IDictionary<string, object> items) => _remoteOverrides.ApplyBatch(items);

        /// <summary>清除全部远程覆盖并按本地基线还原</summary>
        public void RevertRemoteAll() => _remoteOverrides.RevertAll();

        /// <summary>当前被接管的配置项快照（键 → 生效的远端值）</summary>
        public Dictionary<string, object> GetRemoteAppliedSnapshot() => _remoteOverrides.GetSnapshot();

        /// <summary>读取受管键的当前生效值（远程优先）；不支持的键返回 false</summary>
        public bool TryGetEffective(string key, out object value) => _remoteOverrides.TryGetEffective(key, out value);

        /// <summary>该键的本地基线（未被接管时为 null）</summary>
        public object GetRemoteLocalBaseline(string key) => _remoteOverrides.GetLocalBaseline(key);
    }
}
