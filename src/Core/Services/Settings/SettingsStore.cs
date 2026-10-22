using System.Xml.Serialization;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// settings.xml 的读写与开机自启注册表。
    ///
    /// 自 Settings 拆出：这些是「磁盘/注册表」职责，与配置数据结构无关。
    /// 拆开后 Settings 是纯 POCO（XmlSerializer 直接序列化），本类只做 IO。
    /// </summary>
    internal static class SettingsStore
    {
        private const string SettingsFile = "settings.xml";

        /// <summary>
        /// 配置文件路径解析：优先使用 exe 同级目录（部署场景，publish/settings.xml 真正生效），
        /// 不存在时回落当前工作目录（开发场景从仓库根启动）。
        /// </summary>
        public static string ResolvePath()
        {
            var besideExe = Path.Combine(AppContext.BaseDirectory, SettingsFile);
            if (File.Exists(besideExe)) return besideExe;
            return SettingsFile;
        }

        /// <summary>从 settings.xml 读入（旧版文件缺失的字段保留默认值）</summary>
        public static void LoadInto(Settings settings)
        {
            try
            {
                var path = ResolvePath();
                if (!File.Exists(path)) return;

                var serializer = new XmlSerializer(typeof(Settings));
                using var reader = new StreamReader(path);
                if (serializer.Deserialize(reader) is not Settings loaded) return;

                ApplyLoaded(settings, loaded);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading settings: {ex.Message}");
            }
        }

        /// <summary>
        /// 把反序列化结果映射到目标实例。**独立成 public 方法是为了可测**：
        /// 下面这 22 行是手抄字段，一旦新增属性忘了加映射，配置会**静默失效**（不报错、不警告，
        /// 表现为"settings.xml 里明明配了、程序就是不用"）。真实事故：TerminalApiKey 因此丢过一次
        /// （终端不发密钥 → 后台 401 → 日志采集/配置拉取全挂却查不出原因）。
        /// tests/ThisDLL.Tests/SettingsLoadCoverageTests 用反射遍历所有公开可写属性，漏映射即测试失败。
        /// </summary>
        public static void ApplyLoaded(Settings settings, Settings loaded)
        {
            if (settings == null || loaded == null) return;

            settings.HttpPort = loaded.HttpPort;
            settings.EnableCors = loaded.EnableCors;
            settings.ApiKey = loaded.ApiKey;
            // 终端→控制中心 的共享密钥：旧版 settings.xml 缺失时保留默认（空 = 不发送）
            settings.TerminalApiKey = loaded.TerminalApiKey ?? "";
            settings.AutoStart = loaded.AutoStart;
            settings.AutoOpenBrowser = loaded.AutoOpenBrowser;
            settings.WindowWidth = loaded.WindowWidth;
            settings.WindowHeight = loaded.WindowHeight;
            settings.WindowX = loaded.WindowX;
            settings.WindowY = loaded.WindowY;
            // 窗口最大尺寸上限：旧版 settings.xml 缺失（或为 0）时保留默认 1280×800
            if (loaded.WindowMaxWidth > 0) settings.WindowMaxWidth = loaded.WindowMaxWidth;
            if (loaded.WindowMaxHeight > 0) settings.WindowMaxHeight = loaded.WindowMaxHeight;
            // 窗口自适应：旧版 settings.xml 缺这两个字段时，反序列化出的 loaded 取的是类默认值
            // （WindowAutoFit=true / WindowFitPercent=88），因此直接赋值即可，不能加 `if (>0)` 之类的守卫，
            // 否则 WindowAutoFit=false 这个「显式关闭」的意图会被静默吃掉。
            settings.WindowAutoFit = loaded.WindowAutoFit;
            settings.WindowFitPercent = loaded.WindowFitPercent;
            if (loaded.DeviceTypes != null && loaded.DeviceTypes.Count > 0)
            {
                settings.DeviceTypes = loaded.DeviceTypes.Distinct().ToList();
            }
            settings.IsKioskMode = loaded.IsKioskMode;
            settings.KioskAddress = loaded.KioskAddress ?? "";
            if (!string.IsNullOrWhiteSpace(loaded.CameraEngine))
            {
                settings.CameraEngine = loaded.CameraEngine;
            }
            // 新增配置段：旧版 settings.xml 缺失时保留默认值
            settings.ServerConfig = loaded.ServerConfig ?? settings.ServerConfig;
            settings.Reporting = loaded.Reporting ?? settings.Reporting;
            settings.Upgrade = loaded.Upgrade ?? settings.Upgrade;
            settings.Security = loaded.Security ?? settings.Security;
            settings.Notification = loaded.Notification ?? settings.Notification;
            settings.RemoteConfig = loaded.RemoteConfig ?? settings.RemoteConfig;
        }

        /// <summary>写回 settings.xml（写盘时把受管键回落为本地基线，避免把远端值写进本地文件）</summary>
        public static void SaveFrom(Settings settings)
        {
            try
            {
                // 保存前对 DeviceTypes 去重
                settings.DeviceTypes = settings.DeviceTypes?.Distinct().ToList()
                                       ?? new List<string> { "摄像头", "指纹识别器" };

                settings.RemoteOverrides.RunWithLocalBaseline(() =>
                {
                    var serializer = new XmlSerializer(typeof(Settings));
                    using var writer = new StreamWriter(ResolvePath());
                    serializer.Serialize(writer, settings);
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving settings: {ex.Message}");
            }
        }

        /// <summary>设置开机自启：写注册表并同步内存字段</summary>
        public static void SetAutoStart(Settings settings, bool enable)
        {
            settings.AutoStart = enable;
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
