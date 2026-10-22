using System.Reflection;
using System.Threading;
using ThisDLL.Adapters;
using ThisDLL.Infrastructure.Plugin;
using ThisDLL.Plugin.Abstractions;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 插件「可选能力」转发的回归测试。
    ///
    /// 背景：插件用 `ctx as IXxx` 探测宿主是否支持某项能力。宿主有两份上下文实现
    /// （AppPluginHost.ScopedContext 与 PluginContextAdapter），新增能力接口时两边都要实现。
    /// 漏一边的后果是**静默**的：探测返回 null，功能像没生效，日志里也没有任何报错
    /// （危险动作的倒计时确认窗就差点这么不弹出来）。
    ///
    /// 现在能力转发集中在 PluginCapabilityBase：新增能力只实现一次，两份上下文自动继承；
    /// 本测试再锁一遍——以后再加能力接口却忘了实现，测试立刻失败。
    /// </summary>
    public class PluginCapabilityForwardingTests
    {
        /// <summary>
        /// 契约程序集里**不是**「上下文能力接口」的类型：
        /// IPlugin/IPluginContext/IPluginLogger 是插件主契约（动了会 TypeLoadException），
        /// IPluginStatusProvider 是插件自己实现的采集 SPI（由宿主反向读取，不是上下文能力）。
        /// </summary>
        private static readonly Type[] NotCapabilityTypes =
        {
            typeof(IPlugin),
            typeof(IPluginContext),
            typeof(IPluginLogger),
            typeof(IPluginStatusProvider)
        };

        /// <summary>插件上下文上的可选能力接口（除主契约外，插件用 as 探测的那些）</summary>
        private static IEnumerable<Type> CapabilityInterfaces() =>
            typeof(IPluginContext).Assembly
                .GetExportedTypes()
                .Where(t => t.IsInterface && !NotCapabilityTypes.Contains(t))
                .OrderBy(t => t.Name);

        [Fact]
        public void 能力接口清单不为空_否则测试形同虚设()
        {
            // 防止以后有人把能力接口改名/挪走，测试却因为「一个都没找到」而永远通过
            Assert.NotEmpty(CapabilityInterfaces());
        }

        [Fact]
        public void 共享基类实现了全部能力接口()
        {
            foreach (var cap in CapabilityInterfaces())
            {
                Assert.True(cap.IsAssignableFrom(typeof(PluginCapabilityBase)),
                    $"PluginCapabilityBase 必须实现能力接口 {cap.Name}：两份上下文都靠它继承，漏了就等于漏了两边");
            }
        }

        [Fact]
        public void 两份上下文实现都实现了全部能力接口()
        {
            var adapter = typeof(PluginContextAdapter);
            var scoped = typeof(AppPluginHost).GetNestedType("ScopedContext", BindingFlags.NonPublic);
            Assert.NotNull(scoped);

            foreach (var cap in CapabilityInterfaces())
            {
                Assert.True(cap.IsAssignableFrom(adapter),
                    $"PluginContextAdapter 缺少能力接口 {cap.Name}：插件 ctx as 探测会拿到 null");
                Assert.True(cap.IsAssignableFrom(scoped),
                    $"AppPluginHost.ScopedContext 缺少能力接口 {cap.Name}：插件 ctx as 探测会拿到 null");
            }
        }

        [Fact]
        public void 适配器_注入的确认回调会被调用且结果透传()
        {
            string gotAction = null, gotDetail = null;
            int gotSeconds = 0;
            var adapter = new PluginContextAdapter(
                null,   // 日志适配器允许 null（内部已做 ?. 判空）
                null,
                null,
                null,
                null,
                (action, detail, sec, token) =>
                {
                    gotAction = action;
                    gotDetail = detail;
                    gotSeconds = sec;
                    return false; // 模拟「用户点了取消」
                });

            var confirmer = (IDangerousActionConfirmer)adapter;
            var ok = confirmer.ConfirmDangerousAction("系统重启", "任务 T1", 30, CancellationToken.None);

            Assert.False(ok);
            Assert.Equal("系统重启", gotAction);
            Assert.Equal("任务 T1", gotDetail);
            Assert.Equal(30, gotSeconds);
        }

        [Fact]
        public void 适配器_未注入确认回调时放行_退化为直接执行()
        {
            var adapter = new PluginContextAdapter(null, null, null, null, null);

            var confirmer = (IDangerousActionConfirmer)adapter;
            Assert.True(confirmer.ConfirmDangerousAction("关机", "d", 30, CancellationToken.None));
        }

        [Fact]
        public void 作用域上下文_必须把确认能力转发给底层上下文()
        {
            // 这正是「漏转发 ⇒ 倒计时窗不弹」的那个坑：插件拿到的是 ScopedContext，不是 Adapter
            var baseCtx = new FakeContextWithConfirmer(confirmResult: false);
            var scoped = CreateScopedContext(baseCtx);

            var confirmer = (IDangerousActionConfirmer)scoped;
            var ok = confirmer.ConfirmDangerousAction("系统重启", "任务 T2", 15, CancellationToken.None);

            Assert.False(ok);
            Assert.Equal("系统重启", baseCtx.LastConfirmAction);
            Assert.Equal("任务 T2", baseCtx.LastConfirmDetail);
            Assert.Equal(15, baseCtx.LastConfirmSeconds);
        }

        [Fact]
        public void 作用域上下文_底层不支持确认能力时放行_不退化崩溃()
        {
            var scoped = CreateScopedContext(new FakeContext());

            var confirmer = (IDangerousActionConfirmer)scoped;
            Assert.True(confirmer.ConfirmDangerousAction("关机", "d", 30, CancellationToken.None));
        }

        private static object CreateScopedContext(IPluginContext baseCtx)
        {
            var scopedType = typeof(AppPluginHost).GetNestedType("ScopedContext", BindingFlags.NonPublic);
            Assert.NotNull(scopedType);
            // 构造参数：宿主(null：本用例不碰宿主能力)、插件 id、插件目录、底层上下文
            return Activator.CreateInstance(
                scopedType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                args: new object[] { null, "test-plugin", "C:/plugins/apps/test-plugin", baseCtx },
                culture: null);
        }

        /// <summary>最小可用的底层上下文（不支持危险动作确认）</summary>
        private class FakeContext : IPluginContext
        {
            public IPluginLogger Logger => null;
            public string PluginDirectory => "C:/plugins/apps/test-plugin";
            public string DeviceId => "TEST-DEVICE";
            public string ServerBaseUrl => "http://127.0.0.1:8081";
            public string AppBaseDirectory => AppContext.BaseDirectory;
            public bool IsUserIdle(int minutes) => true;
            public int IdleMinutesElapsed() => 10;
            public void PingUserActivity() { }
            public void ReloadKioskPage() { }
            public void RequestRestart(string reason) { }
            public string GetConfigJson() => null;
            public void SaveConfigJson(string json) { }
        }

        /// <summary>支持危险动作确认的底层上下文</summary>
        private sealed class FakeContextWithConfirmer : FakeContext, IDangerousActionConfirmer
        {
            private readonly bool _confirmResult;

            public FakeContextWithConfirmer(bool confirmResult)
            {
                _confirmResult = confirmResult;
            }

            public string LastConfirmAction { get; private set; }
            public string LastConfirmDetail { get; private set; }
            public int LastConfirmSeconds { get; private set; }

            public bool ConfirmDangerousAction(string actionText, string detail, int countdownSec, CancellationToken token)
            {
                LastConfirmAction = actionText;
                LastConfirmDetail = detail;
                LastConfirmSeconds = countdownSec;
                return _confirmResult;
            }
        }
    }
}
