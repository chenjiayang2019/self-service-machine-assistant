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

        public void Load()
        {
            try
            {
                var path = ResolveSettingsPath();
                if (File.Exists(path))
                {
                    var serializer = new XmlSerializer(typeof(Settings));
                    using var reader = new StreamReader(path);
                    var loadedSettings = (Settings)serializer.Deserialize(reader);
                    HttpPort = loadedSettings.HttpPort;
                    EnableCors = loadedSettings.EnableCors;
                    ApiKey = loadedSettings.ApiKey;
                    // 终端→控制中心 的共享密钥：旧版 settings.xml 缺失时保留默认（空 = 不发送）
                    TerminalApiKey = loadedSettings.TerminalApiKey ?? "";
                    AutoStart = loadedSettings.AutoStart;
                    AutoOpenBrowser = loadedSettings.AutoOpenBrowser;
                    WindowWidth = loadedSettings.WindowWidth;
                    WindowHeight = loadedSettings.WindowHeight;
                    WindowX = loadedSettings.WindowX;
                    WindowY = loadedSettings.WindowY;
                    // 窗口最大尺寸上限：旧版 settings.xml 缺失（或为 0）时保留默认 1280×800
                    if (loadedSettings.WindowMaxWidth > 0) WindowMaxWidth = loadedSettings.WindowMaxWidth;
                    if (loadedSettings.WindowMaxHeight > 0) WindowMaxHeight = loadedSettings.WindowMaxHeight;
                    if (loadedSettings.DeviceTypes != null && loadedSettings.DeviceTypes.Count > 0)
                    {
                        DeviceTypes = loadedSettings.DeviceTypes.Distinct().ToList();
                    }
                    IsKioskMode = loadedSettings.IsKioskMode;
                    KioskAddress = loadedSettings.KioskAddress ?? "";
                    if (!string.IsNullOrWhiteSpace(loadedSettings.CameraEngine))
                    {
                        CameraEngine = loadedSettings.CameraEngine;
                    }
                    // 新增配置段：旧版 settings.xml 缺失时保留默认值
                    ServerConfig = loadedSettings.ServerConfig ?? ServerConfig;
                    Reporting = loadedSettings.Reporting ?? Reporting;
                    Upgrade = loadedSettings.Upgrade ?? Upgrade;
                    Security = loadedSettings.Security ?? Security;
                    Notification = loadedSettings.Notification ?? Notification;
                    RemoteConfig = loadedSettings.RemoteConfig ?? RemoteConfig;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading settings: {ex.Message}");
            }
        }

        // ---------- 远程配置覆盖（仅内存生效，不写盘） ----------

        private sealed class RemoteOverrideEntry
        {
            /// <summary>控制中心下发的值（运行期以此为准）</summary>
            public object Remote;
            /// <summary>本地基线值（首次接管时记录，用于回落与「没有的走本地」）</summary>
            public object LocalBaseline;
        }

        // private 字段不会被 XmlSerializer 序列化
        private readonly Dictionary<string, RemoteOverrideEntry> _remoteOverrides = new();
        private readonly object _remoteLock = new();

        /// <summary>当前被控制中心接管的配置键（供状态展示/排查）</summary>
        public IReadOnlyList<string> RemoteManagedKeys
        {
            get { lock (_remoteLock) return _remoteOverrides.Keys.ToList(); }
        }

        /// <summary>
        /// 应用一批远程配置（仅内存生效）。未出现在本次 items 中的受管键按本地基线回落，
        /// 从而满足「控制中心没有的走本地」。返回实际生效的键数。
        /// </summary>
        public int ApplyRemoteBatch(IDictionary<string, object> items)
        {
            var applied = 0;
            lock (_remoteLock)
            {
                if (items != null)
                {
                    foreach (var kv in items)
                    {
                        if (!TryReadField(kv.Key, out var current)) continue; // 不支持远程管理的键
                        if (!_remoteOverrides.TryGetValue(kv.Key, out var entry))
                        {
                            entry = new RemoteOverrideEntry { LocalBaseline = current };
                            _remoteOverrides[kv.Key] = entry;
                        }
                        entry.Remote = kv.Value;
                        TryWriteField(kv.Key, kv.Value);
                        applied++;
                    }
                }

                // 本轮未下发的受管键 → 回退本地基线
                var stale = _remoteOverrides.Keys
                    .Where(k => items == null || !items.ContainsKey(k))
                    .ToList();
                foreach (var key in stale)
                {
                    TryWriteField(key, _remoteOverrides[key].LocalBaseline);
                    _remoteOverrides.Remove(key);
                }
            }
            return applied;
        }

        /// <summary>清除全部远程覆盖并按本地基线还原</summary>
        public void RevertRemoteAll()
        {
            lock (_remoteLock)
            {
                foreach (var kv in _remoteOverrides)
                {
                    TryWriteField(kv.Key, kv.Value.LocalBaseline);
                }
                _remoteOverrides.Clear();
            }
        }

        /// <summary>
        /// 当前被控制中心接管的主程序配置项快照（键 → 生效的远端值），
        /// 供本机管理页「连接配置 → 终端配置」展示；未被接管的键不会出现。
        /// </summary>
        public Dictionary<string, object> GetRemoteAppliedSnapshot()
        {
            lock (_remoteLock)
            {
                return _remoteOverrides.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Remote,
                    StringComparer.Ordinal);
            }
        }

        /// <summary>公开访问：读取受管键的**当前生效值**（远程优先）；不支持远程管理的键返回 false</summary>
        public bool TryGetEffective(string key, out object value) => TryReadField(key, out value);

        /// <summary>公开访问：该键的**本地基线**（未被控制中心接管时为 null），供本机管理页对照展示</summary>
        public object GetRemoteLocalBaseline(string key)
        {
            lock (_remoteLock)
            {
                return _remoteOverrides.TryGetValue(key, out var entry) ? entry.LocalBaseline : null;
            }
        }

        /// <summary>读取受管键对应的本地字段当前值；key 不支持远程管理时返回 false</summary>
        private bool TryReadField(string key, out object value)
        {
            switch (key)
            {
                case "reporting.enabled": value = Reporting?.Enabled ?? false; return true;
                case "reporting.intervalSec": value = Reporting?.IntervalSec ?? 60; return true;
                case "reporting.deviceName": value = Reporting?.DeviceName ?? ""; return true;
                case "upgrade.enabled": value = Upgrade?.Enabled ?? false; return true;
                case "upgrade.checkIntervalMin": value = Upgrade?.CheckIntervalMin ?? 30; return true;
                case "notification.showConnectionToast": value = Notification?.ShowConnectionToast ?? true; return true;
                case "security.maxPasswordAttempts": value = Security?.MaxPasswordAttempts ?? 5; return true;
                case "security.lockoutMinutes": value = Security?.LockoutMinutes ?? 10; return true;
                default: value = null; return false;
            }
        }

        /// <summary>写入受管键对应的本地字段；值类型不匹配或 key 不支持时返回 false（保持原值）</summary>
        private bool TryWriteField(string key, object value)
        {
            switch (key)
            {
                case "reporting.enabled":
                    if (value is not bool re) return false;
                    Reporting ??= new ReportingSettings();
                    Reporting.Enabled = re;
                    return true;
                case "reporting.intervalSec":
                    if (value is not int ri) return false;
                    Reporting ??= new ReportingSettings();
                    Reporting.IntervalSec = ri;
                    return true;
                case "reporting.deviceName":
                    if (value is not string rd) return false;
                    Reporting ??= new ReportingSettings();
                    Reporting.DeviceName = rd;
                    return true;
                case "upgrade.enabled":
                    if (value is not bool ue) return false;
                    Upgrade ??= new UpgradeSettings();
                    Upgrade.Enabled = ue;
                    return true;
                case "upgrade.checkIntervalMin":
                    if (value is not int uc) return false;
                    Upgrade ??= new UpgradeSettings();
                    Upgrade.CheckIntervalMin = uc;
                    return true;
                case "notification.showConnectionToast":
                    if (value is not bool nt) return false;
                    Notification ??= new NotificationSettings();
                    Notification.ShowConnectionToast = nt;
                    return true;
                case "security.maxPasswordAttempts":
                    if (value is not int sp) return false;
                    Security ??= new SecuritySettings();
                    Security.MaxPasswordAttempts = sp;
                    return true;
                case "security.lockoutMinutes":
                    if (value is not int sl) return false;
                    Security ??= new SecuritySettings();
                    Security.LockoutMinutes = sl;
                    return true;
                default:
                    return false;
            }
        }

        public void Save()
        {
            try
            {
                // 保存前对 DeviceTypes 去重
                DeviceTypes = DeviceTypes?.Distinct().ToList() ?? new List<string> { "摄像头", "指纹识别器" };

                // 受管键：本机改动记为新的本地基线，写盘时回落基线值，避免把控制中心的值写进本地配置文件
                var hasRemote = false;
                lock (_remoteLock)
                {
                    if (_remoteOverrides.Count > 0)
                    {
                        hasRemote = true;
                        foreach (var kv in _remoteOverrides)
                        {
                            if (TryReadField(kv.Key, out var current) && !Equals(current, kv.Value.Remote))
                            {
                                kv.Value.LocalBaseline = current;
                                Console.WriteLine($"[RemoteConfig] 本机修改了受管键 {kv.Key}（运行期仍以控制中心为准，本地基线已更新）");
                            }
                            TryWriteField(kv.Key, kv.Value.LocalBaseline);
                        }
                    }
                }

                try
                {
                    var serializer = new XmlSerializer(typeof(Settings));
                    using var writer = new StreamWriter(ResolveSettingsPath());
                    serializer.Serialize(writer, this);
                }
                finally
                {
                    if (hasRemote)
                    {
                        lock (_remoteLock)
                        {
                            foreach (var kv in _remoteOverrides)
                            {
                                TryWriteField(kv.Key, kv.Value.Remote);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving settings: {ex.Message}");
            }
        }

        public void SetAutoStart(bool enable)
        {
            AutoStart = enable;
            try
            {
                var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);
                if (enable)
                {
                    key?.SetValue("ThisDLL", Environment.ProcessPath);
                }
                else
                {
                    key?.DeleteValue("ThisDLL", false);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error setting auto start: {ex.Message}");
            }
        }
    }
}