using System;
using System.IO;
using System.Windows.Forms;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Http;
using ThisDLL.UI.Forms;
using ThisDLL.UI.Components;

namespace ThisDLL
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var settings = new Settings();
            var logger = new Logger();
            var deviceManager = new DeviceManager(logger);
            var httpServer = new HttpServer(settings, logger, deviceManager);
            
            // 先创建 MainForm，再创建 TrayIconManager，确保 MainForm 能引用 TrayIconManager
            MainForm mainForm = null;
            var trayIconManager = new TrayIconManager(() => mainForm, logger);
            mainForm = new MainForm(settings, logger, httpServer, trayIconManager);

            try
            {
                Application.Run(mainForm);
            }
            finally
            {
                httpServer.Stop();
                httpServer.Dispose();
                trayIconManager.Dispose();
                logger.Info("Application closed");
            }
        }
    }
}
