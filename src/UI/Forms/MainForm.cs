using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using ThisDLL.Adapters;
using ThisDLL.Core.Security;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Infrastructure.Http;
using ThisDLL.Infrastructure.Plugin;
using ThisDLL.Plugin.Abstractions;
using ThisDLL.UI.Components;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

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
                    var pluginContext = new PluginContextAdapter(
                        Logger, _idleTracker, serverConfigService, ReloadKioskPage, RequestSystemRestart,
                        ConfirmDangerousAction);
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

                if (logs.Count == _lastLogCount && MainFormLogic.LogsEqual(logs, _lastLogs))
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
                        var level = MainFormLogic.ExtractLogLevel(log);
                        var color = MainFormLogic.GetLogColor(level);
                        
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
            // 目标屏幕按「上次保存位置的中心点」找：多屏时窗口上次可能在副屏，
            // 一律按主屏算会把窗口拽到错误的那块屏上。
            var savedW = Settings.WindowWidth;
            var savedH = Settings.WindowHeight;
            var probe = new Point(
                Settings.WindowX + (savedW > 0 ? savedW / 2 : 0),
                Settings.WindowY + (savedH > 0 ? savedH / 2 : 0));
            var area = WorkingAreaAt(probe);

            // 尺寸来源：
            //   自适应模式（默认）：完全由工作区推导，忽略 settings 里存的历史尺寸——
            //     现场换分辨率后旧尺寸（如 700×579）在 2.8K 屏上就是个小方块，不能沿用；
            //   固定模式：沿用保存尺寸，但夹在 MaximumSize 内（旧 settings.xml 可能存着超限的历史值）。
            Size size;
            if (Settings.WindowAutoFit)
            {
                size = WindowLayoutLogic.FitToWorkArea(
                    area.Size, WindowLayoutLogic.DefaultAspect, MinimumSize, Settings.WindowFitPercent);
            }
            else
            {
                var maxW = MaximumSize.Width > 0 ? MaximumSize.Width : int.MaxValue;
                var maxH = MaximumSize.Height > 0 ? MaximumSize.Height : int.MaxValue;
                size = new Size(
                    Math.Min(savedW > 0 ? savedW : Width, maxW),
                    Math.Min(savedH > 0 ? savedH : Height, maxH));
            }

            var desired = new Rectangle(
                savedW > 0 ? Settings.WindowX : area.Left,
                savedH > 0 ? Settings.WindowY : area.Top,
                size.Width, size.Height);

            var bounds = WindowLayoutLogic.EnsureVisible(desired, area, MinimumSize);
            if (!bounds.Location.Equals(desired.Location))
            {
                // 换分辨率/换显示器后坐标越界被打回屏幕内：留痕，免得现场以为程序乱跳
                Logger.Info($"[MainForm] 窗口位置已修正：settings({desired.X},{desired.Y}) + {desired.Width}×{desired.Height} → ({bounds.X},{bounds.Y}) + {bounds.Width}×{bounds.Height}；工作区={area.Left},{area.Top} {area.Width}×{area.Height}");
            }

            Bounds = bounds;
        }

        /// <summary>
        /// 取指定位置所在屏幕的工作区；位置无效时回落主屏。
        /// Screen.FromPoint 对屏幕外的点会返回**最近的**屏幕，不会抛异常，正好适合「旧坐标越界」的场景。
        /// </summary>
        private static Rectangle WorkingAreaAt(Point probe)
        {
            var screen = Screen.FromPoint(probe) ?? Screen.PrimaryScreen;
            return screen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        /// <summary>
        /// 应用首页窗口的最大尺寸上限：
        /// 同时约束「打开尺寸」「手动拖拽」「最大化」三种扩到全屏的路径。
        /// 自适应模式下上限同样来自工作区（保持与初始尺寸同一口径），从而做到「不铺满但比例一致」。
        /// </summary>
        private void ApplyWindowMaxSize()
        {
            var max = TryResolveWindowMaxSize();
            if (!max.HasValue)
            {
                Logger.Info("[MainForm] 未设置窗口最大尺寸上限（WindowMaxWidth/Height ≤ 0），首页窗口不限制");
                return;
            }

            // 防御：MaximumSize 必须 ≥ MinimumSize，否则 WinForms 直接抛异常（启动即崩）。
            // 极端小屏 + 高缩放下 FitToWorkArea 已尽力守住，这里再兜一层。
            MaximumSize = new System.Drawing.Size(
                Math.Max(max.Value.Width, MinimumSize.Width),
                Math.Max(max.Value.Height, MinimumSize.Height));
            if (Width > MaximumSize.Width) Width = MaximumSize.Width;
            if (Height > MaximumSize.Height) Height = MaximumSize.Height;

            // 现场分辨率混装 + 高 DPI：把决策依据一次记全，出问题不用远程猜
            var area = WorkingAreaAt(new Point(Settings.WindowX, Settings.WindowY));
            var scalePercent = DeviceDpi * 100.0 / 96.0;
            Logger.Info($"[MainForm] 窗口最大尺寸已应用：{max.Value.Width}×{max.Value.Height}（autoFit={Settings.WindowAutoFit}, fitPercent={Settings.WindowFitPercent}, 工作区={area.Width}×{area.Height}, dpi={DeviceDpi} 约{scalePercent:F0}%）");
        }

        /// <summary>
        /// 解析窗口尺寸上限（主窗口与设置窗口共用同一口径）：
        /// 自适应模式按工作区 7:4 等比收敛；固定模式沿用 settings 的 WindowMax*（≤0 表示不限制）。
        /// </summary>
        private System.Drawing.Size? TryResolveWindowMaxSize()
        {
            // 环境依赖（屏幕工作区 / 最小尺寸）在这里读取，规则本身在 WindowLayoutLogic（可单测）
            var area = WorkingAreaAt(new Point(Settings.WindowX, Settings.WindowY));
            if (Settings.WindowAutoFit)
            {
                return WindowLayoutLogic.FitToWorkArea(
                    area.Size, WindowLayoutLogic.DefaultAspect, MinimumSize, Settings.WindowFitPercent);
            }

            return MainFormLogic.ResolveWindowMaxSize(
                Settings.WindowMaxWidth, Settings.WindowMaxHeight, area.Size, MinimumSize);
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

        /// <summary>
        /// 危险动作（关机 / 系统重启）的现场确认：右下角倒计时 + 取消按钮。
        /// 由插件在后台线程调用，这里**同步**封送到 UI 线程并等待结果——
        /// 插件必须拿到「执行 / 取消」的确定答复，才能决定要不要调 shutdown.exe。
        /// 任何异常都按「不执行」处理：关机是不可逆的，宁可不做也不能误做。
        /// </summary>
        public bool ConfirmDangerousAction(string actionText, string detail, int countdownSec,
            System.Threading.CancellationToken token)
        {
            if (IsDisposed || Disposing) return false;

            try
            {
                if (InvokeRequired)
                {
                    return (bool)Invoke(new Func<bool>(
                        () => ShowCountdownDialog(actionText, detail, countdownSec, token)));
                }
                return ShowCountdownDialog(actionText, detail, countdownSec, token);
            }
            catch (Exception ex)
            {
                Logger.Error("[MainForm] 危险动作确认窗显示失败，按「取消执行」处理", ex);
                return false;
            }
        }

        private bool ShowCountdownDialog(string actionText, string detail, int countdownSec,
            System.Threading.CancellationToken token)
        {
            using var form = new DangerousActionCountdownForm(actionText, detail, countdownSec);

            // 插件停止/进程退出时关掉倒计时窗，否则 ShowDialog 会卡住后台线程
            using var registration = token.Register(() =>
            {
                try
                {
                    if (!form.IsDisposed && form.IsHandleCreated)
                    {
                        form.BeginInvoke(new Action(() => { if (!form.IsDisposed) form.Close(); }));
                    }
                }
                catch { /* 关闭窗口失败不影响主流程 */ }
            });

            var result = form.ShowDialog();
            var confirmed = result == DialogResult.OK && !form.CancelledByUser;
            Logger.Info($"[MainForm] 危险动作现场确认：{actionText} → {(confirmed ? "已确认执行" : "被现场用户取消")}");
            return confirmed;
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
            // 二次确认：自助机基本是触摸屏，一指点到「退出」就停整机（实测一天发生 3 次）。
            // 默认按钮放在「否」上，回车/误触空格都不会直接退出。
            var confirm = MessageBox.Show(
                this,
                "确定要退出自助机吗？\n\n退出后视频流与内置前端服务会一并停止，需要人工重新启动。",
                "退出确认",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes) return;

            // 恢复的直接退出入口：经 ExitGuard 统一授权后优雅退出
            if (_exitGuard != null)
            {
                _exitGuard.AuthorizeAndShutdown("main-window-exit-button");
                return;
            }
            CleanupForExit();
            Application.Exit();
        }

    }
}
