using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using ThisDLL.Core.Security;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Infrastructure.Http;
using ThisDLL.Infrastructure.Plugin;
using ThisDLL.Plugin.Abstractions;
using ThisDLL.UI.Components;
using Point = System.Drawing.Point;

namespace ThisDLL.UI.Forms
{
    public partial class MainForm : Form
    {
        public Settings Settings { get; }
        public Logger Logger { get; }
        public HttpServer HttpServer { get; }
        public TrayIconManager TrayIconManager { get; }

        private readonly ExitGuard _exitGuard;
        private WebViewForm _settingsWebViewForm;
        private readonly IdleTracker _idleTracker = new();
        private readonly AppPluginHost _pluginHost;
        private FullscreenBrowserForm _fullscreenForm;

        private RichTextBox logTextBox;
        private System.Windows.Forms.Timer logRefreshTimer;
        private const int MaxLogLines = 50;

        public MainForm(Settings settings, Logger logger, HttpServer httpServer, TrayIconManager trayIconManager,
            ServerConfigService serverConfigService, ExitGuard exitGuard = null, AppPluginHost pluginHost = null)
        {
            Settings = settings;
            Logger = logger;
            HttpServer = httpServer;
            TrayIconManager = trayIconManager;
            _exitGuard = exitGuard;
            _pluginHost = pluginHost;

            InitializeComponent();
            Settings.Load();
            ApplyWindowMaxSize();
            LoadWindowPosition();
            InitializeLogRefresh();

            // 启动 HTTP 服务器，捕获异常防止程序崩溃
            try
            {
                HttpServer.Start();
                // 升级后自检：若以 --post-upgrade-verify 启动，写自检通过标记并上报
                UpgradeService.CompletePostUpgradeVerify(Settings, logger);
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start HTTP server", ex);
                MessageBox.Show(
                    $"HTTP 服务器启动失败：{ex.Message}\n\n部分功能可能无法使用。",
                    "启动警告",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }

            // 注册空闲检测（插件后台任务等待「无人使用」时执行）
            Application.AddMessageFilter(_idleTracker);

            // 通用应用插件：注入上下文后启动（放后台线程，避免插件初始化阻塞 UI）
            try
            {
                if (_pluginHost != null)
                {
                    var pluginContext = new KioskPluginContext(this, _idleTracker, serverConfigService);
                    Task.Run(() =>
                    {
                        try
                        {
                            _pluginHost.StartAll(pluginContext);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("启动应用插件失败", ex);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Error("初始化应用插件失败", ex);
            }

            // 开机自动全屏访问（优先级高于打开浏览器）
            if (Settings.IsKioskMode && !string.IsNullOrWhiteSpace(Settings.KioskAddress))
            {
                // 延迟一点确保窗口初始化完成，使用 async/await 替代 ContinueWith 以正确捕获异常
                _ = AutoOpenFullscreenAsync();
            }
            else if (Settings.AutoOpenBrowser)
            {
                try
                {
                    var url = $"http://localhost:{Settings.HttpPort}/";
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to open browser", ex);
                }
            }

            Logger.Info("Application started");
        }

        private void InitializeComponent()
        {
            this.Text = "自助机助手";
            this.Width = 800;
            this.Height = 500;
            this.MinimumSize = new System.Drawing.Size(600, 400);
            this.BackColor = Color.FromArgb(245, 247, 250);
            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.MinimizeBox = true;
            this.MaximizeBox = true;
            this.ShowInTaskbar = true;
            this.StartPosition = FormStartPosition.CenterScreen;

            var mainPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(10),
                BackColor = Color.Transparent
            };

            var buttonPanel = CreateButtonPanel();
            var logGroup = CreateGroupBox("日志", CreateLogPanel());

            mainPanel.Controls.Add(buttonPanel, 0, 0);
            mainPanel.Controls.Add(logGroup, 0, 1);

            mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 65F));
            mainPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            this.Controls.Add(mainPanel);

            this.FormClosing += MainForm_FormClosing;
        }

        private Panel CreateButtonPanel()
        {
            var panel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(5),
                BackColor = Color.White
            };

            // 全屏访问按钮 - 放在第一个位置
            var fullscreenButton = CreateButton("全屏访问", Color.FromArgb(40, 167, 69));
            fullscreenButton.Click += FullscreenButton_Click;

            // 设置按钮：使用 WebView 窗体展示 Web 管理控制台的设置页
            var settingsButton = CreateButton("设置", Color.FromArgb(0, 123, 255));
            settingsButton.Click += SettingsButton_Click;

            // 退出按钮：经 ExitGuard 统一授权后优雅退出
            var exitButton = CreateButton("退出", Color.FromArgb(220, 53, 69));
            exitButton.Click += ExitButton_Click;

            var buttonLayout = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };

            buttonLayout.Controls.Add(fullscreenButton);
            buttonLayout.Controls.Add(new Control { Width = 10 });
            buttonLayout.Controls.Add(settingsButton);
            buttonLayout.Controls.Add(new Control { Width = 10 });
            buttonLayout.Controls.Add(exitButton);

            panel.Controls.Add(buttonLayout);
            return panel;
        }

