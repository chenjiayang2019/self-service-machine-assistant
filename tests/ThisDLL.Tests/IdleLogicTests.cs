using ThisDLL.Core.Services;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 空闲判定规则的回归测试。
    ///
    /// 背景：现场出现「任务一直等待空闲（已空闲 0 分钟 &lt; 阈值 1）」永不执行。
    /// 根因是只靠 WinForms 键鼠消息统计空闲，而主界面是 WebView2（输入由子进程处理、
    /// 且 Chromium 会回放 WM_MOUSEMOVE），空闲时长永远归零。
    /// 现在以系统级 GetLastInputInfo 为主判据，并与「启动至今」「页面心跳」取最小。
    /// </summary>
    public class IdleLogicTests
    {
        [Fact]
        public void ResolveIdleSpan_取三个来源中的最小值()
        {
            var idle = IdleLogic.ResolveIdleSpan(
                sinceStart: TimeSpan.FromMinutes(30),
                systemIdle: TimeSpan.FromMinutes(2),
                sinceActivityPing: TimeSpan.FromMinutes(45));

            Assert.Equal(TimeSpan.FromMinutes(2), idle);
        }

        [Fact]
        public void ResolveIdleSpan_刚启动时不会因为系统空闲很久就立刻判定空闲()
        {
            // 机器已空闲 3 小时，但程序刚重启 30 秒：reboot/升级这类任务必须再等满阈值，
            // 否则「升级重启 → 立刻又执行待办 reboot」会形成重启循环。
            var idle = IdleLogic.ResolveIdleSpan(
                sinceStart: TimeSpan.FromSeconds(30),
                systemIdle: TimeSpan.FromHours(3),
                sinceActivityPing: null);

            Assert.Equal(TimeSpan.FromSeconds(30), idle);
        }

        [Fact]
        public void ResolveIdleSpan_页面心跳更近时以心跳为准()
        {
            // 触摸屏：人在页面上滑动，但没有任何键鼠输入 ⇒ 系统空闲时间会很大
            var idle = IdleLogic.ResolveIdleSpan(
                sinceStart: TimeSpan.FromHours(2),
                systemIdle: TimeSpan.FromMinutes(40),
                sinceActivityPing: TimeSpan.FromSeconds(15));

            Assert.Equal(TimeSpan.FromSeconds(15), idle);
        }

        [Fact]
        public void ResolveIdleSpan_系统空闲为空时退回启动至今()
        {
            // GetLastInputInfo 不可用（返回 null）时必须仍能正常工作
            var idle = IdleLogic.ResolveIdleSpan(
                sinceStart: TimeSpan.FromMinutes(7),
                systemIdle: null,
                sinceActivityPing: null);

            Assert.Equal(TimeSpan.FromMinutes(7), idle);
        }

        [Fact]
        public void ResolveIdleSpan_时钟回拨不产生负值()
        {
            var idle = IdleLogic.ResolveIdleSpan(
                sinceStart: TimeSpan.FromMinutes(-5),
                systemIdle: TimeSpan.FromMinutes(-1),
                sinceActivityPing: null);

            Assert.Equal(TimeSpan.Zero, idle);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(59, 0)]      // 59 秒 = 0 分钟（向下取整，不能提前判定空闲）
        [InlineData(60, 1)]
        [InlineData(179, 2)]
        [InlineData(180, 3)]
        public void ToMinutes_向下取整(int seconds, int expected)
        {
            Assert.Equal(expected, IdleLogic.ToMinutes(TimeSpan.FromSeconds(seconds)));
        }

        [Theory]
        [InlineData(59, 1, false)]   // 差一秒 → 继续等
        [InlineData(60, 1, true)]
        [InlineData(300, 5, true)]
        [InlineData(10, 5, false)]
        public void IsIdle_到达阈值才放行(int idleSeconds, int threshold, bool expected)
        {
            Assert.Equal(expected, IdleLogic.IsIdle(TimeSpan.FromSeconds(idleSeconds), threshold));
        }

        [Fact]
        public void IsIdle_阈值为零或负数表示无需等待()
        {
            Assert.True(IdleLogic.IsIdle(TimeSpan.Zero, 0));
            Assert.True(IdleLogic.IsIdle(TimeSpan.Zero, -5));
        }
    }
}
