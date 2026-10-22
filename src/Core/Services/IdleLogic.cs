using System;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 空闲时长判定的**纯逻辑**（不碰 P/Invoke、时钟、消息循环，可单测）。
    ///
    /// 三个来源各有各的毛病，必须取**最保守**（最小）的那个：
    /// 1. <paramref name="systemIdle"/>：GetLastInputInfo 给出的会话级真实输入空闲时长。
    ///    这是主判据——它统计的是硬件输入，与「消息被哪个进程处理」无关；
    /// 2. <paramref name="sinceStart"/>：本进程启动至今。防止「机器空闲很久、程序刚重启」
    ///    就直接跑 reboot/shutdown 这类破坏性任务——刚启动至少也要等满阈值；
    /// 3. <paramref name="sinceActivityPing"/>：页面主动回报的触摸/滚动心跳（可选）。
    ///
    /// 历史教训：早期只靠 WinForms 的 IMessageFilter 统计键鼠消息，结果
    /// 「已空闲 0 分钟」永远不涨、任务永久卡在等待空闲。原因是主界面是 WebView2，
    /// 输入由 msedgewebview2.exe 子进程处理，宿主收不到；更糟的是 Chromium 为做 hover
    /// 效果会周期性回放 WM_MOUSEMOVE，鼠标一动不动也照样刷新「最后输入时间」。
    /// </summary>
    public static class IdleLogic
    {
        /// <summary>取三个来源里最小的空闲时长；负值按 0 处理（时钟回拨/异常时不能返回负数）</summary>
        public static TimeSpan ResolveIdleSpan(TimeSpan sinceStart, TimeSpan? systemIdle, TimeSpan? sinceActivityPing)
        {
            var idle = sinceStart;

            if (systemIdle.HasValue && systemIdle.Value < idle)
            {
                idle = systemIdle.Value;
            }

            if (sinceActivityPing.HasValue && sinceActivityPing.Value < idle)
            {
                idle = sinceActivityPing.Value;
            }

            return idle < TimeSpan.Zero ? TimeSpan.Zero : idle;
        }

        /// <summary>空闲时长 → 分钟数（向下取整：59 秒算 0 分钟，避免「差一秒就到阈值」时的误判）</summary>
        public static int ToMinutes(TimeSpan idle) => (int)Math.Floor(idle.TotalMinutes);

        /// <summary>是否已达到空闲阈值（阈值 ≤0 视为「不需要等待」）</summary>
        public static bool IsIdle(TimeSpan idle, int thresholdMinutes)
            => ToMinutes(idle) >= Math.Max(0, thresholdMinutes);
    }
}
