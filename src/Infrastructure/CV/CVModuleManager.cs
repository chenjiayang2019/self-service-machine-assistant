using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Interfaces;
using ThisDLL.Infrastructure.CV.Modules;

namespace ThisDLL.Infrastructure.CV
{
    public class CVModuleManager : IDisposable
    {
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<CVModuleType, ICVModule> _modules;
        private readonly ConcurrentDictionary<string, CVModuleOptions> _deviceOptions;
        private readonly ConcurrentDictionary<string, HashSet<CVModuleType>> _deviceModules;
        private bool _disposed;

        public event EventHandler<CVModuleErrorEventArgs> ModuleError;

        public CVModuleManager(Logger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _modules = new ConcurrentDictionary<CVModuleType, ICVModule>();
            _deviceOptions = new ConcurrentDictionary<string, CVModuleOptions>();
            _deviceModules = new ConcurrentDictionary<string, HashSet<CVModuleType>>();
        }

        public void Initialize()
        {
            _logger.Info("[CVManager] Initializing CV modules...");

            RegisterModule(new FaceRecognitionModule(_logger));
            RegisterModule(new MotionAnalysisModule(_logger));
            RegisterModule(new ObjectTrackingModule(_logger));
            RegisterModule(new ObjectDetectionModule(_logger));
            RegisterModule(new ImageProcessingModule(_logger));
            RegisterModule(new PoseEstimationModule(_logger));

            _logger.Info($"[CVManager] Registered {_modules.Count} CV modules");
        }

        private void RegisterModule(ICVModule module)
        {
            if (module == null) return;

            if (_modules.TryAdd(module.ModuleType, module))
            {
                _logger.Info($"[CVManager] Registered module: {module.ModuleName}");
            }
        }

        public bool InitializeModule(CVModuleType type, CVModuleOptions options)
        {
            if (!_modules.TryGetValue(type, out var module))
            {
                _logger.Warning($"[CVManager] Module not found: {type}");
                return false;
            }

            if (module.IsInitialized)
            {
                return true;
            }

            try
            {
                var success = module.Initialize(options);
                _logger.Info($"[CVManager] Initialize {type}: {(success ? "Success" : "Failed")}");
                return success;
            }
            catch (Exception ex)
            {
                _logger.Error($"[CVManager] Initialize {type} failed", ex);
                ModuleError?.Invoke(this, new CVModuleErrorEventArgs(type, ex));
                return false;
            }
        }

        public CVModuleResult ProcessFrame(string deviceId, Mat frame, params CVModuleType[] moduleTypes)
        {
            if (frame == null || frame.Empty()) return null;

            var results = new List<CVModuleResult>();
            var enabledTypes = GetEnabledModulesForDevice(deviceId, moduleTypes);

            foreach (var type in enabledTypes)
            {
                if (!_modules.TryGetValue(type, out var module) || !module.IsInitialized)
                    continue;

                try
                {
                    var result = module.Process(frame);
                    if (result != null)
                    {
                        results.Add(result);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"[CVManager] Process error in {type}", ex);
                    ModuleError?.Invoke(this, new CVModuleErrorEventArgs(type, ex));
                }
            }

            return results.Count > 0 ? results[0] : null;
        }

        public List<CVModuleResult> ProcessFrameAll(string deviceId, Mat frame)
        {
            var results = new List<CVModuleResult>();

            foreach (var kvp in _modules)
            {
                if (!kvp.Value.IsInitialized) continue;

                try
                {
                    var result = kvp.Value.Process(frame);
                    if (result != null)
                    {
                        results.Add(result);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"[CVManager] Process error in {kvp.Key}", ex);
                    ModuleError?.Invoke(this, new CVModuleErrorEventArgs(kvp.Key, ex));
                }
            }

            return results;
        }

        public void EnableModuleForDevice(string deviceId, CVModuleType type)
        {
            var modules = _deviceModules.GetOrAdd(deviceId, _ => new HashSet<CVModuleType>());
            lock (modules)
            {
                modules.Add(type);
            }
        }

