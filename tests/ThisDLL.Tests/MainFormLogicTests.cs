using System.Drawing;
using ThisDLL.UI.Forms;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// MainForm 纯逻辑的回归测试。这些规则原先埋在 WinForms 窗体内，只能靠起界面肉眼看；
    /// 窗口上限那条尤其容易回归（2.8K 屏 + 高 DPI 下按物理像素取工作区，不是 1080p 逻辑尺寸）。
    /// </summary>
    public class MainFormLogicTests
    {
        [Theory]
        // 常规：配置上限 < 工作区 ⇒ 取配置值
        [InlineData(1920, 1200, 2880, 1800, 800, 600, 1920, 1200)]
        // 小屏：配置上限 > 工作区 ⇒ 被工作区截断
        [InlineData(1920, 1200, 1440, 900, 800, 600, 1440, 900)]
        // 配置比最小尺寸还小 ⇒ 抬到最小尺寸（WinForms 要求 MaximumSize ≥ MinimumSize）
        [InlineData(300, 200, 2880, 1800, 800, 600, 800, 600)]
        // 恰好等于工作区
        [InlineData(2880, 1800, 2880, 1800, 800, 600, 2880, 1800)]
        public void ResolveWindowMaxSize_规则(int cw, int ch, int aw, int ah, int mw, int mh, int ew, int eh)
        {
            var result = MainFormLogic.ResolveWindowMaxSize(cw, ch, new Size(aw, ah), new Size(mw, mh));
            Assert.NotNull(result);
            Assert.Equal(new Size(ew, eh), result.Value);
        }

        [Theory]
        [InlineData(0, 1200)]
        [InlineData(1920, 0)]
        [InlineData(-1, -1)]
        public void ResolveWindowMaxSize_任一非正数表示不限制(int cw, int ch)
        {
            Assert.Null(MainFormLogic.ResolveWindowMaxSize(cw, ch, new Size(1920, 1080), new Size(800, 600)));
        }

        [Theory]
        [InlineData("[2026-10-19 09:00:00] [Error] 炸了", "Error")]
        [InlineData("[Warning] 注意", "Warning")]
        [InlineData("[Info] 正常", "Info")]
        [InlineData("[Debug] 调试", "Debug")]
        [InlineData("没有级别标记", "Info")]
        [InlineData("", "Info")]
        public void ExtractLogLevel_分类(string line, string expected)
            => Assert.Equal(expected, MainFormLogic.ExtractLogLevel(line));

        [Fact]
        public void ExtractLogLevel_大小写敏感_与大写标记不匹配()
            => Assert.Equal("Info", MainFormLogic.ExtractLogLevel("[ERROR] 大写不算"));

        [Fact]
        public void GetLogColor_四级配色与兜底()
        {
            Assert.Equal(Color.FromArgb(255, 100, 100), MainFormLogic.GetLogColor("Error"));
            Assert.Equal(Color.FromArgb(255, 200, 100), MainFormLogic.GetLogColor("Warning"));
            Assert.Equal(Color.FromArgb(150, 150, 150), MainFormLogic.GetLogColor("Debug"));
            Assert.Equal(Color.FromArgb(200, 200, 200), MainFormLogic.GetLogColor("Whatever"));
        }

        [Fact]
        public void LogsEqual_比较规则()
        {
            var a = new List<string> { "x", "y" };
            Assert.True(MainFormLogic.LogsEqual(a, new List<string> { "x", "y" }));
            Assert.False(MainFormLogic.LogsEqual(a, new List<string> { "x" }));
            Assert.False(MainFormLogic.LogsEqual(a, new List<string> { "x", "z" }));
            Assert.True(MainFormLogic.LogsEqual(new List<string>(), new List<string>()));
        }
    }
}
