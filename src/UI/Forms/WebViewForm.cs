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
            Size? maxSize = null, int width = 2100, int height = 1200)
        {
            _url = url;
            _logger = logger;

            // 目标尺寸 2100×1200（约 7:4）；受「显式最大尺寸上限」（settings 的 WindowMax*）与屏幕工作区双重约束。
            var workArea = Screen.PrimaryScreen.WorkingArea;
            const double targetRatio = 2100.0 / 1200.0;

            // 尺寸上限：显式上限与工作区的较小者；未给上限时仅受工作区约束（保持原行为）
            var capW = maxSize.HasValue && maxSize.Value.Width > 0
                ? Math.Min(maxSize.Value.Width, workArea.Width)
                : workArea.Width;
            var capH = maxSize.HasValue && maxSize.Value.Height > 0
                ? Math.Min(maxSize.Value.Height, workArea.Height)
                : workArea.Height;

            // 初始尺寸：目标尺寸按 7:4 等比收敛到上限内
            var w = Math.Min(width, capW);
            var h = (int)Math.Round(w / targetRatio);
            if (h > capH)
            {
                h = capH;
                w = (int)Math.Round(h * targetRatio);
            }

            Text = title;
            Width = w;
            Height = h;
            MinimumSize = new Size(Math.Min(720, w), Math.Min(480, h));
            if (maxSize.HasValue)
            {
                // 拖拽/最大化都不得超过上限（MaximumSize 必须 ≥ MinimumSize）
                MaximumSize = new Size(
                    Math.Max(capW, MinimumSize.Width),
                    Math.Max(capH, MinimumSize.Height));
            }
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            ShowInTaskbar = true;

            _logger?.Info($"[WebViewForm] '{title}' 尺寸：初始 {w}×{h}，最大 " +
                          (maxSize.HasValue ? $"{MaximumSize.Width}×{MaximumSize.Height}" : "未限制"));

            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };
            Controls.Add(_webView);

            Load += WebViewForm_Load;
            FormClosed += WebViewForm_FormClosed;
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
