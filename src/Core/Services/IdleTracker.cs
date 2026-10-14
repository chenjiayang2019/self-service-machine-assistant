using System.Windows.Forms;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 空闲检测：通过全局消息过滤记录最后一次用户键鼠输入时间，供后台任务（如应用插件）
    /// 在「无人使用」时执行。在 MainForm 构造时通过 Application.AddMessageFilter 注册，
    /// 能力经 IPluginContext 暴露给插件，插件不直接依赖本类型。
    /// </summary>
    public sealed class IdleTracker : IMessageFilter
    {
        private DateTime _lastInput = DateTime.Now;
        private readonly object _lock = new();

        public DateTime LastInput
        {
            get { lock (_lock) { return _lastInput; } }
        }

        public bool IsIdle(int minutes)
        {
            var idleMinutes = (DateTime.Now - LastInput).TotalMinutes;
            return idleMinutes >= Math.Max(0, minutes);
        }

        public int IdleMinutesElapsed()
        {
            return (int)(DateTime.Now - LastInput).TotalMinutes;
        }

        public void Ping()
        {
            lock (_lock) { _lastInput = DateTime.Now; }
        }

        // 键盘 0x100~0x109，鼠标 0x200~0x20E 视为用户活动
        private static bool IsActivityMessage(int msg)
        {
            return (msg >= 0x100 && msg <= 0x109) || (msg >= 0x200 && msg <= 0x20E);
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (IsActivityMessage(m.Msg))
            {
                Ping();
            }
            return false; // 不拦截消息
        }
    }
}
