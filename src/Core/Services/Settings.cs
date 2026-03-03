
namespace ThisDLL.Core.Services
{
    public class Settings
    {
        private const string SettingsFile = "settings.xml";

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

        public void Load()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var serializer = new XmlSerializer(typeof(Settings));
                    using var reader = new StreamReader(SettingsFile);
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
                using var writer = new StreamWriter(SettingsFile);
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