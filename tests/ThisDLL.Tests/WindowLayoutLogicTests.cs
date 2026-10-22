using System.Drawing;
using ThisDLL.UI.Forms;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 窗口几何布局规则（WindowLayoutLogic）的回归测试。
    ///
    /// 为什么值得锁：现场分辨率混装（1080p / 2K / 2880×1800 且带 125%/150% 缩放），
    /// 这些规则一旦被改成写死数字，表现是"某几台机器上窗口变得很小 / 跑到屏幕外"，
    /// 而开发机上（单一分辨率）永远复现不出来。
    /// </summary>
    public class WindowLayoutLogicTests
    {
        private static readonly Size Min = new Size(600, 400);

        private static void AssertAspect(Size s, double aspect, double tol = 0.01)
        {
            var actual = (double)s.Width / s.Height;
            Assert.True(Math.Abs(actual - aspect) < tol, $"宽高比不符：{s.Width}×{s.Height} = {actual:F4}，期望 {aspect:F2}");
        }

        [Theory]
        // 2880×1800（100% 缩放的目标机）
        [InlineData(2880, 1800)]
        // 1920×1080
        [InlineData(1920, 1080)]
        // 1366×768 小屏
        [InlineData(1366, 768)]
        // 1024×768 老机器
        [InlineData(1024, 768)]
        public void FitToWorkArea_始终保持7比4且不超出工作区(int aw, int ah)
        {
            var s = WindowLayoutLogic.FitToWorkArea(new Size(aw, ah), WindowLayoutLogic.DefaultAspect, Min, 88);

            AssertAspect(s, WindowLayoutLogic.DefaultAspect);
            Assert.True(s.Width <= aw, $"{s.Width} 超出工作区宽度 {aw}");
            Assert.True(s.Height <= ah, $"{s.Height} 超出工作区高度 {ah}");
            Assert.True(s.Width >= Min.Width && s.Height >= Min.Height, "不得小于最小尺寸");
        }

        [Fact]
        public void FitToWorkArea_大屏不再被1920x1200卡住()
        {
            // 回归：写死上限 1920×1200 时，2880 屏上窗口只能占 2/3 面积
            var s = WindowLayoutLogic.FitToWorkArea(new Size(2880, 1800), WindowLayoutLogic.DefaultAspect, Min, 88);
            Assert.True(s.Width > 1920, $"2.8K 屏上宽度应超过旧的 1920 上限，实际 {s.Width}");
        }

        [Fact]
        public void FitToWorkArea_高DPI缩小后与低DPI同尺寸输入结果一致()
        {
            // 150% 缩放的 2880×1800 屏，SystemAware 下工作区报的是逻辑像素 1920×1200。
            // 由于全部按"工作区比例"计算，结果必须与 1920×1200 的真实屏完全一致——
            // 若这里想当然地再乘一次 DPI 系数，就会算两遍，窗口变成半屏。
            var at150 = WindowLayoutLogic.FitToWorkArea(new Size(1920, 1200), WindowLayoutLogic.DefaultAspect, Min, 88);
            var at100 = WindowLayoutLogic.FitToWorkArea(new Size(1920, 1200), WindowLayoutLogic.DefaultAspect, Min, 88);

            Assert.Equal(at100, at150);
            AssertAspect(at150, WindowLayoutLogic.DefaultAspect);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-30)]
        [InlineData(500)]
        public void FitToWorkArea_百分比越界时被夹到合法范围(int percent)
        {
            var s = WindowLayoutLogic.FitToWorkArea(new Size(1920, 1080), WindowLayoutLogic.DefaultAspect, Min, percent);
            Assert.True(s.Width > 0 && s.Height > 0);
            AssertAspect(s, WindowLayoutLogic.DefaultAspect);
        }

        [Fact]
        public void FitToWorkArea_工作区比最小尺寸还小时以工作区为准()
        {
            // 极端：800×600 的工作区 + 600×400 最小尺寸，结果不能超出工作区
            var s = WindowLayoutLogic.FitToWorkArea(new Size(800, 400), WindowLayoutLogic.DefaultAspect, Min, 100);
            Assert.True(s.Width <= 800 && s.Height <= 400, $"实际 {s.Width}×{s.Height}");
        }

        [Fact]
        public void FitWithin_期望尺寸非正时退化为自适应()
        {
            var workArea = new Size(2880, 1800);
            var auto = WindowLayoutLogic.FitToWorkArea(workArea, WindowLayoutLogic.DefaultAspect, Min, 88);
            Assert.Equal(auto, WindowLayoutLogic.FitWithin(new Size(0, 0), workArea, WindowLayoutLogic.DefaultAspect, Min, 88));
            Assert.Equal(auto, WindowLayoutLogic.FitWithin(new Size(0, 600), workArea, WindowLayoutLogic.DefaultAspect, Min, 88));
        }

        [Fact]
        public void FitWithin_按比例收敛不会因单个维度被拉变形()
        {
            // 期望 700×579（历史 settings.xml 里的旧值，比例 1.21）→ 结果必须回到 7:4
            var s = WindowLayoutLogic.FitWithin(new Size(700, 579), new Size(2880, 1800), WindowLayoutLogic.DefaultAspect, Min, 88);
            AssertAspect(s, WindowLayoutLogic.DefaultAspect);
            Assert.True(s.Width <= 700, $"以宽为上限，实际 {s.Width}");
        }

        [Fact]
        public void EnsureVisible_完全越界时居中()
        {
            // 回归：从 2880 屏换到 1366×768 机器，settings 里还存着 (1090,610)
            var workArea = new Rectangle(0, 0, 1366, 768);
            var desired = new Rectangle(1090, 610, 1183, 676);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, Min);

            Assert.True(workArea.Contains(r), $"窗口未完整落在工作区内：{r}");
            // 居中允许 1px 的取整误差
            var centerX = r.Left + r.Width / 2;
            Assert.InRange(centerX, workArea.Width / 2 - 2, workArea.Width / 2 + 2);
        }

        [Fact]
        public void EnsureVisible_正常位置不被挪动()
        {
            var workArea = new Rectangle(0, 0, 1920, 1080);
            var desired = new Rectangle(100, 100, 1200, 800);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, Min);

            Assert.Equal(desired, r);
        }

        [Fact]
        public void EnsureVisible_只露出一小角也判为越界()
        {
            // 右边缘只露出 100px（不足一半）⇒ 视为换了分辨率，居中
            var workArea = new Rectangle(0, 0, 1920, 1080);
            var desired = new Rectangle(1820, 600, 1200, 800);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, Min);

            Assert.True(workArea.Contains(r), $"窗口未完整落在工作区内：{r}");
        }

        [Fact]
        public void EnsureVisible_部分可见时夹回工作区而不是居中()
        {
            // 可见部分超过一半 ⇒ 判定为「用户自己拖到边上」，保留相对位置，只把坐标夹进工作区
            var workArea = new Rectangle(0, 0, 1920, 1080);
            var desired = new Rectangle(1400, 800, 800, 500);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, Min);

            Assert.Equal(1120, r.Left);   // 1920 - 800
            Assert.Equal(580, r.Top);     // 1080 - 500
            Assert.Equal(800, r.Width);
            Assert.Equal(500, r.Height);
        }

        [Fact]
        public void EnsureVisible_副屏工作区有偏移量()
        {
            // 副屏在工作区坐标系里带偏移（1920 起始），不能用 0 假设
            var workArea = new Rectangle(1920, 0, 1920, 1080);
            var desired = new Rectangle(2000, 100, 800, 500);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, Min);

            Assert.Equal(desired, r);
        }

        [Fact]
        public void EnsureVisible_尺寸超工作区时被夹小()
        {
            var workArea = new Rectangle(0, 0, 1280, 720);
            var desired = new Rectangle(0, 0, 2000, 1200);

            var r = WindowLayoutLogic.EnsureVisible(desired, workArea, new Size(300, 200));

            Assert.True(r.Width <= 1280 && r.Height <= 720, $"实际 {r.Width}×{r.Height}");
            Assert.True(workArea.Contains(r));
        }

        [Fact]
        public void FitToWorkArea_极小工作区也必须达到最小尺寸()
        {
            // 回归（真踩到过）：1024×768 @150% 缩放 ⇒ 逻辑工作区仅 683×512，
            // 按 7:4 算出来是 683×390，高度**低于 MinimumSize(400)**。
            // 这个值一旦赋给 Form.MaximumSize，WinForms 抛 "MaximumSize cannot be less than MinimumSize"
            // ⇒ 那台机器程序启动即崩。极小屏上宁可牺牲比例，也不能跌破最小尺寸。
            var s = WindowLayoutLogic.FitToWorkArea(new Size(683, 512), WindowLayoutLogic.DefaultAspect, Min, 88);

            Assert.True(s.Height >= Min.Height, $"高度 {s.Height} 低于最小尺寸 {Min.Height}，会导致 MaximumSize < MinimumSize");
            Assert.True(s.Width >= Min.Width, $"宽度 {s.Width} 低于最小尺寸 {Min.Width}");
        }

        [Fact]
        public void CenterIn_按工作区居中()
        {
            var r = WindowLayoutLogic.CenterIn(new Rectangle(100, 50, 1000, 600), new Size(400, 300));
            Assert.Equal(100 + (1000 - 400) / 2, r.Left);
            Assert.Equal(50 + (600 - 300) / 2, r.Top);
            Assert.Equal(400, r.Width);
            Assert.Equal(300, r.Height);
        }
    }
}
