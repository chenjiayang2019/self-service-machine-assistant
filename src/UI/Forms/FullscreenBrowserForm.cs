using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using ThisDLL.Core.Security;
using ThisDLL.Core.Services;

namespace ThisDLL.UI.Forms
{
    public class FullscreenBrowserForm : Form
    {
        private readonly string _url;
        private readonly Logger _logger;
        private readonly ExitGuard _exitGuard;
        private WebView2 _webView;
        private bool _allowClose;

        public FullscreenBrowserForm(string url, Logger logger, ExitGuard exitGuard = null)
        {
            _url = url;
            _logger = logger;
            _exitGuard = exitGuard;
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            this.Text = "全屏访问";
            this.WindowState = FormWindowState.Maximized;
            this.FormBorderStyle = FormBorderStyle.None;
            this.BackColor = Color.Black;
            this.ShowInTaskbar = false;

            // 创建 WebView2 控件
            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

            this.Controls.Add(_webView);

            // 初始化 WebView2 并导航到指定 URL
            InitializeWebView();

            // ESC / 双击 / Alt+F4 均不再关闭窗口（退出防护），由 FormClosing 统一拦截

            // 窗口关闭时释放资源
            this.FormClosing += FullscreenBrowserForm_FormClosing;
            this.FormClosed += FullscreenBrowserForm_FormClosed;
        }

        private async void InitializeWebView()
        {
            try
            {
                await WebView2Helper.EnsureAsync(_webView, _logger, "Fullscreen", _url);
                _logger?.Info($"WebView2 initialized and navigating to: {_url}");
            }
            catch (Exception ex)
            {
                _logger?.Error("Failed to initialize WebView2", ex);
                MessageBox.Show($"初始化浏览器失败：\n{ex.Message}\n\n请确保已安装 WebView2 运行时，或在发布包内附带 WebView2Runtime 目录。", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _allowClose = true;
                this.Close();
            }
        }

        /// <summary>通知页面刷新（nginx 内容更新后由 NginxService 调用）</summary>
        public void Reload()
        {
            try
            {
                if (_webView?.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Reload();
                    _logger?.Info("[Fullscreen] 页面已刷新（nginx 内容更新）");
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("刷新全屏页面失败", ex);
            }
        }

        private void FullscreenBrowserForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            var authorized = _allowClose ||
                             (_exitGuard?.IsAuthorized ?? false) ||
                             e.CloseReason == CloseReason.WindowsShutDown ||
                             e.CloseReason == CloseReason.ApplicationExitCall;

            if (!authorized)
            {
                e.Cancel = true;
                _logger?.Warning($"[ExitGuard] 已拦截全屏窗口关闭请求（{e.CloseReason}）");
                return;
            }

            // 在窗口关闭前释放资源
            try
            {
                if (_webView?.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.Stop();
                    _webView.CoreWebView2.Navigate("about:blank");
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("Error stopping WebView2", ex);
            }
        }

        private void FullscreenBrowserForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            try
            {
                _webView?.Dispose();
                _logger?.Info("Fullscreen browser closed");
            }
            catch (Exception ex)
            {
                // 忽略释放时的异常
                _logger?.Error($"Error disposing WebView2: {ex.Message}");
            }
        }
    }
}
