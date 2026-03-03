using System.Drawing;
using System.Windows.Forms;
using ThisDLL.Core.Services;
using ThisDLL.UI.Forms;

namespace ThisDLL.UI.Components
{
    public class TrayIconManager
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _contextMenu;
        private readonly Func<MainForm> _mainFormFactory;
        private readonly Logger _logger;
        private MainForm _mainForm;

        public TrayIconManager(Func<MainForm> mainFormFactory, Logger logger)
        {
            _mainFormFactory = mainFormFactory;
            _logger = logger;

            Icon icon;
            try
            {
                var stream = typeof(TrayIconManager).Assembly.GetManifestResourceStream("ThisDLL.resources.icon.ico");
                if (stream != null)
                {
                    icon = new Icon(stream);
                }
                else
                {
                    icon = SystemIcons.Application;
                }
            }
            catch
            {
                icon = SystemIcons.Application;
            }

            _trayIcon = new NotifyIcon
            {
                Icon = icon,
                Text = "自助机助手",
                Visible = true
            };

            _contextMenu = new ContextMenuStrip();
            _contextMenu.Items.Add("显示主窗口", null, ShowMainWindow);
            _contextMenu.Items.Add("设置", null, OpenSettings);
            _contextMenu.Items.Add("退出", null, ExitApplication);

            _trayIcon.ContextMenuStrip = _contextMenu;
            _trayIcon.MouseClick += TrayIcon_MouseClick;
        }

        private MainForm GetMainForm()
        {
            if (_mainForm == null)
            {
                _mainForm = _mainFormFactory();
            }
            return _mainForm;
        }

        private void TrayIcon_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var form = GetMainForm();
                if (form.Visible)
                {
                    form.Hide();
                }
                else
                {
                    form.Show();
                    form.BringToFront();
                }
            }
        }

        private void ShowMainWindow(object sender, EventArgs e)
        {
            var form = GetMainForm();
            form.Show();
            form.BringToFront();
            _logger.Info("Main window shown from tray");
        }

        private void OpenSettings(object sender, EventArgs e)
        {
            var form = GetMainForm();
            var settingsForm = new SettingsForm(form.Settings, _logger);
            settingsForm.ShowDialog();
            _logger.Info("Settings window opened from tray");
        }

        private void ExitApplication(object sender, EventArgs e)
        {
            _trayIcon.Visible = false;
            Application.Exit();
            _logger.Info("Application exited from tray");
        }

        public void Dispose()
        {
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("Error disposing tray icon", ex);
            }

            try
            {
                _contextMenu?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.Error("Error disposing context menu", ex);
            }
        }
    }
}
