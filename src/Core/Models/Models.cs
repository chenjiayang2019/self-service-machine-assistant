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
    }
}
