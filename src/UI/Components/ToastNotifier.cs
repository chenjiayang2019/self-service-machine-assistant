using System.Drawing;
using System.Windows.Forms;
using ThisDLL.Core.Services;
// 项目根 GlobalUsings 已全局引入 OpenCvSharp，此处显式别名消除同名类型歧义
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Timer = System.Windows.Forms.Timer;

namespace ThisDLL.UI.Components
{
    /// <summary>
    /// 屏幕右下角轻提示（无边框 / 置顶 / 不抢焦点 / 不占任务栏）。
    /// - 后到的提示覆盖先到的，同一时刻只显示一条；
    /// - 由后台线程调用 <see cref="Notify"/> 时自动封送到 UI 线程；
    /// - 请在主线程先访问一次 <see cref="Control.Handle"/> 以创建句柄，确保后台线程能安全封送。
    /// </summary>
    public sealed class ToastNotifier : Form
    {
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private const int ToastWidth = 360;
        private const int ToastHeight = 78;
        private const int ScreenMargin = 16;

        private static readonly Color OkColor = Color.FromArgb(22, 163, 74);
        private static readonly Color ErrColor = Color.FromArgb(220, 38, 38);

        private readonly Logger _logger;
        private readonly Label _label;
        private readonly Timer _timer;

        public ToastNotifier(Logger logger, int autoHideMs = 6000)
        {
            _logger = logger;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = ErrColor;
            ClientSize = new Size(ToastWidth, ToastHeight);
            Padding = new Padding(14, 10, 14, 10);

            _label = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_label);

            _timer = new Timer { Interval = Math.Max(autoHideMs, 1000) };
            _timer.Tick += (s, e) => HideToast();
        }

        /// <summary>不抢焦点（自助机全屏场景下不打断用户操作）</summary>
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        /// <summary>线程安全地显示一条提示。ok=true 为恢复（绿色），false 为断开（红色）。</summary>
        public void Notify(string text, bool ok)
        {
            if (string.IsNullOrEmpty(text)) return;

            _logger?.Debug($"[Toast] Notify 调用（ok={ok}, IsHandleCreated={IsHandleCreated}, InvokeRequired={InvokeRequired}）");

            if (IsHandleCreated && InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() => ShowToast(text, ok)));
                }
                catch (Exception ex)
                {
                    _logger?.Debug($"[Toast] 提示封送失败（已忽略）：{ex.Message}");
                }
                return;
            }

            ShowToast(text, ok);
        }

        private void ShowToast(string text, bool ok)
        {
            try
            {
                _label.Text = text;
                BackColor = ok ? OkColor : ErrColor;

                var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(Point.Empty);
                Location = new Point(
                    area.Right - Width - ScreenMargin,
                    area.Bottom - Height - ScreenMargin);

                if (!Visible) Show();
                BringToFront();

                _logger?.Debug($"[Toast] 已显示（Visible={Visible}, Bounds={Bounds}）");

                _timer.Stop();
                _timer.Start();
            }
            catch (Exception ex)
            {
                _logger?.Debug($"[Toast] 显示提示失败（已忽略）：{ex.Message}");
            }
        }

        private void HideToast()
        {
            _timer.Stop();
            try { Hide(); } catch { /* 退出时忽略 */ }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Dispose();
                _label?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
