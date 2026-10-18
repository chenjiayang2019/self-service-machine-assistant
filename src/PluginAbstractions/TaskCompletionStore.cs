using System.Text.Json;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 已执行任务的**持久化**记录：用于「同一任务只执行一次」的幂等保证。
    ///
    /// 为什么必须落盘：系统类命令（reboot / shutdown / restart-program）会让进程中断重启，
    /// 进程内集合醒来就没了。若执行结果的上报又没到达控制中心，后台会继续下发同一任务，
    /// 终端就会**反复重启/关机** —— 这类故障在无人值守终端上后果很重，且无法靠内存去重防住。
    ///
    /// 设计取舍：
    /// - 只记录 id，容量有上限（默认 200 条，超出按插入顺序丢弃最旧的），文件体积可控；
    /// - 任何 IO/解析异常都内部消化（去重是「尽力而为」的保护，不能因为它影响任务执行本身）；
    /// - 写入走「临时文件 + 覆盖移动」，避免断电时留下半截 JSON（读侧也能容忍损坏文件）。
    /// </summary>
    public sealed class TaskCompletionStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly string _path;
        private readonly int _capacity;
        private readonly object _lock = new();

        /// <summary>按插入顺序保存，便于按容量裁剪最旧的记录</summary>
        private readonly List<string> _order = new();
        private readonly HashSet<string> _set = new(StringComparer.Ordinal);

        public TaskCompletionStore(string path, int capacity = 200)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            _capacity = Math.Max(1, capacity);
            Load();
        }

        public int Count
        {
            get { lock (_lock) { return _set.Count; } }
        }

        public bool IsCompleted(string taskId)
        {
            if (string.IsNullOrWhiteSpace(taskId)) return false;
            lock (_lock) { return _set.Contains(taskId); }
        }

        /// <summary>登记任务已执行（幂等：重复登记不产生重复记录，但会刷新写入）</summary>
        public void MarkCompleted(string taskId)
        {
            if (string.IsNullOrWhiteSpace(taskId)) return;

            lock (_lock)
            {
                if (_set.Add(taskId))
                {
                    _order.Add(taskId);
                    TrimLocked();
                }
                PersistLocked();
            }
        }

        private void TrimLocked()
        {
            while (_order.Count > _capacity)
            {
                var oldest = _order[0];
                _order.RemoveAt(0);
                _set.Remove(oldest);
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;

                var text = File.ReadAllText(_path);
                if (string.IsNullOrWhiteSpace(text)) return;

                var doc = JsonSerializer.Deserialize<CompletedFile>(text, JsonOptions);
                if (doc?.Ids == null) return;

                lock (_lock)
                {
                    foreach (var id in doc.Ids)
                    {
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        if (_set.Add(id)) _order.Add(id);
                    }
                    TrimLocked();
                }
            }
            catch
            {
                // 文件损坏/无权限：从空记录开始（宁可重复执行的风险提示由日志侧承担，
                // 也不能因为读不出历史记录而让插件起不来）
            }
        }

        private void PersistLocked()
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(new CompletedFile { Ids = new List<string>(_order) }, JsonOptions);

                // 先写临时文件再覆盖移动：避免断电留下半截文件导致下次启动读不出全部记录
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _path, overwrite: true);
            }
            catch
            {
                // 落盘失败不阻断执行：最坏情况是重启后这条任务的去重失效
            }
        }

        private sealed class CompletedFile
        {
            public List<string> Ids { get; set; } = new();
        }
    }
}
