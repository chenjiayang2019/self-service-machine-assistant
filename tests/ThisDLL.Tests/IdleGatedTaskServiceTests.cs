using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ThisDLL.Plugin.Abstractions;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 任务服务共享骨架（IdleGatedTaskService）的回归测试。
    ///
    /// 背景：system（系统命令）与 nginx（前端包/配置/进程控制）两个插件的 TaskService
    /// 原本各写了一份几乎逐行相同的「检测循环 + 空闲门控」。复制两份必然漂移：
    /// 空闲刚达标要不要立即重跑一轮、等待日志的节流阈值、异常退避时长，
    /// 只要有一边漏改，就是现场难查的时序问题（任务不执行 / 日志刷屏）。
    /// 现在骨架收进基类，这里锁住它的行为。
    /// </summary>
    public class IdleGatedTaskServiceTests
    {
        [Fact]
        public async Task 循环_每轮重新读配置_首轮执行一次钩子()
        {
            var svc = new FakeService();
            using var cts = new CancellationTokenSource();

            var run = svc.RunAsync(cts.Token);
            await Task.Delay(120);
            cts.Cancel();
            await run;

            Assert.True(svc.ReloadCalls >= 1, $"应至少重新读一次配置，实际 {svc.ReloadCalls}");
            Assert.True(svc.CheckCalls >= 1, $"应至少检查一次任务，实际 {svc.CheckCalls}");
            Assert.Equal(1, svc.FirstLoopCalls);
        }

        [Fact]
        public async Task 循环_未启用时状态提示插件未启用_且不检查任务()
        {
            var svc = new FakeService { EnabledValue = false };
            using var cts = new CancellationTokenSource();

            var run = svc.RunAsync(cts.Token);
            await Task.Delay(120);
            cts.Cancel();
            await run;

            Assert.Equal(0, svc.CheckCalls);
            Assert.Contains(svc.States, s => s.StartsWith("idle|插件未启用|"));
        }

        [Fact]
        public async Task 循环_空闲刚达标时不等一个周期_立刻重跑一轮()
        {
            // 第一次检查返回 true（= 空闲刚达标），骨架应当马上再来一轮，而不是等 5 秒
            var svc = new FakeService();
            // 只第一次返回 true（= 空闲刚达标）；之后返回 false，走正常的 5 秒检测周期
            svc.CheckHandler = () => Task.FromResult(svc.CheckCalls == 1);

            using var cts = new CancellationTokenSource();
            var run = svc.RunAsync(cts.Token);
            await Task.Delay(300);
            cts.Cancel();
            await run;

            // 检测周期是 5 秒：300 毫秒内能跑到第 2 次检查，只能是因为「立刻重跑」而不是等周期
            Assert.True(svc.CheckCalls >= 2,
                $"「空闲刚达标」应立刻重跑（300ms 内应至少检查 2 次），实际 {svc.CheckCalls} 次");
        }

        [Fact]
        public async Task 循环_异常不会打断循环_会退避并记错误()
        {
            var svc = new FakeService();
            svc.CheckHandler = () => throw new InvalidOperationException("boom");
            svc.ErrorBackoffValue = 20;

            using var cts = new CancellationTokenSource();
            var run = svc.RunAsync(cts.Token);
            await Task.Delay(150);
            cts.Cancel();
            await run;

            Assert.True(svc.CheckCalls >= 1, "异常后仍应继续下一轮");
            Assert.Contains(svc.Logs, l => l.StartsWith("ERR:") && l.Contains("循环异常"));
            Assert.Contains(svc.States, s => s.Contains("循环异常：boom"));
        }

        [Fact]
        public async Task 门控_已空闲时直接放行执行()
        {
            var svc = new FakeService { Idle = true };

            var result = await svc.GateAsync("T-1", CancellationToken.None);

            Assert.Equal(IdleGateResult.Execute, result);
            Assert.DoesNotContain(svc.States, s => s.StartsWith("waiting|"));
        }

        [Fact]
        public async Task 门控_等到空闲后返回重跑_并刷新等待文案()
        {
            var svc = new FakeService { Idle = false };
            // 100 毫秒后变空闲
            _ = Task.Run(async () => { await Task.Delay(100); svc.Idle = true; });

            var result = await svc.GateAsync("T-2", CancellationToken.None);

            Assert.Equal(IdleGateResult.Rerun, result);
            Assert.Contains(svc.States, s => s.StartsWith("waiting|") && s.Contains("等待自助机空闲") && s.Contains("T-2"));
        }

        [Fact]
        public async Task 门控_等待被取消时返回取消()
        {
            var svc = new FakeService { Idle = false };
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(80);

            var result = await svc.GateAsync("T-3", cts.Token);

            Assert.Equal(IdleGateResult.Cancelled, result);
        }

        [Fact]
        public async Task 等待日志_同一任务五分钟内只记一条()
        {
            var svc = new FakeService { Idle = false };

            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(60);
                await svc.GateAsync("T-4", cts.Token);
            }
            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(60);
                await svc.GateAsync("T-4", cts.Token);
            }

            var waitingLogs = new List<string>();
            foreach (var l in svc.Logs)
            {
                if (l.Contains("等待空闲")) waitingLogs.Add(l);
            }
            Assert.Single(waitingLogs);
            Assert.Contains("阈值", waitingLogs[0]);
        }

        [Fact]
        public async Task 等待日志_换一个任务会再记一条()
        {
            var svc = new FakeService { Idle = false };

            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(60);
                await svc.GateAsync("T-5", cts.Token);
            }
            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(60);
                await svc.GateAsync("T-6", cts.Token);
            }

            Assert.Equal(2, svc.Logs.FindAll(l => l.Contains("等待空闲")).Count);
        }

        /// <summary>可观测的假实现：把基类的抽象成员都记录下来</summary>
        private sealed class FakeService : IdleGatedTaskService
        {
            public FakeService()
            {
                InitIdleGate(
                    isIdle: () => Idle,
                    elapsedMinutes: () => 3,
                    idleThresholdMinutes: () => 5,
                    setWaitingState: (taskId, message) => States.Add($"waiting|{message}|{taskId}"),
                    logInfo: message => Logs.Add(message));
            }

            public bool Idle { get; set; }
            public bool EnabledValue { get; set; } = true;
            public Func<Task<bool>> CheckHandler = () => Task.FromResult(false);
            public int ReloadCalls;
            public int CheckCalls;
            public int FirstLoopCalls;
            public int ErrorBackoffValue = 30;
            public readonly List<string> States = new List<string>();
            public readonly List<string> Logs = new List<string>();

            protected override int CheckIntervalSec => 5;
            protected override bool Enabled => EnabledValue;
            protected override string LogPrefix => "[Fake]";
            protected override void ReloadConfig() => ReloadCalls++;
            protected override Task<bool> CheckAndProcessAsync(CancellationToken token)
            {
                CheckCalls++;
                return CheckHandler();
            }
            protected override void SetState(string phase, string message = null, string taskId = null)
                => States.Add($"{phase}|{message}|{taskId}");
            protected override void LogInfo(string message) => Logs.Add(message);
            protected override void LogError(string message, Exception ex) => Logs.Add("ERR:" + message);
            protected override Task OnFirstLoopAsync(CancellationToken token)
            {
                FirstLoopCalls++;
                return Task.CompletedTask;
            }
            protected override int IdlePollMs => 30;
            protected override int ErrorBackoffMs => ErrorBackoffValue;

            public Task<IdleGateResult> GateAsync(string taskId, CancellationToken token)
                => GateOnIdleAsync(taskId, token);

            public Task RunAsync(CancellationToken token) => RunLoopAsync(token);
        }
    }
}
