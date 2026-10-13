using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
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
                await EnsureWebViewAsync();
                _webView.CoreWebView2.Navigate(_url);
                _logger?.Info($"WebView2 initialized and navigating to: {_url}");
            }
            catch (Exception ex)
            {
                _logger?.Error("Failed to initialize WebView2", ex);
                MessageBox.Show($"初始化浏览器失败：\n{ex.Message}\n\n请确保已安装 WebView2 运行时。", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _allowClose = true;
                this.Close();
            }
        }

        /// <summary>同 WebViewForm：固定 profile 优先，失败时换带进程后缀的独立 profile 重试；禁用 GPU 合成。</summary>
        private async System.Threading.Tasks.Task EnsureWebViewAsync()
        {
            var options = new CoreWebView2EnvironmentOptions("--disable-gpu");
            var fixedDir = System.IO.Path.Combine(AppContext.BaseDirectory, "WebView2UserData");
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, fixedDir, options);
                await _webView.EnsureCoreWebView2Async(env);
                return;
            }
            catch (Exception ex)
            {
                _logger?.Warning($"[Fullscreen] 固定 profile 初始化失败，改用独立 profile 重试：{ex.Message}");
            }

            var fallbackDir = System.IO.Path.Combine(AppContext.BaseDirectory, $"WebView2UserData-{Environment.ProcessId}");
            var fallbackEnv = await CoreWebView2Environment.CreateAsync(null, fallbackDir, options);
            await _webView.EnsureCoreWebView2Async(fallbackEnv);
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
