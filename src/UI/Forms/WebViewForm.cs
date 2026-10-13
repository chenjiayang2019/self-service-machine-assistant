using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using ThisDLL.Core.Services;
using Size = System.Drawing.Size;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// WebView2 窗体宿主：以窗口形式展示 Web 管理控制台的指定页面（如设置页）。
    /// 使用固定的 UserDataFolder；初始化失败（profile 被占用/损坏）时换用
    /// 带进程后缀的独立 profile 重试一次，避免多实例共用默认 profile 导致渲染进程崩溃。
    /// </summary>
    public class WebViewForm : Form
    {
        private readonly string _url;
        private readonly Logger _logger;
        private WebView2 _webView;

        public WebViewForm(string title, string url, Logger logger,
            int width = 2100, int height = 1200)
        {
            _url = url;
            _logger = logger;

            // 目标尺寸 2100x1200（约 7:4），超出屏幕工作区时按比例缩小适配
            var workArea = Screen.PrimaryScreen.WorkingArea;
            const double targetRatio = 2100.0 / 1200.0;

            var w = Math.Min(width, (int)(workArea.Width * 0.92));
            var h = (int)(w / targetRatio);
            if (h > (int)(workArea.Height * 0.92))
            {
                h = (int)(workArea.Height * 0.92);
                w = Math.Min(width, (int)(h * targetRatio));
            }

            Text = title;
            Width = w;
            Height = h;
            MinimumSize = new Size(720, 480);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            ShowInTaskbar = true;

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
                await EnsureWebViewAsync();
                _webView.CoreWebView2.Navigate(_url);
                _logger?.Info($"[WebViewForm] WebView2 initialized, navigating to: {_url}");
            }
            catch (Exception ex)
            {
                _logger?.Error("[WebViewForm] Failed to initialize WebView2", ex);
                MessageBox.Show($"初始化 WebView2 失败：\n{ex.Message}\n\n请确保已安装 WebView2 运行时。",
                    "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        /// <summary>
        /// 初始化 WebView2：先用固定 profile；失败（多为 profile 被其他实例占用或损坏）时，
        /// 换用带进程后缀的独立 profile 重试一次，两个 profile 互不锁竞争。
        /// 管理控制台无 WebGL/硬件解码需求，禁用 GPU 合成以规避 GPU 进程崩溃
        /// （部分机器上 msedgewebview2 GPU 子进程崩溃会连带 CrashSender 弹框）。
        /// </summary>
        private async System.Threading.Tasks.Task EnsureWebViewAsync()
        {
            var options = new CoreWebView2EnvironmentOptions("--disable-gpu");
            var fixedDir = Path.Combine(AppContext.BaseDirectory, "WebView2UserData");
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, fixedDir, options);
                await _webView.EnsureCoreWebView2Async(env);
                return;
            }
            catch (Exception ex)
            {
                _logger?.Warning($"[WebViewForm] 固定 profile 初始化失败，改用独立 profile 重试：{ex.Message}");
            }

            var fallbackDir = Path.Combine(AppContext.BaseDirectory, $"WebView2UserData-{Environment.ProcessId}");
            var fallbackEnv = await CoreWebView2Environment.CreateAsync(null, fallbackDir, options);
            await _webView.EnsureCoreWebView2Async(fallbackEnv);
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