        public void DisableModuleForDevice(string deviceId, CVModuleType type)
        {
            if (_deviceModules.TryGetValue(deviceId, out var modules))
            {
                lock (modules)
                {
                    modules.Remove(type);
                }
            }
        }

        public void SetDeviceOptions(string deviceId, CVModuleOptions options)
        {
            _deviceOptions[deviceId] = options;
        }

        public CVModuleOptions GetDeviceOptions(string deviceId)
        {
            return _deviceOptions.TryGetValue(deviceId, out var options)
                ? options
                : new CVModuleOptions();
        }

        private IEnumerable<CVModuleType> GetEnabledModulesForDevice(string deviceId, CVModuleType[] requestedTypes)
        {
            if (requestedTypes != null && requestedTypes.Length > 0)
            {
                return requestedTypes;
            }

            if (_deviceModules.TryGetValue(deviceId, out var modules))
            {
                lock (modules)
                {
                    return modules.ToList();
                }
            }

            return Enumerable.Empty<CVModuleType>();
        }

        public Dictionary<CVModuleType, ModuleStatistics> GetAllStatistics()
        {
            var stats = new Dictionary<CVModuleType, ModuleStatistics>();

            foreach (var kvp in _modules)
            {
                try
                {
                    stats[kvp.Key] = kvp.Value.GetStatistics();
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[CVManager] Failed to get statistics for {kvp.Key}: {ex.Message}");
                }
            }

            return stats;
        }

        public ModuleStatistics GetStatistics(CVModuleType type)
        {
            if (_modules.TryGetValue(type, out var module))
            {
                return module.GetStatistics();
            }
            return null;
        }

        public bool IsModuleInitialized(CVModuleType type)
        {
            return _modules.TryGetValue(type, out var module) && module.IsInitialized;
        }

        public IEnumerable<CVModuleType> GetInitializedModules()
        {
            return _modules.Where(m => m.Value.IsInitialized).Select(m => m.Key);
        }

        public Dictionary<CVModuleType, bool> GetModuleStatus()
        {
            return _modules.ToDictionary(m => m.Key, m => m.Value.IsInitialized);
        }

        public ObjectTrackingModule GetObjectTrackingModule()
        {
            if (_modules.TryGetValue(CVModuleType.ObjectTracking, out var module))
            {
                return module as ObjectTrackingModule;
            }
            return null;
        }

        public ImageProcessingModule GetImageProcessingModule()
        {
            if (_modules.TryGetValue(CVModuleType.ImageStitching, out var module))
            {
                return module as ImageProcessingModule;
            }
            return null;
        }

        public FaceRecognitionModule GetFaceRecognitionModule()
        {
            if (_modules.TryGetValue(CVModuleType.FaceRecognition, out var module))
            {
                return module as FaceRecognitionModule;
            }
            return null;
        }

        public MotionAnalysisModule GetMotionAnalysisModule()
        {
            if (_modules.TryGetValue(CVModuleType.BackgroundSubtraction, out var module))
            {
                return module as MotionAnalysisModule;
            }
            return null;
        }

        public void ResetModule(CVModuleType type)
        {
            if (_modules.TryGetValue(type, out var module))
            {
                module.Reset();
                _logger.Info($"[CVManager] Reset module: {type}");
            }
        }

        public void ResetAllModules()
        {
            foreach (var module in _modules.Values)
            {
                try
                {
                    module.Reset();
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[CVManager] Reset failed for {module.ModuleName}: {ex.Message}");
                }
            }
            _logger.Info("[CVManager] All modules reset");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var module in _modules.Values)
            {
                try
                {
                    module.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Warning($"[CVManager] Dispose failed for {module.ModuleName}: {ex.Message}");
                }
            }

            _modules.Clear();
            _deviceOptions.Clear();
            _deviceModules.Clear();

            _logger.Info("[CVManager] Disposed");
        }
    }

    public class CVModuleErrorEventArgs : EventArgs
    {
        public CVModuleType ModuleType { get; }
        public Exception Error { get; }
        public DateTime Timestamp { get; }

        public CVModuleErrorEventArgs(CVModuleType moduleType, Exception error)
        {
            ModuleType = moduleType;
            Error = error;
            Timestamp = DateTime.Now;
        }
    }
}
