using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using ThisDLL.Core.Services;

namespace ThisDLL.UI.Forms
{
    public class FullscreenBrowserForm : Form
    {
        private readonly string _url;
        private readonly Logger _logger;
        private WebView2 _webView;

        public FullscreenBrowserForm(string url, Logger logger)
        {
            _url = url;
            _logger = logger;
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

            // 双击退出全屏
            this.DoubleClick += (s, e) => this.Close();

            // ESC 键退出全屏
            this.KeyPreview = true;
            this.KeyDown += FullscreenBrowserForm_KeyDown;

            // 窗口关闭时释放资源
            this.FormClosing += FullscreenBrowserForm_FormClosing;
            this.FormClosed += FullscreenBrowserForm_FormClosed;
        }

        private async void InitializeWebView()
        {
            try
            {
                await _webView.EnsureCoreWebView2Async(null);
                _webView.CoreWebView2.Navigate(_url);
                _logger?.Info($"WebView2 initialized and navigating to: {_url}");
            }
            catch (Exception ex)
            {
                _logger?.Error("Failed to initialize WebView2", ex);
                MessageBox.Show($"初始化浏览器失败：\n{ex.Message}\n\n请确保已安装 WebView2 运行时。", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                this.Close();
            }
        }

        private void FullscreenBrowserForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                this.Close();
            }
        }

        private void FullscreenBrowserForm_FormClosing(object sender, FormClosingEventArgs e)
        {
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