        private Button CreateButton(string text, Color backColor)
        {
            return new Button
            {
                Text = text,
                BackColor = backColor,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9F),
                Padding = new Padding(12, 5, 12, 5),
                Cursor = Cursors.Hand,
                AutoSize = true
            };
        }

        private GroupBox CreateGroupBox(string title, Control content)
        {
            var group = new GroupBox
            {
                Text = title,
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                BackColor = Color.White,
                ForeColor = Color.FromArgb(50, 50, 50)
            };
            group.Controls.Add(content);
            return group;
        }

        private Panel CreateLogPanel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(3) };
            logTextBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                Font = new Font("Consolas", 9F),
                BackColor = Color.FromArgb(30, 30, 30),
                ForeColor = Color.FromArgb(200, 200, 200),
                BorderStyle = BorderStyle.FixedSingle,
                ScrollBars = RichTextBoxScrollBars.Vertical
            };
            panel.Controls.Add(logTextBox);
            return panel;
        }

        private int _lastLogCount;
        private List<string> _lastLogs = new List<string>();

        private void InitializeLogRefresh()
        {
            logRefreshTimer = new System.Windows.Forms.Timer
            {
                Interval = 500
            };
            logRefreshTimer.Tick += LogRefreshTimer_Tick;
            logRefreshTimer.Start();
        }

        private void LogRefreshTimer_Tick(object sender, EventArgs e)
        {
            RefreshLogs();
        }

        private void RefreshLogs()
        {
            try
            {
                var logs = Logger.GetRecentLogs(MaxLogLines);
                if (logs.Count == 0)
                {
                    if (logTextBox.Text != "暂无日志")
                    {
                        logTextBox.Text = "暂无日志";
                    }
                    return;
                }

                if (logs.Count == _lastLogCount && LogsEqual(logs, _lastLogs))
                {
                    return;
                }

                _lastLogCount = logs.Count;
                _lastLogs = new List<string>(logs);

                logTextBox.SuspendLayout();
                try
                {
                    logTextBox.Clear();
                    
                    foreach (var log in logs)
                    {
                        var level = ExtractLogLevel(log);
                        var color = GetLogColor(level);
                        
                        logTextBox.SelectionStart = logTextBox.TextLength;
                        logTextBox.SelectionLength = 0;
                        logTextBox.SelectionColor = color;
                        logTextBox.AppendText(log + Environment.NewLine);
                    }
                    
                    logTextBox.SelectionStart = logTextBox.TextLength;
                    logTextBox.ScrollToCaret();
                }
                finally
                {
                    logTextBox.ResumeLayout();
                }
            }
            catch (Exception ex)
            {
                if (!logTextBox.Text.Contains("日志加载失败"))
                {
                    logTextBox.Text = $"日志加载失败: {ex.Message}";
                }
            }
        }

        private bool LogsEqual(List<string> logs1, List<string> logs2)
        {
            if (logs1.Count != logs2.Count) return false;
            for (int i = 0; i < logs1.Count; i++)
            {
                if (logs1[i] != logs2[i]) return false;
            }
            return true;
        }

        private static string ExtractLogLevel(string log)
        {
            var levels = new[] { "[Error]", "[Warning]", "[Info]", "[Debug]" };
            foreach (var level in levels)
            {
                if (log.Contains(level))
                {
                    return level.Trim('[', ']');
                }
            }
            return "Info";
        }

        private static Color GetLogColor(string level)
        {
            return level switch
            {
                "Error" => Color.FromArgb(255, 100, 100),
                "Warning" => Color.FromArgb(255, 200, 100),
                "Debug" => Color.FromArgb(150, 150, 150),
                _ => Color.FromArgb(200, 200, 200)
            };
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            switch (e.CloseReason)
            {
                case CloseReason.UserClosing:
                    // [X] / Alt+F4：仅最小化到托盘，不允许退出
                    e.Cancel = true;
                    this.Hide();
                    return;

                case CloseReason.WindowsShutDown:
                    // 系统关机：允许优雅退出，不拦截
                    Logger.Info($"[ExitGuard] 系统关机，允许退出（{e.CloseReason}）");
                    CleanupForExit();
                    return;

                case CloseReason.TaskManagerClosing:
                    // 任务管理器结束进程：尽力拦截并审计
                    e.Cancel = true;
                    Logger.Warning("[ExitGuard] 检测到任务管理器结束进程请求，已拦截");
                    return;

                case CloseReason.ApplicationExitCall:
                    if (_exitGuard == null || _exitGuard.IsAuthorized)
                    {
                        CleanupForExit();
                        return;
                    }
                    e.Cancel = true;
                    Logger.Warning("[ExitGuard] 未授权的 Application.Exit 调用已被拦截");
                    return;

                default:
                    if (_exitGuard == null || _exitGuard.IsAuthorized)
                    {
                        CleanupForExit();
                        return;
                    }
                    e.Cancel = true;
                    this.Hide();
                    return;
            }
        }

        private void CleanupForExit()
        {
            logRefreshTimer?.Stop();
            logRefreshTimer?.Dispose();
            SaveWindowPosition();
        }

        /// <summary>
        /// 插件请求重启自助机程序：用 cmd 延时 3 秒以分离方式拉起新实例（确保旧进程先释放端口），
        /// 随后走授权退出通道退出当前进程（复用远程升级已验证的退出范式）。
        /// </summary>
        internal void RequestSystemRestart(string reason)
        {
            Logger.Info($"[SystemPlugin] 收到重启程序请求（{reason}），将延时拉起新实例并退出当前进程");

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                Logger.Warning("[SystemPlugin] 无法获取当前进程路径，取消重启程序");
                throw new InvalidOperationException("无法获取当前进程路径");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 3 /nobreak >nul & start \"\" \"{exe}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(startInfo);

            if (_exitGuard != null)
            {
                _exitGuard.AuthorizeAndShutdown("system-plugin-restart");
            }
            else
            {
                Application.Exit();
            }
        }

        private void LoadWindowPosition()
        {
            if (Settings.WindowWidth > 0 && Settings.WindowHeight > 0)
            {
                // 收敛到最大尺寸上限内（旧 settings.xml 里可能存着超过上限的历史尺寸）
                var maxW = MaximumSize.Width > 0 ? MaximumSize.Width : int.MaxValue;
                var maxH = MaximumSize.Height > 0 ? MaximumSize.Height : int.MaxValue;
                Width = Math.Min(Settings.WindowWidth, maxW);
                Height = Math.Min(Settings.WindowHeight, maxH);
                Left = Settings.WindowX;
                Top = Settings.WindowY;
            }
        }

        /// <summary>
        /// 应用首页窗口的最大尺寸上限（Settings.WindowMaxWidth/Height）：
        /// 同时约束「打开尺寸」「手动拖拽」「最大化」三种扩到全屏的路径。
        /// </summary>
        private void ApplyWindowMaxSize()
        {
            var max = TryResolveWindowMaxSize();
            if (!max.HasValue)
            {
                Logger.Info("[MainForm] 未设置窗口最大尺寸上限（WindowMaxWidth/Height ≤ 0），首页窗口不限制");
                return;
            }

            MaximumSize = max.Value;
            if (Width > max.Value.Width) Width = max.Value.Width;
            if (Height > max.Value.Height) Height = max.Value.Height;
            Logger.Info($"[MainForm] 首页窗口最大尺寸上限已应用：{max.Value.Width}×{max.Value.Height}（settings.WindowMax={Settings.WindowMaxWidth}×{Settings.WindowMaxHeight}）");
        }

        /// <summary>
        /// 解析窗口最大尺寸上限：Settings.WindowMaxWidth/Height 任一 ≤0 表示不限制（返回 null）；
        /// 否则取上限与所在屏幕工作区的较小者，且不小于窗口最小尺寸（MaximumSize 必须 ≥ MinimumSize）。
        /// </summary>
        private System.Drawing.Size? TryResolveWindowMaxSize()
        {
            var w = Settings.WindowMaxWidth;
            var h = Settings.WindowMaxHeight;
            if (w <= 0 || h <= 0) return null;

            var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, w, h);
            w = Math.Min(w, workArea.Width);
            h = Math.Min(h, workArea.Height);

            w = Math.Max(w, MinimumSize.Width);
            h = Math.Max(h, MinimumSize.Height);
            return new System.Drawing.Size(w, h);
        }

        private void SaveWindowPosition()
        {
            if (WindowState == FormWindowState.Normal)
            {
                Settings.WindowWidth = Width;
                Settings.WindowHeight = Height;
                Settings.WindowX = Left;
                Settings.WindowY = Top;
                Settings.Save();
            }
        }

        private void FullscreenButton_Click(object sender, EventArgs e)
        {
            // 校验全屏地址是否填写
            var kioskAddress = Settings.KioskAddress?.Trim();
            if (string.IsNullOrEmpty(kioskAddress))
            {
                MessageBox.Show("请先设置全屏地址。\n\n路径：设置 → 全屏地址", "地址未设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 校验地址是否合法
            if (!IsValidUrl(kioskAddress))
            {
                MessageBox.Show($"全屏地址格式不正确：\n{kioskAddress}\n\n请输入有效的网络地址，例如：\nhttp://192.168.1.100:8080\nhttps://example.com", "地址格式错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // 打开全屏窗口
            OpenFullscreenBrowser(kioskAddress);
        }

        private void OpenFullscreenBrowser(string url)
        {
            try
            {
                var fullscreenForm = new FullscreenBrowserForm(url, Logger, _exitGuard);
                _fullscreenForm = fullscreenForm;
                fullscreenForm.Show();
                Logger.Info($"Opened fullscreen browser: {url}");
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to open fullscreen browser", ex);
                MessageBox.Show($"打开全屏窗口失败：\n{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>由插件在内容更新后调用：刷新正在展示 nginx 内容的全屏页面（跨线程安全）</summary>
        public void ReloadKioskPage()
        {
            try
            {
                var form = _fullscreenForm;
                if (form == null || form.IsDisposed) return;

                // 插件在后台线程回调，WebView2 必须在 UI 线程操作：需要时封送
                if (form.InvokeRequired)
                {
                    form.BeginInvoke(new Action(() => { try { form.Reload(); } catch { } }));
                }
                else
                {
                    form.Reload();
                }
            }
            catch (Exception ex)
            {
                Logger.Error("刷新 kiosk 页面失败", ex);
            }
        }

        private bool IsValidUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;

            // 自动补全协议
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "http://" + url;
            }

            return Uri.TryCreate(url, UriKind.Absolute, out Uri uriResult) &&
                   (uriResult.Scheme == Uri.UriSchemeHttp || uriResult.Scheme == Uri.UriSchemeHttps);
        }

        private async Task AutoOpenFullscreenAsync()
        {
            try
            {
                await Task.Delay(500);
                
                // 检查窗口是否仍然有效
                if (this.IsDisposed || this.Disposing)
                    return;

                // 使用 BeginInvoke 替代 InvokeAsync（WinForms 不支持 InvokeAsync）
                this.BeginInvoke(new Action(() =>
                {
                    if (!this.IsDisposed && !this.Disposing)
                    {
                        try
                        {
                            OpenFullscreenBrowser(Settings.KioskAddress);
                            Logger.Info("Auto fullscreen mode enabled, opened kiosk browser");
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("Failed to open fullscreen browser in BeginInvoke", ex);
                        }
                    }
                }));
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to auto open fullscreen browser", ex);
            }
        }

        private void SettingsButton_Click(object sender, EventArgs e)
        {
            try
            {
                // 已有设置弹窗时直接显示并激活，避免重复打开
                if (_settingsWebViewForm != null && !_settingsWebViewForm.IsDisposed)
                {
                    if (_settingsWebViewForm.WindowState == FormWindowState.Minimized)
                    {
                        _settingsWebViewForm.WindowState = FormWindowState.Normal;
                    }
                    _settingsWebViewForm.Show();
                    _settingsWebViewForm.Activate();
                    return;
                }

                var url = $"http://localhost:{Settings.HttpPort}/?tab=settings";
                _settingsWebViewForm = new WebViewForm("设置", url, Logger, TryResolveWindowMaxSize());
                _settingsWebViewForm.Show();
                Logger.Info($"Opened settings via WebView: {url}");
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to open settings WebView", ex);
                MessageBox.Show($"打开设置窗口失败：\n{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExitButton_Click(object sender, EventArgs e)
        {
            // 恢复的直接退出入口：经 ExitGuard 统一授权后优雅退出
            if (_exitGuard != null)
            {
                _exitGuard.AuthorizeAndShutdown("main-window-exit-button");
                return;
            }
            CleanupForExit();
            Application.Exit();
        }

        /// <summary>
        /// 适配主程序 Logger 为插件日志接口（插件不感知主程序类型）。
        /// </summary>
        private sealed class PluginLogger : IPluginLogger
        {
            private readonly Logger _logger;

            public PluginLogger(Logger logger) => _logger = logger;

            public void Info(string message) => _logger?.Info(message);
            public void Warning(string message) => _logger?.Warning(message);
            public void Error(string message) => _logger?.Error(message);
            public void Error(string message, Exception ex) => _logger?.Error(message, ex);
            public void Debug(string message) => _logger?.Debug(message);
        }

        /// <summary>
        /// 主程序向插件暴露的上下文：包装日志、设备标识、服务器地址、空闲判定与页面刷新。
        /// 插件目录与私有配置读写由宿主（AppPluginHost）在其作用域上下文中补全。
        /// </summary>
        private sealed class KioskPluginContext : IPluginContext
        {
            private readonly MainForm _owner;
            private readonly IdleTracker _idleTracker;
            private readonly ServerConfigService _serverConfigService;
            private readonly IPluginLogger _logger;

            public KioskPluginContext(MainForm owner, IdleTracker idleTracker, ServerConfigService serverConfigService)
            {
                _owner = owner;
                _idleTracker = idleTracker;
                _serverConfigService = serverConfigService;
                _logger = new PluginLogger(owner.Logger);
            }

            public IPluginLogger Logger => _logger;

            // 实际值由宿主作用域上下文覆盖为 plugins/apps/{id}
            public string PluginDirectory => AppContext.BaseDirectory;

            public string DeviceId => MachineId.Get();

            public string ServerBaseUrl => _serverConfigService?.ResolveBaseUrl() ?? "";

            public string AppBaseDirectory => AppContext.BaseDirectory;

            public bool IsUserIdle(int minutes) => _idleTracker.IsIdle(minutes);

            public int IdleMinutesElapsed() => _idleTracker.IdleMinutesElapsed();

            public void ReloadKioskPage() => _owner.ReloadKioskPage();

            public void RequestRestart(string reason) => _owner.RequestSystemRestart(reason);

            // 插件私有配置由宿主作用域上下文提供（ScopedContext），此处不会被执行
            public string GetConfigJson() =>
                throw new NotSupportedException("插件私有配置由宿主作用域上下文提供");

            public void SaveConfigJson(string json) =>
                throw new NotSupportedException("插件私有配置由宿主作用域上下文提供");
        }
    }
}
