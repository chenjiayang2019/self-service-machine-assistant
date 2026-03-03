using System;
using System.Collections.Generic;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Handlers
{
    public interface IDeviceHandler
    {
        string DeviceType { get; }
        (bool Success, string Message, object Result) Start(string deviceId);
        (bool Success, string Message) Stop(string deviceId);
    }

    public abstract class BaseDeviceHandler : IDeviceHandler
    {
        protected readonly Logger Logger;
        protected readonly DeviceManager DeviceManager;
        protected readonly Dictionary<string, object> ActiveDevices = new();

        public abstract string DeviceType { get; }

        protected BaseDeviceHandler(Logger logger, DeviceManager deviceManager)
        {
            Logger = logger;
            DeviceManager = deviceManager;
        }

        public abstract (bool Success, string Message, object Result) Start(string deviceId);
        public abstract (bool Success, string Message) Stop(string deviceId);

        protected void LogInfo(string message)
        {
            Logger.Info($"[{DeviceType}] {message}");
        }

        protected void LogWarning(string message)
        {
            Logger.Warning($"[{DeviceType}] {message}");
        }

        protected void LogError(string message, Exception ex = null)
        {
            if (ex != null)
                Logger.Error($"[{DeviceType}] {message}", ex);
            else
                Logger.Error($"[{DeviceType}] {message}");
        }
    }
}
