using ThisDLL.Plugin.Abstractions;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 任务完成记录的持久化与裁剪。
    ///
    /// 为什么必须测：这份记录是「reboot/shutdown 不重复执行」的唯一跨进程保障。
    /// 它出错的后果不是功能不好用，而是终端反复重启 —— 现场无法人力干预。
    /// </summary>
    public class TaskCompletionStoreTests : IDisposable
    {
        private readonly List<string> _files = new();

        private string NewPath()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tcs-{Guid.NewGuid():N}.json");
            _files.Add(path);
            return path;
        }

        [Fact]
        public void 标记后可查到()
        {
            var store = new TaskCompletionStore(NewPath());

            Assert.False(store.IsCompleted("task-1"));
            store.MarkCompleted("task-1");
            Assert.True(store.IsCompleted("task-1"));
            Assert.False(store.IsCompleted("task-2"));
        }

        /// <summary>核心用例：重启进程（新建实例）后仍要认得上一次已执行的任务</summary>
        [Fact]
        public void 新实例能从磁盘读回记录()
        {
            var path = NewPath();

            var first = new TaskCompletionStore(path);
            first.MarkCompleted("NGO-1");
            first.MarkCompleted("NGO-2");

            var second = new TaskCompletionStore(path);
            Assert.True(second.IsCompleted("NGO-1"));
            Assert.True(second.IsCompleted("NGO-2"));
            Assert.Equal(2, second.Count);
        }

        [Fact]
        public void 超容量时丢弃最旧记录()
        {
            var path = NewPath();
            var store = new TaskCompletionStore(path, capacity: 3);

            for (var i = 1; i <= 5; i++) store.MarkCompleted($"t{i}");

            Assert.Equal(3, store.Count);
            Assert.False(store.IsCompleted("t1"));
            Assert.False(store.IsCompleted("t2"));
            Assert.True(store.IsCompleted("t3"));
            Assert.True(store.IsCompleted("t5"));

            // 裁剪结果也要落盘
            var reloaded = new TaskCompletionStore(path, capacity: 3);
            Assert.Equal(3, reloaded.Count);
            Assert.False(reloaded.IsCompleted("t1"));
        }

        [Fact]
        public void 重复标记不产生重复记录()
        {
            var store = new TaskCompletionStore(NewPath());

            store.MarkCompleted("dup");
            store.MarkCompleted("dup");

            Assert.Equal(1, store.Count);
        }

        [Fact]
        public void 空任务id被忽略()
        {
            var store = new TaskCompletionStore(NewPath());

            store.MarkCompleted("");
            store.MarkCompleted(null);
            store.MarkCompleted("   ");

            Assert.Equal(0, store.Count);
            Assert.False(store.IsCompleted(null));
        }

        [Fact]
        public void 文件损坏时从空记录开始且不抛异常()
        {
            var path = NewPath();
            File.WriteAllText(path, "{ this is not json");

            var store = new TaskCompletionStore(path);

            Assert.Equal(0, store.Count);
            store.MarkCompleted("t1"); // 仍可正常工作
            Assert.True(store.IsCompleted("t1"));
        }

        [Fact]
        public void 文件不存在时从空记录开始()
        {
            var path = Path.Combine(Path.GetTempPath(), $"tcs-missing-{Guid.NewGuid():N}.json");
            var store = new TaskCompletionStore(path);

            Assert.Equal(0, store.Count);
        }

        public void Dispose()
        {
            foreach (var f in _files)
            {
                try { if (File.Exists(f)) File.Delete(f); } catch { /* 清理失败不影响测试结论 */ }
                try { if (File.Exists(f + ".tmp")) File.Delete(f + ".tmp"); } catch { }
            }
        }
    }
}
