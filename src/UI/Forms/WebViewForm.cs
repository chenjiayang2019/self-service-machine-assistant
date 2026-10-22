using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using ThisDLL.Core.Services;
using Size = System.Drawing.Size;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// WebView2 窗体宿主：以窗口形式展示 Web 管理控制台的指定页面（如设置页）。
    /// 使用固定的 UserDataFolder；初始化失败（profile 被占用/损坏）时换用
    /// 带进程后缀的独立 profile 重试一次，避免多实例共用默认 profile 导致渲染进程崩溃。
    /// 可选 maxSize：最大尺寸上限（同时约束初始尺寸、拖拽与最大化），防止设置窗口占满整屏。
    /// </summary>
    public class WebViewForm : Form
    {
        private readonly string _url;
        private readonly Logger _logger;
        private WebView2 _webView;

        public WebViewForm(string title, string url, Logger logger,
            Size? maxSize = null, int width = 0, int height = 0, int fillPercent = 100)
        {
            _url = url;
            _logger = logger;

            // 屏幕取「鼠标所在屏」而不是 PrimaryScreen：多屏现场里用户从副屏点开设置，
            // 窗口却按主屏尺寸/位置算，会跑到另一块屏去。
            var workArea = ResolveWorkAreaSize();

            // 可用上限 = 显式上限（settings 的 WindowMax* 或自适应结果）与工作区的较小者
            var capW = maxSize.HasValue && maxSize.Value.Width > 0
                ? Math.Min(maxSize.Value.Width, workArea.Width)
                : workArea.Width;
            var capH = maxSize.HasValue && maxSize.Value.Height > 0
                ? Math.Min(maxSize.Value.Height, workArea.Height)
                : workArea.Height;

            const double aspect = WindowLayoutLogic.DefaultAspect;
            var minSize = new Size(720, 480);

            // 目标尺寸非正 ⇒ 直接按工作区等比自适应；否则把目标值按比例收敛进上限内
            var size = (width > 0 && height > 0)
                ? WindowLayoutLogic.FitWithin(new Size(width, height), new Size(capW, capH), aspect, minSize, fillPercent)
                : WindowLayoutLogic.FitToWorkArea(new Size(capW, capH), aspect, minSize, fillPercent);

            Text = title;
            Width = size.Width;
            Height = size.Height;
            MinimumSize = new Size(Math.Min(minSize.Width, size.Width), Math.Min(minSize.Height, size.Height));
            // 拖拽/最大化都不得超过上限（MaximumSize 必须 ≥ MinimumSize）
            MaximumSize = new Size(
                Math.Max(capW, MinimumSize.Width),
                Math.Max(capH, MinimumSize.Height));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ShowInTaskbar = true;

            _logger?.Info($"[WebViewForm] '{title}' 尺寸：初始 {size.Width}×{size.Height}，最大 {MaximumSize.Width}×{MaximumSize.Height}，工作区 {workArea.Width}×{workArea.Height}");

            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };
            Controls.Add(_webView);

            Load += WebViewForm_Load;
            FormClosed += WebViewForm_FormClosed;
        }

        /// <summary>
        /// 取鼠标所在屏幕的工作区；取不到时回落主屏、再回落 1920×1080。
        /// 用鼠标位置而不是 PrimaryScreen：多屏现场里用户从哪块屏点开设置，窗口就该出现在哪块屏。
        /// </summary>
        private static Size ResolveWorkAreaSize()
        {
            try
            {
                var screen = Screen.FromPoint(Control.MousePosition) ?? Screen.PrimaryScreen;
                return screen?.WorkingArea.Size ?? new Size(1920, 1080);
            }
            catch
            {
                return new Size(1920, 1080);
            }
        }

        private async void WebViewForm_Load(object sender, EventArgs e)
        {
            try
            {
                await WebView2Helper.EnsureAsync(_webView, _logger, "WebViewForm", _url);
            }
            catch (Exception ex)
            {
                _logger?.Error("[WebViewForm] Failed to initialize WebView2", ex);
                MessageBox.Show($"初始化 WebView2 失败：\n{ex.Message}\n\n请确保已安装 WebView2 运行时，或在发布包内附带 WebView2Runtime 目录。",
                    "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        private void WebViewForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            try
            {
                _webView?.Dispose();
                _logger?.Info("[WebViewForm] Settings window closed");
            }
            catch (Exception ex)
            {
                _logger?.Error($"[WebViewForm] Error disposing WebView2: {ex.Message}");
            }
        }
    }
}
