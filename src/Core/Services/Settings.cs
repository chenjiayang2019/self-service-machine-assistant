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
        public bool Enabled { get; set; } = false;
        public int IntervalSec { get; set; } = 60;
        public int TimeoutMs { get; set; } = 5000;
        public int OfflineQueueMax { get; set; } = 1000;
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
        /// <summary>设置页退出手势连击次数</summary>
        public int ExitGestureCount { get; set; } = 5;
        /// <summary>连击时间窗（毫秒）</summary>
        public int ExitGestureWindowMs { get; set; } = 3000;
        /// <summary>管理员密码哈希（PBKDF2-SHA256），为空时使用初始密码</summary>
        public string AdminPasswordHash { get; set; } = "";
        public int MaxPasswordAttempts { get; set; } = 5;
        public int LockoutMinutes { get; set; } = 10;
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
        public bool AutoStart { get; set; } = false;
        public bool AutoOpenBrowser { get; set; } = true;
        public int WindowWidth { get; set; } = 800;
        public int WindowHeight { get; set; } = 600;
        public int WindowX { get; set; } = 100;
        public int WindowY { get; set; } = 100;
        
        public List<string> DeviceTypes { get; set; } = new List<string>
        {
            "摄像头"
        };
        
        public bool IsKioskMode { get; set; } = false;
        public string KioskAddress { get; set; } = "";

        /// <summary>摄像头引擎：Legacy（旧实现）/ Plugin（插件化，后续版本启用）</summary>
        public string CameraEngine { get; set; } = "Legacy";

        public ServerConfigSettings ServerConfig { get; set; } = new ServerConfigSettings();
        public ReportingSettings Reporting { get; set; } = new ReportingSettings();
        public UpgradeSettings Upgrade { get; set; } = new UpgradeSettings();
        public SecuritySettings Security { get; set; } = new SecuritySettings();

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
                    AutoStart = loadedSettings.AutoStart;
                    AutoOpenBrowser = loadedSettings.AutoOpenBrowser;
                    WindowWidth = loadedSettings.WindowWidth;
                    WindowHeight = loadedSettings.WindowHeight;
                    WindowX = loadedSettings.WindowX;
                    WindowY = loadedSettings.WindowY;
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
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading settings: {ex.Message}");
            }
        }

        public void Save()
        {
            try
            {
                // 保存前对 DeviceTypes 去重
                DeviceTypes = DeviceTypes?.Distinct().ToList() ?? new List<string> { "摄像头", "指纹识别器" };
                
                var serializer = new XmlSerializer(typeof(Settings));
                using var writer = new StreamWriter(ResolveSettingsPath());
                serializer.Serialize(writer, this);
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