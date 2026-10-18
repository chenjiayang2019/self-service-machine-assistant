using System.Text.RegularExpressions;

namespace ThisDLL.Core.Services.Logs
{
    /// <summary>日志文件条目（供后台浏览）</summary>
    public sealed class LogFileInfo
    {
        public string Type { get; set; }
        /// <summary>类型中文名（后台直接展示，避免两端各维护一份类型表）</summary>
        public string Label { get; set; }
        public string Name { get; set; }
        public long Size { get; set; }
        public string Modified { get; set; }
    }

    /// <summary>
    /// 可远程浏览的日志白名单与安全读取。**安全约束（任一不满足即拒绝）**：
    /// 1) 类型必须在白名单内——调用方只能给类型 ID，**不能给目录**；
    /// 2) 文件名必须是纯文件名（不含路径分隔符 / ".."），长度受限；
    /// 3) 文件名必须匹配该类型的文件通配（如仅 uvc_dshow_diag*.log）；
    /// 4) 解析后的完整路径必须仍位于该类型目录内（防拼接/符号链接绕过）；
    /// 5) 单文件读取有字节上限，超出只取**尾部**（日志关心的最新内容在后半段）。
    /// </summary>
    public static class LogCatalog
    {
        /// <summary>单类型最多列出的文件数</summary>
        public const int MaxFilesPerType = 200;

        /// <summary>单次读取的字节上限（超出取尾部）</summary>
        public const int MaxReadBytes = 512 * 1024;

        public sealed class LogTypeSpec
        {
            public string Id { get; init; }
            public string Label { get; init; }
            public string Dir { get; init; }
            public string Pattern { get; init; }
        }

        private static readonly Regex NameRegex = new(@"^[^\\/:*?""<>|]{1,128}$", RegexOptions.Compiled);

        private static readonly LogTypeSpec[] Specs =
        {
            new() { Id = "app", Label = "主程序运行日志", Dir = Path.Combine(AppContext.BaseDirectory, "logs"), Pattern = "*.log" },
            new() { Id = "camera-dshow", Label = "摄像头诊断（DirectShow 插件）", Dir = Path.GetTempPath(), Pattern = "uvc_dshow_diag*.log" },
            new() { Id = "camera-winrt", Label = "摄像头诊断（WinRT 红外插件）", Dir = Path.GetTempPath(), Pattern = "uvc_winrt_diag*.log" },
            new() { Id = "report-data", Label = "上报离线队列/序号", Dir = Path.Combine(AppContext.BaseDirectory, "data"), Pattern = "report-*.*" }
        };

        public static IReadOnlyList<LogTypeSpec> Types => Specs;

        private static LogTypeSpec Find(string type) =>
            Specs.FirstOrDefault(s => string.Equals(s.Id, type, StringComparison.OrdinalIgnoreCase));

        /// <summary>列出白名单类型下的日志文件（按修改时间倒序）；type 为空时列出全部类型</summary>
        public static List<LogFileInfo> Inventory(string type = null)
        {
            var result = new List<LogFileInfo>();
            foreach (var spec in Specs)
            {
                if (!string.IsNullOrEmpty(type) && !string.Equals(spec.Id, type, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (!Directory.Exists(spec.Dir)) continue;
                    foreach (var file in new DirectoryInfo(spec.Dir)
                                 .EnumerateFiles(spec.Pattern, SearchOption.TopDirectoryOnly)
                                 .OrderByDescending(f => f.LastWriteTimeUtc)
                                 .Take(MaxFilesPerType))
                    {
                        if (!NameRegex.IsMatch(file.Name)) continue;
                        result.Add(new LogFileInfo
                        {
                            Type = spec.Id,
                            Label = spec.Label,
                            Name = file.Name,
                            Size = file.Length,
                            Modified = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
                        });
                    }
                }
                catch
                {
                    // 单个类型读目录失败不影响其它类型
                }
            }
            return result;
        }

        /// <summary>
        /// 安全读取指定类型的指定日志文件。失败返回 null 并给出原因（原因会在服务端日志与上报中体现）。
        /// </summary>
        public static string Read(string type, string name, out string error)
        {
            error = null;

            var spec = Find(type);
            if (spec == null)
            {
                error = $"不支持的类型：{type}";
                return null;
            }
            if (string.IsNullOrWhiteSpace(name) || !NameRegex.IsMatch(name) ||
                name.Contains("..", StringComparison.Ordinal))
            {
                error = "文件名非法（必须是纯文件名）";
                return null;
            }

            // 通配匹配（把 * 转成 .* 后整体锚定）
            var pattern = "^" + Regex.Escape(spec.Pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            if (!Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase))
            {
                error = $"文件名不符合该类型的允许范围（{spec.Pattern}）";
                return null;
            }

            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(spec.Dir, name));
            }
            catch
            {
                error = "路径解析失败";
                return null;
            }

            var allowedRoot = Path.GetFullPath(spec.Dir);
            if (!full.StartsWith(allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                error = "路径越界（拒绝访问目录外的文件）";
                return null;
            }
            if (!File.Exists(full))
            {
                error = "文件不存在";
                return null;
            }

            try
            {
                using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var size = fs.Length;
                if (size > MaxReadBytes)
                {
                    fs.Seek(-MaxReadBytes, SeekOrigin.End);
                    using var readerTail = new StreamReader(fs);
                    var tail = readerTail.ReadToEnd();
                    return $"[已截断] 文件共 {size} 字节，以下为最后 {MaxReadBytes} 字节：\r\n" + tail;
                }
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                error = $"读取失败：{ex.Message}";
                return null;
            }
        }
    }
}
