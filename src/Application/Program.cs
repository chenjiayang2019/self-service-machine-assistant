using System;
using System.IO;
using System.Windows.Forms;
using ThisDLL.Core.Security;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Infrastructure.Http;
using ThisDLL.Infrastructure.Reporting;
using ThisDLL.Infrastructure.Reporting.Hardware;
using ThisDLL.UI.Forms;
using ThisDLL.UI.Components;

namespace ThisDLL
{
    internal static class Program
    {
        private const string SetPasswordArgPrefix = "--set-admin-password=";

        [STAThread]
        static void Main(string[] args)
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var settings = new Settings();
            settings.Load(); // 必须先于 HttpServer 构造：摄像头引擎（CameraEngine）等开关在装配期读取
            var logger = new Logger();

            // 运维入口：重置管理员密码后退出（本机管理员权限 + 物理接触才可执行）
            if (TryHandleSetAdminPassword(args, settings, logger))
            {
                return;
            }

            var deviceManager = new DeviceManager(logger);
            var serverConfigService = new ServerConfigService(settings, logger);
            var exitGuard = new ExitGuard(logger);
            var upgradeService = new UpgradeService(settings, logger, serverConfigService, exitGuard);
            var httpServer = new HttpServer(settings, logger, deviceManager, serverConfigService, null, upgradeService);

            // 状态上报：系统 + 各硬件模块采集器（摄像头经 CameraDeviceHandler 门面，后续 WS2 重构保持门面兼容）
            var reportService = new StatusReportService(settings, logger, serverConfigService, new IHardwareStatusProvider[]
            {
                new CameraStatusProvider(httpServer.CameraHandler),
                new PrinterStatusProvider(),
                new CardReaderStatusProvider(),
                new NetworkStatusProvider(),
                new SystemStatusProvider(),
                new DiskStatusProvider()
            });
            httpServer.SetReportService(reportService);

            // 先创建 MainForm，再创建 TrayIconManager，确保 MainForm 能引用 TrayIconManager
            MainForm mainForm = null;
            var trayIconManager = new TrayIconManager(() => mainForm, logger, exitGuard);
            mainForm = new MainForm(settings, logger, httpServer, trayIconManager, exitGuard);

            exitGuard.SetShutdownAction(() =>
            {
                logger.Info("[ExitGuard] 执行优雅退出：停止服务并退出进程");
                Application.Exit();
            });

            reportService.Start();
            upgradeService.Start();

            try
            {
                Application.Run(mainForm);
            }
            finally
            {
                reportService.Dispose();
                upgradeService.Dispose();
                httpServer.Stop();
                httpServer.Dispose();
                trayIconManager.Dispose();
                logger.Info("Application closed");
            }
        }

        /// <summary>处理 --set-admin-password=新密码：设置管理员密码（长度≥6）后退出</summary>
        private static bool TryHandleSetAdminPassword(string[] args, Settings settings, Logger logger)
        {
            if (args == null || args.Length == 0)
            {
                return false;
            }

            var arg = args.FirstOrDefault(a =>
                a.StartsWith(SetPasswordArgPrefix, StringComparison.OrdinalIgnoreCase));
            if (arg == null)
            {
                return false;
            }

            var password = arg.Substring(SetPasswordArgPrefix.Length);
            if (password.Length < 6)
            {
                MessageBox.Show(
                    "密码长度至少 6 位。\n\n用法：ThisDLL.exe --set-admin-password=新密码",
                    "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return true;
            }

            settings.Load();
            try
            {
                new AdminAuthService(settings, logger).SetPassword(password);
                MessageBox.Show("管理员密码已更新。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                logger.Error("Failed to set admin password", ex);
                MessageBox.Show($"设置管理员密码失败：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return true;
        }
    }
}