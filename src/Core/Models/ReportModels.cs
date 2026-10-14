namespace ThisDLL.Core.Models
{
    /// <summary>状态上报协议 v1 —— 系统状态</summary>
    public class ReportSystemStatus
    {
        /// <summary>CPU 使用率（%）</summary>
        public double CpuUsage { get; set; }
        /// <summary>内存使用率（%）</summary>
        public double MemUsage { get; set; }
        /// <summary>系统盘剩余空间（GB）</summary>
        public double DiskFreeGB { get; set; }
        /// <summary>系统运行时长（秒）</summary>
        public long UptimeSec { get; set; }
        public string OsVersion { get; set; }
        public List<string> Ips { get; set; } = new List<string>();
    }

    /// <summary>状态上报协议 v1 —— 硬件模块状态（status: online/offline/warning/error）</summary>
    public class ReportModuleStatus
    {
        public string Name { get; set; }
        public string Status { get; set; } = "online";
        /// <summary>模块自定义扩展字段（协议向前兼容，管理端忽略未知字段）</summary>
        public Dictionary<string, object> Detail { get; set; } = new Dictionary<string, object>();
    }

    /// <summary>状态上报协议 v1 —— 完整上报体</summary>
    public class StatusReport
    {
        public string ProtocolVersion { get; set; } = "1.0";
        public string DeviceId { get; set; }
        /// <summary>终端显示名称（终端侧「连接配置」可修改，管理端用于识别）</summary>
        public string DeviceName { get; set; }
        public string AppVersion { get; set; }
        public DateTime Timestamp { get; set; }
        /// <summary>自增序号（持久化，用于丢失/乱序检测）</summary>
        public long Seq { get; set; }
        public ReportSystemStatus System { get; set; } = new ReportSystemStatus();
        public List<ReportModuleStatus> Modules { get; set; } = new List<ReportModuleStatus>();
    }
}