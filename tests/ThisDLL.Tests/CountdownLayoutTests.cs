using ThisDLL.UI.Forms;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 倒计时确认窗的尺寸规则（CountdownLayout，v2：跟随 Windows 显示缩放）。
    ///
    /// v1 用「工作区宽 / 1920」算缩放，探针实测发现现场机器是 2880×1800 @ **175% 缩放**
    /// （DeviceDpi=168），v1 会得出 1.5——比 Windows 标准的 1.75 小 14%，
    /// 这就是用户反馈「比系统其他窗口小一圈」的量化原因。
    ///
    /// v2 改为 **DeviceDpi / 96**：Windows 的缩放百分比本来就是按屏幕 PPI 调好的，
    /// 跟着它走，弹窗物理尺寸（厘米）在任何机器上都与系统对话框一致。
    /// </summary>
    public class CountdownLayoutTests
    {
        [Theory]
        // 100% → 1.0
        [InlineData(96, 1.0f)]
        // 125%
        [InlineData(120, 1.25f)]
        // 150%
        [InlineData(144, 1.5f)]
        // 175%（现场实测：2880×1800 屏，DeviceDpi=168）
        [InlineData(168, 1.75f)]
        // 200%
        [InlineData(192, 2.0f)]
        // 250%：正好到上限
        [InlineData(240, 2.5f)]
        // 300%：被上限 2.5 封顶
        [InlineData(288, 2.5f)]
        public void ResolveScale_跟随Windows显示缩放(int dpi, float expected)
        {
            Assert.Equal(expected, CountdownLayout.ResolveScale(dpi), 3);
        }

        [Fact]
        public void ResolveScale_强制值优先于DPI()
        {
            // 现场排查入口：SSM_COUNTDOWN_SCALE 显式指定
            Assert.Equal(1.8f, CountdownLayout.ResolveScale(168, 1.8), 3);
            Assert.Equal(2.0f, CountdownLayout.ResolveScale(96, 2.0), 3);
        }

        [Theory]
        [InlineData(0.5, 1.0f)]   // 低于下限 → 抬到 1.0
        [InlineData(99, 2.5f)]    // 超过上限 → 封到 2.5
        [InlineData(-1, 1.5f)]    // 非正值视为未指定，回退按 DPI 算（144 → 1.5）
        public void ResolveScale_强制值越界时被夹住(double forced, float expected)
        {
            Assert.Equal(expected, CountdownLayout.ResolveScale(144, forced), 3);
        }

        [Fact]
        public void ResolveScale_DPI无效时回退1倍()
        {
            Assert.Equal(1f, CountdownLayout.ResolveScale(0), 3);
            Assert.Equal(1f, CountdownLayout.ResolveScale(-96), 3);
        }

        [Theory]
        [InlineData(600, 480, 1600, 600)]    // 内容比最小宽大、没到上限 → 用内容宽
        [InlineData(400, 480, 1600, 480)]    // 内容比最小宽小 → 抬到最小宽
        [InlineData(2000, 480, 1600, 1600)]  // 超过屏宽上限 → 封顶（文字才走省略号）
        [InlineData(600, 480, 400, 480)]     // maxWidth 比 minWidth 还小（异常输入）→ 以最小宽为准
        public void ResolveWindowWidth_夹逼规则(int content, int min, int max, int expected)
        {
            Assert.Equal(expected, CountdownLayout.ResolveWindowWidth(content, min, max));
        }
    }
}
