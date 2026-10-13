namespace ThisDLL.Core.Models
{
    /// <summary>升级时间窗（ISO 8601 字符串；应用切换仅发生在窗口内）</summary>
    public class UpgradeWindow
    {
        public string Start { get; set; }
        public string End { get; set; }

        public bool Contains(DateTime now)
        {
            if (string.IsNullOrEmpty(Start) || string.IsNullOrEmpty(End)) return false;
            if (!DateTimeOffset.TryParse(Start, out var start)) return false;
            if (!DateTimeOffset.TryParse(End, out var end)) return false;
            var local = new DateTimeOffset(now);
            return local >= start && local <= end;
        }
    }

    /// <summary>升级检测接口（/api/terminal/upgrade/check）返回的 data 节点</summary>
    public class UpgradeCheckData
    {
        public bool HasUpdate { get; set; }
        public string TaskId { get; set; }
        public string Version { get; set; }
        public string PackageUrl { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public UpgradeWindow Window { get; set; } = new UpgradeWindow();
        public bool ForceUpgrade { get; set; }
    }

    /// <summary>升级阶段常量（idle/checking/downloading/ready/installing/failed）</summary>
    public static class UpgradePhases
    {
        public const string Idle = "idle";
        public const string Checking = "checking";
        public const string Downloading = "downloading";
        public const string Ready = "ready";
        public const string Installing = "installing";
        public const string Failed = "failed";
    }

    /// <summary>升级服务运行状态快照（供 /upgrade/status 查询）</summary>
    public class UpgradeStatusSnapshot
    {
        public string Phase { get; set; } = UpgradePhases.Idle;
        public bool Enabled { get; set; }
        public string DeviceId { get; set; }
        public string CurrentVersion { get; set; }
        public string TaskId { get; set; }
        public string TargetVersion { get; set; }
        public double ProgressPercent { get; set; }
        public long DownloadedBytes { get; set; }
        public long TotalBytes { get; set; }
        public string Message { get; set; }
        public DateTime? LastCheckTime { get; set; }
        public DateTime? LastSuccessTime { get; set; }
        public string BaseUrl { get; set; }
    }
}