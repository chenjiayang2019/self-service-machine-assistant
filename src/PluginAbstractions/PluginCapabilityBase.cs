using System.Threading;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 插件「可选能力」的统一转发基类。
    ///
    /// 插件用 <c>ctx as IXxx</c> 探测宿主是否支持某项能力。宿主这边有两份上下文实现：
    /// 插件作用域上下文（AppPluginHost.ScopedContext）与主程序适配器（PluginContextAdapter）。
    /// 新增一个可选能力接口时，两边都得实现——**漏一边，能力探测就静默返回 null**，
    /// 表现为「功能像没生效，也没有任何报错」（危险动作倒计时窗就差点这么不弹出来）。
    ///
    /// 所以把能力转发集中到本基类：新增能力只在这里实现一次，两份上下文自动继承；
    /// 再由测试锁住「两份实现都实现了全部能力接口」，以后再加接口忘了实现会立刻失败。
    ///
    /// 注意：<b>不要</b>往 <see cref="IPluginContext"/> 上加方法——那是插件主契约，
    /// 方法表变化会让现场残留的旧插件 DLL 直接 TypeLoadException。
    /// </summary>
    public abstract class PluginCapabilityBase : IDangerousActionConfirmer
    {
        /// <summary>
        /// 危险动作的现场确认（关机 / 系统重启）。宿主未提供该能力时默认放行，
        /// 退化为直接执行，保证旧宿主 / 测试环境不崩。
        /// </summary>
        protected virtual bool ConfirmDangerousActionCore(
            string actionText,
            string detail,
            int countdownSec,
            CancellationToken token)
            => true;

        /// <summary>插件侧看到的确认入口：能力探测命中后走这里。</summary>
        public bool ConfirmDangerousAction(
            string actionText,
            string detail,
            int countdownSec,
            CancellationToken token)
            => ConfirmDangerousActionCore(actionText, detail, countdownSec, token);
    }
}
