using System.Diagnostics;
using ThisDLL.Plugin.Abstractions;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 空闲等待组件（IdleWait）的回归测试。
    ///
    /// 背景：任务服务原本「每 30 秒拉一次任务 → 发现有待办但机器不空闲 → 等下一个周期」，
    /// 空闲达标后最多要再等 30 秒才执行，且等待期间每周期刷一条日志。
    /// 现在改为本地 2 秒轮询，达标立即返回，由外层立刻重跑一轮完整检查。
    /// </summary>
    public class IdleWaitTests
    {
        [Fact]
        public async Task WaitUntilAsync_条件已满足时立即返回且不空等一轮()
        {
            var sw = Stopwatch.StartNew();
            var result = await IdleWait.WaitUntilAsync(() => true, CancellationToken.None, 500);
            sw.Stop();

            Assert.True(result);
            Assert.True(sw.ElapsedMilliseconds < 300, $"已满足条件不该等待，实际耗时 {sw.ElapsedMilliseconds}ms");
        }

        [Fact]
        public async Task WaitUntilAsync_条件稍后满足时会一直等到满足()
        {
            var polls = 0;
            var result = await IdleWait.WaitUntilAsync(() => ++polls >= 3, CancellationToken.None, 200);

            Assert.True(result);
            Assert.True(polls >= 3, $"应至少轮询 3 次，实际 {polls}");
        }

        [Fact]
        public async Task WaitUntilAsync_取消时返回false而不是抛异常()
        {
            // 程序退出/插件停止时必须干净地结束本轮，不能把 OperationCanceledException 抛给调用方
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(150);

            var result = await IdleWait.WaitUntilAsync(() => false, cts.Token, 200);

            Assert.False(result);
        }

        [Fact]
        public async Task WaitUntilAsync_按节奏回调进度用于刷新展示文案()
        {
            var polls = 0;
            var progress = 0;

            var result = await IdleWait.WaitUntilAsync(
                () => ++polls >= 12,
                CancellationToken.None,
                pollMs: 200,
                onProgress: () => progress++,
                progressMs: 1000);

            Assert.True(result);
            Assert.True(progress >= 1, $"等待约 2.4 秒应至少回调一次进度，实际 {progress}");
        }

        [Fact]
        public async Task WaitUntilAsync_进度回调抛异常不得影响等待本身()
        {
            var polls = 0;

            var result = await IdleWait.WaitUntilAsync(
                () => ++polls >= 6,
                CancellationToken.None,
                pollMs: 200,
                onProgress: () => throw new InvalidOperationException("刷新状态失败"),
                progressMs: 200);

            Assert.True(result);
        }

        [Fact]
        public async Task WaitUntilAsync_条件为null时抛参数异常()
        {
            await Assert.ThrowsAsync<ArgumentNullException>(
                () => IdleWait.WaitUntilAsync(null, CancellationToken.None));
        }

        [Fact]
        public async Task WaitForIdleAsync_上下文为null时抛参数异常()
        {
            await Assert.ThrowsAsync<ArgumentNullException>(
                () => IdleWait.WaitForIdleAsync(null, 5, CancellationToken.None));
        }

        [Fact]
        public async Task WaitForIdleAsync_阈值非正表示无需等待()
        {
            // 阈值 ≤0 = 不需要空闲门控（与 IdleLogic.IsIdle 的语义一致）
            // 此时即使 ctx 不提供任何空闲信息也应立刻返回，不触碰 ctx 的方法
            Assert.True(await IdleWait.WaitForIdleAsync(new NullContext(), 0, CancellationToken.None));
            Assert.True(await IdleWait.WaitForIdleAsync(new NullContext(), -1, CancellationToken.None));
        }

        /// <summary>只用于「阈值 ≤0 不该访问上下文」这一条的最小桩</summary>
        private sealed class NullContext : IPluginContext
        {
            public IPluginLogger Logger => null;
            public string PluginDirectory => AppContext.BaseDirectory;
            public string DeviceId => "dev";
            public string ServerBaseUrl => "";
            public string AppBaseDirectory => AppContext.BaseDirectory;

            // 阈值非正时，这些方法一次都不该被调用
            public bool IsUserIdle(int minutes) => throw new InvalidOperationException("阈值非正时不应查询空闲状态");
            public int IdleMinutesElapsed() => throw new InvalidOperationException("阈值非正时不应查询空闲状态");

            public void PingUserActivity() { }
            public void ReloadKioskPage() { }
            public void RequestRestart(string reason) { }
            public string GetConfigJson() => "{}";
            public void SaveConfigJson(string json) { }
        }
    }
}
