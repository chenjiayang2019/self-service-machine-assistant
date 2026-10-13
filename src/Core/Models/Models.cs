namespace ThisDLL.Core.Models
{
    public class DeviceInfo
    {
        public string DeviceID { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Status { get; set; }
        public string HardwareID { get; set; }
        public string DriverVersion { get; set; }
        public string ConnectionType { get; set; }
        public bool IsEnabled { get; set; }

        /// <summary>来源插件 ID（插件引擎枚举的设备才有值；WMI 兜底设备为空）</summary>
        public string Provider { get; set; }

        /// <summary>来源插件自带设置页 URL（未声明为 null；控制台据此加载插件设置页）</summary>
        public string SettingsPage { get; set; }
    }
}
