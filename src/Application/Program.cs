using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using ThisDLL.Core.Security;
using ThisDLL.Core.Services;
using ThisDLL.Core.Services.Upgrade;
using ThisDLL.Infrastructure.Http;
using ThisDLL.Infrastructure.Logs;
using ThisDLL.Infrastructure.Plugin;
using ThisDLL.Infrastructure.RemoteConfig;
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

            // 终端→控制中心 的统一认证头：注入密钥来源（动态读取，改 settings.xml 即生效）
            TerminalAuth.Configure(() => settings.TerminalApiKey);
            var exitGuard = new ExitGuard(logger);
            var upgradeService = new UpgradeService(settings, logger, serverConfigService, exitGuard);

            // 远程配置覆盖存储：先于插件宿主创建，插件运行期读取私有配置时叠加控制中心下发的项
            var remoteConfigStore = new RemoteConfigStore();

            // 通用应用插件宿主：扫描 plugins/apps 并加载（插件实例由 MainForm 注入上下文后启动）
            var pluginHost = new AppPluginHost(logger, remoteConfigStore);
            pluginHost.Load();

            var httpServer = new HttpServer(settings, logger, deviceManager, serverConfigService, null, upgradeService, pluginHost);

            // 状态上报：系统 + 各硬件模块采集器 + 各应用插件的状态采集器
            // （摄像头经 CameraDeviceHandler 门面，后续 WS2 重构保持门面兼容）
            var statusProviders = new List<IHardwareStatusProvider>
            {
                new CameraStatusProvider(httpServer.CameraHandler),
                new PrinterStatusProvider(),
                new CardReaderStatusProvider(),
                new NetworkStatusProvider(),
                new SystemStatusProvider(),
                new DiskStatusProvider()
            };
            statusProviders.AddRange(pluginHost.GetStatusProviders());

            var reportService = new StatusReportService(settings, logger, serverConfigService, statusProviders);
            httpServer.SetReportService(reportService);

            // 远程配置：启动即向控制中心拉取一次（含升级重启后的程序版本变更），随后按周期轮询版本号
            var remoteConfigService = new RemoteConfigService(settings, logger, serverConfigService, remoteConfigStore);

            // 上报响应捎带配置版本号：发现变更即唤醒远程配置立即拉取，
            // 配置生效延迟从「配置轮询周期（默认 5min）」降到「上报周期（默认 60s）」，且不额外发请求
            reportService.ConfigVersionChanged += _ => remoteConfigService.TriggerNow();

            // 本机管理页「连接配置 → 终端配置」读取已生效的下发配置（只读快照）
            httpServer.SetRemoteConfigService(remoteConfigService);

            // 日志采集任务：轮询控制中心的日志任务（列清单 / 取文件），执行后上传结果（只读白名单日志）
            var logTaskService = new LogTaskService(settings, logger, serverConfigService);

            // 右下角连接状态提示：上报服务检测到与控制中心断开/恢复时弹轻提示
            var toastNotifier = new ToastNotifier(logger);
            _ = toastNotifier.Handle; // 主线程提前创建句柄，保证后台上报线程可安全封送到 UI 线程
            reportService.ConnectionChanged += connected =>
            {
                // 开关关闭时不弹提示（动态读取，设置页修改后即时生效）
                if (settings.Notification?.ShowConnectionToast ?? true)
                {
                    toastNotifier.Notify(connected ? "已恢复与控制中心连接" : "已断开与控制中心连接", connected);
                }
            };

            // 先创建 MainForm，再创建 TrayIconManager，确保 MainForm 能引用 TrayIconManager
            MainForm mainForm = null;
            var trayIconManager = new TrayIconManager(() => mainForm, logger, exitGuard);
            mainForm = new MainForm(settings, logger, httpServer, trayIconManager, serverConfigService, exitGuard, pluginHost);

            exitGuard.SetShutdownAction(() =>
            {
                logger.Info("[ExitGuard] 执行优雅退出：停止服务并退出进程");
                Application.Exit();
            });

            reportService.Start();
            upgradeService.Start();
            remoteConfigService.Start();
            logTaskService.Start();

            try
            {
                Application.Run(mainForm);
            }
            finally
            {
                reportService.Dispose();
                toastNotifier.Dispose();
                upgradeService.Dispose();
                remoteConfigService.Dispose();
                logTaskService.Dispose();
                pluginHost.StopAll();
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