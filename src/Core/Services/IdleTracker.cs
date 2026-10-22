using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 空闲检测：判定「这台自助机多久没人碰了」，供后台任务（nginx 下发、系统命令）在无人时执行。
    ///
    /// **主判据是 GetLastInputInfo（会话级硬件输入）**，不是 WinForms 消息过滤器。
    /// 原因（真实现场故障）：
    /// - 主界面是 WebView2，键鼠输入由 msedgewebview2.exe 子进程处理，宿主进程的
    ///   IMessageFilter 收不到 ⇒ 逻辑本身就不完整；
    /// - 更致命的是 Chromium 为了 hover 效果会周期性回放 WM_MOUSEMOVE，鼠标静止不动
    ///   也会不停刷新「最后输入时间」⇒ 空闲分钟数永远停在 0，任务永久「等待空闲」。
    ///
    /// 消息过滤器仍保留，但**只在 GetLastInputInfo 不可用时**作为退路（极少数受限环境）。
    /// </summary>
    public sealed class IdleTracker : IMessageFilter
    {
        private readonly DateTime _startedAt = DateTime.Now;
        private DateTime _lastMessageInput = DateTime.Now;
        private DateTime? _lastActivityPing;
        private readonly object _lock = new();

        /// <summary>最后一次「本进程收到键鼠消息」的时间（仅作 GetLastInputInfo 不可用时的退路）</summary>
        public DateTime LastInput
        {
            get { lock (_lock) { return _lastMessageInput; } }
        }

        public bool IsIdle(int minutes) => IdleLogic.IsIdle(IdleSpan(), minutes);

        public int IdleMinutesElapsed() => IdleLogic.ToMinutes(IdleSpan());

        /// <summary>
        /// 当前空闲时长：取「系统真实空闲 / 启动至今 / 页面心跳至今」三者最小。
        /// 三个来源的取舍理由见 <see cref="IdleLogic"/>。
        /// </summary>
        public TimeSpan IdleSpan()
        {
            var sinceStart = DateTime.Now - _startedAt;

            var systemIdle = SystemIdleSpan();
            if (!systemIdle.HasValue)
            {
                // GetLastInputInfo 失效：退回本进程消息时间（旧行为，可能受 WebView2 回放影响）
                systemIdle = DateTime.Now - LastInput;
            }

            DateTime? ping;
            lock (_lock) { ping = _lastActivityPing; }
            var sincePing = ping.HasValue ? DateTime.Now - ping.Value : (TimeSpan?)null;

            return IdleLogic.ResolveIdleSpan(sinceStart, systemIdle, sincePing);
        }

        /// <summary>页面/插件主动上报的用户活动（触摸、滚动、点击）。</summary>
        public void Ping()
        {
            lock (_lock) { _lastActivityPing = DateTime.Now; }
        }

        /// <summary>
        /// 系统级最后输入时间（毫秒，NULL 表示 API 不可用）。
        /// TickCount 与 dwTime 都是 32 位毫秒计数、约 49.7 天回绕，
        /// 必须用 unchecked 的 uint 减法：直接 int 相减会在回绕点算出负数，空闲时长瞬间归零。
        /// </summary>
        public static TimeSpan? SystemIdleSpan()
        {
            try
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (!GetLastInputInfo(ref info)) return null;

                var elapsedMs = unchecked((uint)Environment.TickCount - info.dwTime);
                return TimeSpan.FromMilliseconds(elapsedMs);
            }
            catch
            {
                return null;
            }
        }

        // 键盘 0x100~0x109，鼠标 0x200~0x20E 视为用户活动（仅退路用）
        private static bool IsActivityMessage(int msg)
        {
            return (msg >= 0x100 && msg <= 0x109) || (msg >= 0x200 && msg <= 0x20E);
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (IsActivityMessage(m.Msg))
            {
                lock (_lock) { _lastMessageInput = DateTime.Now; }
            }
            return false; // 不拦截消息
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    }
}
