using System.Threading;
using ThisDLL.Core.Services;

namespace ThisDLL.Core.Security
{
    /// <summary>
    /// 退出闸门：所有主动退出必须经管理员验证授权后，通过统一入口执行优雅退出。
    /// 未授权时，各入口（Alt+F4、[X]、托盘、按钮）一律被拦截。
    /// </summary>
    public sealed class ExitGuard
    {
        private readonly Logger _logger;
        private Action _shutdownAction;
        private int _authorized;

        public ExitGuard(Logger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>是否已通过管理员验证授权退出</summary>
        public bool IsAuthorized => Volatile.Read(ref _authorized) == 1;

        /// <summary>由 Program 注入的优雅退出动作（停服务、落盘日志后退出）</summary>
        public void SetShutdownAction(Action action)
        {
            _shutdownAction = action;
        }

        /// <summary>管理员验证通过后调用：标记授权并执行退出</summary>
        public void AuthorizeAndShutdown(string source)
        {
            Interlocked.Exchange(ref _authorized, 1);
            _logger.Info($"[ExitGuard] 已授权退出（触发源：{source}）");

            var action = _shutdownAction;
            if (action != null)
            {
                action();
            }
            else
            {
                _logger.Warning("[ExitGuard] 未设置退出动作，直接退出");
                Application.Exit();
            }
        }
    }
}