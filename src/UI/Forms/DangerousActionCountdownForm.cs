using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
// 项目根 GlobalUsings 已全局引入 OpenCvSharp，此处显式别名消除同名类型歧义
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Timer = System.Windows.Forms.Timer;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// 危险动作的倒计时确认窗（右下角 / 置顶 / 可取消）。
    ///
    /// 为什么需要它：关机与系统重启只在「无人使用」时执行，但"没人操作"不等于"现场没人"——
    /// 值守人员可能正站在机器旁边。原实现直接 `shutdown /t 15` 盲等，现场看到提示时已经来不及。
    ///
    /// **三条铁律（都是踩出来的，改之前先读完）**
    /// 1. **`AutoScaleMode = None`**：本窗体自己按工作区比例缩放（见 `_scale`），
    ///    WinForms 默认的 Font 自动缩放会**再缩放一遍子控件**，而字体 pt 是按 DPI 渲染的，
    ///    两套比例对不上 → 同一份代码在 96 DPI 上正常、在 150% DPI 上文字被裁一半。
    ///    现场截图里「任务行只剩上半截」就是这个原因。
    /// 2. **文字全部自绘**（`ContentBlock` + `TextRenderer`）：`Label` 会按 `PreferredHeight`
    ///    算行高再垂直居中，控件高度不足就上下裁切；高度够不够还取决于字体度量，跨 DPI 不可预测。
    ///    `TextRenderer.DrawText`（GDI，中文比 GDI+ 清晰）直接画在给定矩形里，行为只由我们决定。
    /// 3. **尺寸与宽度都从屏幕推导**：scale 来自工作区比例（0.85~2.2），窗口宽度由实测文字宽度决定，
    ///    不许写死像素——写死会导致 2880 屏占 14.6%、1080p 占 25%，现场观感差一倍。
    ///
    /// 单位说明：SystemAware 下 WorkingArea 是逻辑像素，字体用 pt 会随 DPI 放大，
    /// 而 `AutoScaleMode = None` 保证控件不被二次缩放，两边都按「逻辑像素」对齐。
    /// </summary>
    public sealed class DangerousActionCountdownForm : Form
    {
        // 基准（1920×1080 工作区）：最小宽 480、高 146（标题 + 任务信息 + 倒计时三行）
        private const int BaseMinWidth = 480;
        private const int BaseHeight = 146;

        private const int EdgeMargin = 24;

        private static readonly Color BgColor = Color.FromArgb(15, 23, 42);
        private static readonly Color AccentColor = Color.FromArgb(239, 68, 68);
        private static readonly Color TextColor = Color.FromArgb(241, 245, 249);
        private static readonly Color SubColor = Color.FromArgb(148, 163, 184);

        private readonly float _scale;
        private readonly Rectangle _workArea;
        private readonly Timer _timer;
        private readonly ContentBlock _content;
        private readonly Font _titleFont;
        private readonly Font _unitFont;
        private readonly Font _numFont;
        private readonly int _totalSeconds;
        private int _remaining;

        /// <summary>倒计时被现场用户取消</summary>
        public bool CancelledByUser { get; private set; }

        public DangerousActionCountdownForm(string actionText, string detail, int countdownSec)
        {
            _totalSeconds = Math.Max(1, countdownSec);
            _remaining = _totalSeconds;
            _workArea = ResolveWorkArea();
            _scale = ResolveScale();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = BgColor;
            KeyPreview = true;
            DoubleBuffered = true;
            // 见类注释 1：本窗体自己算缩放，绝不能再让 WinForms 按 DPI 缩一遍
            AutoScaleMode = AutoScaleMode.None;

            _titleFont = FontAt(13F, FontStyle.Bold);
            _unitFont = FontAt(9.5F, FontStyle.Regular);
            _numFont = FontAt(26F, FontStyle.Bold);
            var btnFont = FontAt(10.5F, FontStyle.Bold);

            var taskInfo = string.IsNullOrWhiteSpace(detail) ? "后台下发" : detail;
            var unitText = "秒后自动执行，可取消";

            // ---------- 先量字，再定窗口 ----------
            // 数字按「两位数」预留固定宽度：秒数从 30 掉到 9 时说明文字不该左右跳
            var numWidth = MeasureWidth("30", _numFont) + S(8);
            // 各文字块统一放宽 8% + 10px：TextRenderer 测量（GDI）与实际绘制之间会差几个像素，
            // 不留余量时长文案会被截（实测过）
            var titleWidth = (int)(MeasureWidth(actionText, _titleFont) * 1.08) + S(10);
            var taskWidth = (int)(MeasureWidth(taskInfo, _unitFont) * 1.08) + S(10);
            var unitWidth = (int)(MeasureWidth(unitText, _unitFont) * 1.08) + S(10);
            var countdownWidth = numWidth + S(10) + unitWidth;

            var textBlockWidth = Math.Max(titleWidth, Math.Max(taskWidth, countdownWidth));

            var leftPad = S(38);
            var gapUnitBtn = S(20);
            var btnWidth = S(96);
            var rightPad = S(22);

            var contentWidth = leftPad + textBlockWidth + gapUnitBtn + btnWidth + rightPad;
            var minWidth = S(BaseMinWidth);
            var maxWidth = (int)Math.Max(minWidth, _workArea.Width * 0.85);
            var winWidth = CountdownLayout.ResolveWindowWidth(contentWidth, minWidth, maxWidth);
            var winHeight = S(BaseHeight);

            ClientSize = new Size(winWidth, winHeight);

            using (var path = RoundedRect(new Rectangle(0, 0, winWidth, winHeight), S(12)))
            {
                Region = new Region(path);
            }

            var btnX = winWidth - rightPad - btnWidth;
            var contentWidthActual = Math.Max(S(120), btnX - gapUnitBtn - leftPad);

            // 左侧红色竖条：不贴上下边，视觉上更稳（贴边会被圆角切断，显得像做坏了）
            Controls.Add(new Panel
            {
                Bounds = new Rectangle(S(20), (winHeight - S(72)) / 2, Math.Max(3, S(3)), S(72)),
                BackColor = AccentColor
            });

            // 三行文字全部交给同一个自绘块：标题 / 任务信息 / 倒计时
            _content = new ContentBlock(S, _titleFont, _unitFont, _numFont)
            {
                Bounds = new Rectangle(leftPad, S(20), contentWidthActual, S(102)),
                BackColor = Color.Transparent
            };
            _content.Configure(actionText, taskInfo, unitText, _remaining.ToString(), numWidth);
            Controls.Add(_content);

            var cancelButton = new RoundedButton
            {
                Text = "取消",
                DialogResult = DialogResult.Cancel,
                BackColor = AccentColor,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = btnFont,
                Cursor = Cursors.Hand,
                Radius = S(8),
                Bounds = new Rectangle(btnX, (winHeight - S(38)) / 2, btnWidth, S(38))
            };
            cancelButton.FlatAppearance.BorderSize = 0;
            cancelButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 38, 38);
            cancelButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(185, 28, 28);
            cancelButton.Click += (s, e) => CancelledByUser = true;
            Controls.Add(cancelButton);

            // ESC = 取消（现场若接键盘，也应能一键中止）
            CancelButton = cancelButton;

            _timer = new Timer { Interval = 1000 };
            _timer.Tick += OnTick;

            Shown += (s, e) =>
            {
                PositionBottomRight();
                Activate();
                _timer.Start();
            };
        }

        /// <summary>
        /// 基准像素 → 当前屏幕像素
        /// </summary>
        private int S(int value) => Math.Max(1, (int)Math.Round(value * _scale));

        /// <summary>
        /// **字体绝不乘 scale**——这是本项目踩过的最后一个双重缩放坑：
        /// pt 是物理单位（1pt = 1/72 英寸），GDI/GDI+ 渲染时自动按当前 DPI 换算成像素，
        /// DPI 168 下 13pt 自然渲染成 30px；如果再乘 scale(1.75) 就变成 53px，
        /// 而行高只按 scale 给了 45px ⇒ 三行文字全部挤在一起（现场截图实锤）。
        /// 控件 Bounds 用物理像素坐标系所以必须乘 scale；字体 pt 已含 DPI，只此一处例外。
        /// </summary>
        private Font FontAt(float points, FontStyle style)
            => new Font("Microsoft YaHei UI", points, style);

        private static int MeasureWidth(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, new Size(10000, 1000), TextFormatFlags.NoPadding).Width;
        }

        private static Rectangle ResolveWorkArea()
        {
            try
            {
                var screen = Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen;
                return screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            }
            catch
            {
                return new Rectangle(0, 0, 1920, 1080);
            }
        }

        /// <summary>
        /// 读取屏幕 DPI 后交给 <see cref="CountdownLayout.ResolveScale"/> 计算。
        /// 规则本身在纯逻辑类里（可单测），这里只负责「取环境」这一件有副作用的事。
        /// </summary>
        private static float ResolveScale()
        {
            double? forced = null;
            try
            {
                var raw = Environment.GetEnvironmentVariable("SSM_COUNTDOWN_SCALE");
                if (double.TryParse(raw, out var f) && f > 0) forced = f;
            }
            catch
            {
                // 环境变量读取失败按自动缩放处理，不影响主流程
            }

            // 用屏幕 DPI（SystemAware 下 = 系统 DPI，物理像素坐标系），而非工作区比例——
            // Windows 的缩放百分比就是按 PPI 调的，跟着它走物理尺寸才与系统对话框一致
            float dpi;
            try
            {
                using var g = Graphics.FromHwnd(IntPtr.Zero);
                dpi = g.DpiX;
            }
            catch
            {
                dpi = 96F;
            }

            return CountdownLayout.ResolveScale(dpi, forced);
        }

        private void OnTick(object sender, EventArgs e)
        {
            _remaining--;
            if (_remaining <= 0)
            {
                _timer.Stop();
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            _content.SetSeconds(_remaining.ToString());
        }

        /// <summary>右下角停靠：取鼠标所在屏（多屏现场用副屏时不该弹到主屏去）</summary>
        private void PositionBottomRight()
        {
            Location = new Point(
                _workArea.Right - Width - S(EdgeMargin),
                _workArea.Bottom - Height - S(EdgeMargin));
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(2, radius) * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 停表失败可忽略：紧接着就会 Dispose，且此刻窗体已在释放路径上
                try { _timer?.Stop(); } catch { /* 释放阶段忽略 */ }
                _timer?.Dispose();
                _titleFont?.Dispose();
                _unitFont?.Dispose();
                _numFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// 三行文字的自绘块。
        ///
        /// 为什么不用 Label：Label 先按 `PreferredHeight` 算行高、再把单行文字垂直居中绘制，
        /// 控件高度不足时**上下会被裁掉**（现场截图：任务行只剩上半截、数字只剩一条弧）。
        /// 高度够不够还取决于字体度量，跨 DPI 完全不可预测。这里用 `TextRenderer.DrawText`
        /// 直接把文字画进指定矩形，垂直居中由 `TextFormatFlags.VerticalCenter` 负责，
        /// 矩形按文字实测高度给足，不再有裁切。
        /// </summary>
        private sealed class ContentBlock : Panel
        {
            private readonly Func<int, int> _s;
            private readonly Font _titleFont;
            private readonly Font _unitFont;
            private readonly Font _numFont;

            private string _title = "";
            private string _taskInfo = "";
            private string _unitText = "";
            private string _seconds = "0";
            private int _numWidth;

            public ContentBlock(Func<int, int> s, Font titleFont, Font unitFont, Font numFont)
            {
                _s = s;
                _titleFont = titleFont;
                _unitFont = unitFont;
                _numFont = numFont;

                BackColor = Color.Transparent;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                         | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            public void Configure(string title, string taskInfo, string unitText, string seconds, int numWidth)
            {
                _title = title ?? "";
                _taskInfo = taskInfo ?? "";
                _unitText = unitText ?? "";
                _seconds = seconds ?? "0";
                _numWidth = numWidth;
                Invalidate();
            }

            public void SetSeconds(string seconds)
            {
                if (string.Equals(_seconds, seconds, StringComparison.Ordinal)) return;
                _seconds = seconds ?? "0";
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e); // 透明背景：让父窗体底色透上来

                e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                const TextFormatFlags flags =
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.NoClipping;

                // 三行的垂直分区（基准像素，经 _s 换算）：
                //   0..26   标题      26..50  任务信息
                //   50..106 数字      64..92  倒计时说明（与数字同一水平带，靠右）
                TextRenderer.DrawText(e.Graphics, _title, _titleFont,
                    new Rectangle(0, _s(0), Width, _s(26)), TextColor, flags);

                TextRenderer.DrawText(e.Graphics, _taskInfo, _unitFont,
                    new Rectangle(0, _s(26), Width, _s(24)), SubColor, flags);

                TextRenderer.DrawText(e.Graphics, _seconds, _numFont,
                    new Rectangle(0, _s(50), _numWidth, _s(56)), TextColor, flags);

                TextRenderer.DrawText(e.Graphics, _unitText, _unitFont,
                    new Rectangle(_numWidth, _s(64), Math.Max(_s(60), Width - _numWidth), _s(28)), SubColor, flags);
            }
        }

        /// <summary>
        /// 圆角按钮：WinForms 原生 Button 只有直角，用 Region 裁圆角。
        /// 注意要在句柄创建与尺寸变化时都重算——只在构造里设一次，布局重排后圆角会丢。
        /// </summary>
        private sealed class RoundedButton : Button
        {
            private int _radius = 8;

            public int Radius
            {
                get => _radius;
                set { _radius = Math.Max(0, value); ApplyRegion(); }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                ApplyRegion();
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                ApplyRegion();
            }

            private void ApplyRegion()
            {
                if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
                if (_radius <= 0) return;

                using var path = RoundedRect(ClientRectangle, _radius);
                var old = Region;
                Region = new Region(path);
                old?.Dispose();
            }
        }
    }
}
