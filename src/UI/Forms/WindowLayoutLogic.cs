using System.Drawing;
using Size = System.Drawing.Size;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// 窗口几何布局的**纯逻辑**：按固定宽高比在工作区内等比收敛、恢复位置时保证窗口可见。
    ///
    /// 为什么单独成类：
    /// 1. 现场分辨率不统一（1080p / 2K / 2880×1800 混装），且存在 125%/150% 缩放，
    ///    尺寸不能写死（历史上默认上限 1920×1200 在 2880 屏上只占 2/3 面积）；
    /// 2. 换分辨率/换机后，settings.xml 里存着的旧坐标可能把窗口整块丢到屏幕外
    ///    （点不到、看不见、拖不回来），现场只会报「程序打不开」；
    /// 3. 这些规则埋在 Form 里就只能靠"起界面肉眼点"，把它做成纯函数才能锁进单元测试。
    ///
    /// 约束：本类**不得**依赖 Screen / 控件 / 窗体，屏幕信息一律由调用方以参数传入。
    /// 单位说明：本类处理的都是**逻辑像素**（与 WinForms 的 Width/Height、Screen.WorkingArea 同单位）。
    /// 在 SystemAware 模式下，150% 缩放的 2880×1800 屏工作区会报 1920×1200，
    /// 因此「按工作区比例算尺寸」天然对 DPI 缩放免疫——不要在这里再乘 DPI 系数，否则会算两遍。
    /// </summary>
    public static class WindowLayoutLogic
    {
        /// <summary>默认宽高比（宽/高）：7:4 = 1.75，与设置窗口历史目标尺寸 2100×1200 一致</summary>
        public const double DefaultAspect = 7.0 / 4.0;

        /// <summary>自适应占工作区的百分比下限/上限（防止配置写 0 或 500 把窗口搞没/搞爆）</summary>
        public const int MinFillPercent = 30;
        public const int MaxFillPercent = 100;

        /// <summary>
        /// 在工作区内求「保持宽高比」的最大尺寸，再按 fillPercent 缩到工作区的若干百分比。
        /// 先扣比例再按宽高双向夹逼，保证结果既符合宽高比、又完整落在工作区内。
        /// </summary>
        public static Size FitToWorkArea(Size workArea, double aspect, Size minimum, int fillPercent)
        {
            if (aspect <= 0 || double.IsNaN(aspect) || double.IsInfinity(aspect)) aspect = DefaultAspect;

            var usableW = workArea.Width * ClampPercent(fillPercent) / 100.0;
            var usableH = workArea.Height * ClampPercent(fillPercent) / 100.0;

            // 以宽为准，高度按比例推；推出来超高就反过来以高为准
            var w = usableW;
            var h = w / aspect;
            if (h > usableH)
            {
                h = usableH;
                w = h * aspect;
            }

            return KeepAspect(w, aspect, minimum, workArea);
        }

        /// <summary>
        /// 把「期望尺寸」按宽高比收敛到工作区内：期望值作为上限，不会超过 FitToWorkArea 的结果。
        /// 期望尺寸非正（首次运行 / 旧配置缺字段）时直接返回自适应结果。
        /// </summary>
        public static Size FitWithin(Size target, Size workArea, double aspect, Size minimum, int fillPercent)
        {
            if (aspect <= 0 || double.IsNaN(aspect) || double.IsInfinity(aspect)) aspect = DefaultAspect;

            var cap = FitToWorkArea(workArea, aspect, minimum, fillPercent);
            if (target.Width <= 0 || target.Height <= 0) return cap;

            // 期望尺寸本身也按比例取一份「不破坏比例」的宽度：min(目标宽, 目标高×比例)
            var w = Math.Min((double)target.Width, target.Height * aspect);

            return KeepAspect(w, aspect, minimum, cap);
        }

        /// <summary>
        /// 以宽度为基准按比例求高度，并处理两个边界：
        /// 1. **最小尺寸优先按比例满足**：直接取 max(minWidth, minHeight×aspect) 作宽度，
        ///    否则为了让高度够 400 会把 700 压成 600，「7:4」变成「3:2」——
        ///    MinimumSize 是 WinForms 的硬约束，但没要求我们放弃宽高比；
        /// 2. 上限（工作区或已有上限）无论如何不能突破，极端小屏上宁可不满足最小尺寸也不能超出屏幕。
        /// </summary>
        private static Size KeepAspect(double width, double aspect, Size minimum, Size limit)
        {
            var needWidth = Math.Max(minimum.Width, minimum.Height * aspect);
            var w = Math.Max(width, needWidth);
            var h = w / aspect;

            if (w > limit.Width)
            {
                w = limit.Width;
                h = w / aspect;
            }
            if (h > limit.Height)
            {
                h = limit.Height;
                w = h * aspect;
            }

            // 极端小屏（如 1024×768 @150% ⇒ 工作区仅 683×512）：比例所需宽度 700 超出工作区，
            // 按比例算出 683×390 会**低于 MinimumSize(600×400)**。
            // 这个结果若直接赋给 Form.MaximumSize，WinForms 会抛异常（MaximumSize < MinimumSize）⇒ 启动即崩。
            // 因此此处宁可放弃宽高比也要守住最小尺寸：窗口高度略超时仍然可见，程序崩了才是真事故。
            if (h < minimum.Height)
            {
                h = minimum.Height;
                w = Math.Max(w, minimum.Width);
            }

            return new Size(Math.Max(1, (int)Math.Round(w)), Math.Max(1, (int)Math.Round(h)));
        }

        /// <summary>
        /// 恢复窗口位置：保证窗口至少「看得见、点得着」。
        ///
        /// 规则：
        /// 1. 尺寸先夹到工作区内（不小于最小尺寸）；
        /// 2. 若原位置与工作区的交集不足 minVisibleRatio（宽、高任一不达标），
        ///    视为换了分辨率/换了显示器，**居中显示**而不是硬套旧坐标；
        /// 3. 否则把坐标夹回工作区内，保证整窗可见。
        /// </summary>
        public static Rectangle EnsureVisible(Rectangle desired, Rectangle workArea, Size minimum, double minVisibleRatio = 0.5)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0) return desired;
            if (minVisibleRatio <= 0 || minVisibleRatio > 1) minVisibleRatio = 0.5;

            var size = ClampSize(desired.Size, minimum, workArea.Size);
            var candidate = new Rectangle(desired.Location, size);

            var inter = Rectangle.Intersect(candidate, workArea);
            var visibleEnough =
                inter.Width >= size.Width * minVisibleRatio &&
                inter.Height >= size.Height * minVisibleRatio;

            if (!visibleEnough)
            {
                return CenterIn(workArea, size);
            }

            // 整窗可见：把左上角夹进工作区
            var x = Math.Max(workArea.Left, Math.Min(candidate.X, workArea.Right - size.Width));
            var y = Math.Max(workArea.Top, Math.Min(candidate.Y, workArea.Bottom - size.Height));
            return new Rectangle(x, y, size.Width, size.Height);
        }

        /// <summary>在工作区内居中</summary>
        public static Rectangle CenterIn(Rectangle workArea, Size size)
        {
            var w = Math.Min(size.Width, workArea.Width);
            var h = Math.Min(size.Height, workArea.Height);
            return new Rectangle(
                workArea.Left + (workArea.Width - w) / 2,
                workArea.Top + (workArea.Height - h) / 2,
                w, h);
        }

        /// <summary>
        /// 尺寸夹逼：**先满足最小尺寸，再受工作区上限约束**。
        /// 顺序不能反——MinimumSize 是 WinForms 的硬约束，若最终小于它，窗口会自己弹回去、表现为"位置又跑了"。
        /// 极端情况（最小尺寸比工作区还大）只能以工作区为准，否则窗口必然超出屏幕。
        /// </summary>
        private static Size ClampSize(Size size, Size minimum, Size limit)
        {
            var w = Math.Max(minimum.Width, Math.Min(size.Width, limit.Width));
            var h = Math.Max(minimum.Height, Math.Min(size.Height, limit.Height));
            return new Size(Math.Max(w, 1), Math.Max(h, 1));
        }

        private static int ClampPercent(int percent)
        {
            if (percent < MinFillPercent) return MinFillPercent;
            if (percent > MaxFillPercent) return MaxFillPercent;
            return percent;
        }
    }
}
