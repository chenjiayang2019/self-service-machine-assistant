using ThisDLL.Core.Services;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Adapters
{
    /// <summary>
    /// 适配主程序 <see cref="Logger"/> 为插件日志接口（插件不感知主程序类型）。
    /// </summary>
    internal sealed class PluginLoggerAdapter : IPluginLogger
    {
        private readonly Logger _logger;

        public PluginLoggerAdapter(Logger logger) => _logger = logger;

        public void Info(string message) => _logger?.Info(message);
        public void Warning(string message) => _logger?.Warning(message);
        public void Error(string message) => _logger?.Error(message);
        public void Error(string message, Exception ex) => _logger?.Error(message, ex);
        public void Debug(string message) => _logger?.Debug(message);
    }

    /// <summary>
    /// 主程序向插件暴露的上下文：日志、设备标识、服务器地址、空闲判定、页面刷新与重启请求。
    /// 插件目录与私有配置读写由宿主（AppPluginHost 的 ScopedContext）在其作用域内补全。
    ///
    /// 位置说明：这两个适配器原先以私有嵌套类形式长在 MainForm 里，等于让表现层去实现插件契约
    /// （UI → PluginAbstractions 的反向依赖），且与 AppPluginHost.ScopedContext 形成两份实现。
    /// 现移到 Application/Adapters，由组合根（MainForm 构造时）注入两个回调，
    /// UI 只提供「刷新页面」「请求重启」这两件它真正知道怎么做的事。
    /// </summary>
    internal sealed class PluginContextAdapter : PluginCapabilityBase, IPluginContext
    {
        private readonly IdleTracker _idleTracker;
        private readonly ServerConfigService _serverConfigService;
        private readonly Action _reloadKioskPage;
        private readonly Action<string> _requestRestart;
        private readonly Func<string, string, int, System.Threading.CancellationToken, bool> _confirmDangerousAction;
        private readonly IPluginLogger _logger;

        public PluginContextAdapter(
            Logger logger,
            IdleTracker idleTracker,
            ServerConfigService serverConfigService,
            Action reloadKioskPage,
            Action<string> requestRestart,
            Func<string, string, int, System.Threading.CancellationToken, bool> confirmDangerousAction = null)
        {
            _logger = new PluginLoggerAdapter(logger);
            _idleTracker = idleTracker;
            _serverConfigService = serverConfigService;
            _reloadKioskPage = reloadKioskPage;
            _requestRestart = requestRestart;
            _confirmDangerousAction = confirmDangerousAction;
        }

        public IPluginLogger Logger => _logger;

        // 实际值由宿主作用域上下文覆盖为 plugins/apps/{id}
        public string PluginDirectory => AppContext.BaseDirectory;

        public string DeviceId => MachineId.Get();

        public string ServerBaseUrl => _serverConfigService?.ResolveBaseUrl() ?? "";

        public string AppBaseDirectory => AppContext.BaseDirectory;

        public bool IsUserIdle(int minutes) => _idleTracker.IsIdle(minutes);

        public int IdleMinutesElapsed() => _idleTracker.IdleMinutesElapsed();

        /// <summary>页面活动心跳：与键鼠消息共用同一个 IdleTracker，所有空闲门控自动跟着变</summary>
        public void PingUserActivity() => _idleTracker.Ping();

        public void ReloadKioskPage() => _reloadKioskPage?.Invoke();

        public void RequestRestart(string reason) => _requestRestart?.Invoke(reason);

        /// <summary>
        /// 危险动作的现场确认（关机 / 系统重启）：宿主弹右下角倒计时窗，同步等结果。
        /// 未注入回调时返回 true（退化为改造前的「直接执行」），保证旧宿主/测试环境不崩。
        /// </summary>
        protected override bool ConfirmDangerousActionCore(string actionText, string detail, int countdownSec, System.Threading.CancellationToken token)
        {
            if (_confirmDangerousAction == null) return true;
            return _confirmDangerousAction(actionText, detail, countdownSec, token);
        }

        // 插件私有配置由宿主作用域上下文提供（ScopedContext），此处不会被执行
        public string GetConfigJson() =>
            throw new NotSupportedException("插件私有配置由宿主作用域上下文提供");

        public void SaveConfigJson(string json) =>
            throw new NotSupportedException("插件私有配置由宿主作用域上下文提供");
    }
}
