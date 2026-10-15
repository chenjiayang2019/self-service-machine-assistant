using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using ThisDLL.Camera.Abstractions;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;
using ThisDLL.Infrastructure.Camera.Plugin;

namespace ThisDLL.Infrastructure.Camera.Engine
{
    /// <summary>
    /// 插件引擎相机处理器：通过 ICameraProvider 插件打开物理设备，
    /// 采集后交由共享 CameraFramePipeline / DetectionEngine 处理与编码，
    /// 对外接口与 Legacy 引擎（CameraDeviceHandler）完全一致。
    /// </summary>
    public class CameraPluginHandler : BaseDeviceHandler, ICameraHandler
    {
        private const int ThreadJoinTimeoutMs = 1000;
        private const int StatsLogIntervalSeconds = 10;
        private const int MaxConsecutiveReadFailures = 100;

        private sealed class Session : IDisposable
        {
            public ICameraProvider Provider;
            public string PhysicalId;
            public Thread Thread;
            public CancellationTokenSource Cts;
            public FrameProcessingContext Context;

            public void Dispose()
            {
                Cts?.Dispose();
                Context?.Dispose();
            }
        }

        private readonly CameraPluginHost _pluginHost;
        private readonly DetectionEngine _detectionEngine;
        private readonly ConcurrentDictionary<string, Session> _sessions = new();
        private readonly ConcurrentDictionary<string, byte[]> _latestFrames = new();
        private readonly ConcurrentDictionary<string, DateTime> _frameTimestamps = new();
        private readonly ConcurrentDictionary<string, int> _frameCounters = new();
        private readonly ConcurrentDictionary<string, StreamOptions> _streamOptions = new();
        private readonly ConcurrentDictionary<string, DetectionResult> _detectionResults = new();

        private readonly int _frameIntervalMs;
        private readonly int _httpPort;

        public override string DeviceType => "Camera";

        public CameraPluginHandler(Logger logger, DeviceManager deviceManager,
            CameraPluginHost pluginHost, int httpPort, int frameIntervalMs = 8)
            : base(logger, deviceManager)
        {
            _pluginHost = pluginHost ?? throw new ArgumentNullException(nameof(pluginHost));
            _detectionEngine = new DetectionEngine(logger);
            _httpPort = httpPort;
            _frameIntervalMs = frameIntervalMs;
        }

        #region Device Control

        public override (bool Success, string Message, object Result) Start(string deviceId)
        {
            try
            {
                LogInfo($"Starting camera via plugin engine: {deviceId}");

                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    return (false, "Device ID cannot be empty", null);
                }

                if (_sessions.ContainsKey(deviceId))
                {
                    LogInfo("Camera already running");
                    return (true, "Camera already running",
                        new { deviceId, connectionType = "Camera", streamUrl = BuildStreamUrl(deviceId) });
                }

                if (!_pluginHost.TryResolveForDevice(deviceId, out var providerId, out var physicalId))
                {
                    LogWarning($"No camera provider matched device: {deviceId}");
                    return (false, $"No camera provider matched device: {deviceId}", null);
                }

                var provider = _pluginHost.CreateInstance(providerId);
                if (provider == null)
                {
                    return (false, $"Failed to create provider instance: {providerId}", null);
                }

                if (!provider.Open(physicalId, new CameraOpenOptions()))
                {
                    LogError($"Failed to open camera via provider {providerId} (physicalId={physicalId})");
                    // 把插件自诊断尾部并入主日志，便于直接看到真实原因（索引错位/后端不可用/IR 被锁等）
                    foreach (var line in ReadDiagTail(DiagFileNameFor(providerId)))
                    {
                        LogError($"[{providerId} 诊断] {line}");
                    }
                    provider.Dispose();
                    return (false, "Failed to open camera", null);
                }

                var session = new Session
                {
                    Provider = provider,
                    PhysicalId = physicalId,
                    Cts = new CancellationTokenSource(),
                    Context = new FrameProcessingContext()
                };

                if (!_sessions.TryAdd(deviceId, session))
                {
                    provider.Close();
                    provider.Dispose();
                    session.Dispose();
                    LogInfo("Camera already running");
                    return (true, "Camera already running",
                        new { deviceId, connectionType = "Camera", streamUrl = BuildStreamUrl(deviceId) });
                }

                var thread = new Thread(() => CaptureLoop(deviceId, session, session.Cts.Token))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal
                };
                session.Thread = thread;
                thread.Start();

                var streamUrl = BuildStreamUrl(deviceId);
                LogInfo($"Camera started ({providerId}::{physicalId}): {streamUrl}");
                return (true, "Camera started",
                    new { deviceId, connectionType = "Camera", streamUrl });
            }
            catch (Exception ex)
            {
                LogError("Start error", ex);
                return (false, ex.Message, null);
            }
        }

        public override (bool Success, string Message) Stop(string deviceId)
        {
            try
            {
                LogInfo($"Stopping camera: {deviceId}");

                if (_sessions.TryRemove(deviceId, out var session))
                {
                    session.Cts.Cancel();

                    try { session.Provider.Close(); }
                    catch (Exception ex) { LogWarning($"Provider close error: {ex.Message}"); }

                    if (session.Thread?.IsAlive == true && !session.Thread.Join(ThreadJoinTimeoutMs))
                    {
                        LogWarning("Thread did not stop gracefully");
                    }

                    try { session.Provider.Dispose(); } catch { }
                    session.Dispose();
                }

                CleanupDeviceResources(deviceId);

                LogInfo($"Camera stopped: {deviceId}");
                return (true, "Camera stopped");
            }
            catch (Exception ex)
            {
                LogError("Stop error", ex);
                return (false, ex.Message);
            }
        }

        public void StopAll()
        {
            var deviceIds = _sessions.Keys.ToArray();
            foreach (var deviceId in deviceIds)
            {
                Stop(deviceId);
            }
        }

        #endregion

        #region Capture Loop

        private void CaptureLoop(string deviceId, Session session, CancellationToken token)
        {
            LogInfo($"Capture thread started: {deviceId}");

            var frameCount = 0;
            var lastLogTime = DateTime.Now;
            var fpsCounter = new FpsCounter();
            var consecutiveFailures = 0;

            try
            {
                while (!token.IsCancellationRequested && _sessions.ContainsKey(deviceId))
                {
                    if (!session.Provider.ReadFrame(out var frame, 500))
                    {
                        consecutiveFailures++;
                        if (consecutiveFailures >= MaxConsecutiveReadFailures)
                        {
                            LogWarning($"Provider read failed {consecutiveFailures} times consecutively, stopping session: {deviceId}");
                            break;
                        }
                        Thread.Sleep(10);
                        continue;
                    }
                    consecutiveFailures = 0;

                    // 契约约定：插件内部复用 Mat，须在下次 ReadFrame 前同步处理完毕
                    frame.Mat.CopyTo(session.Context.InputFrame);
                    fpsCounter.Tick();

                    var options = _streamOptions.GetOrAdd(deviceId, _ => new StreamOptions());

                    var detectionResult = CameraFramePipeline.ProcessFrame(
                        session.Context, options, fpsCounter.Fps, deviceId, _detectionEngine, Logger);
                    _detectionResults[deviceId] = detectionResult;

                    var bytes = CameraFramePipeline.EncodeFrame(session.Context.OutputFrame, options.JpegQuality);

                    if (bytes != null && bytes.Length > 0)
                    {
                        _latestFrames[deviceId] = bytes;
                        _frameTimestamps[deviceId] = DateTime.Now;
                        _frameCounters[deviceId] = ++frameCount;

                        if ((DateTime.Now - lastLogTime).TotalSeconds >= StatsLogIntervalSeconds)
                        {
                            LogInfo($"[{deviceId}] Frames: {frameCount}, Size: {bytes.Length} bytes, FPS: {fpsCounter.Fps:F1}");
                            lastLogTime = DateTime.Now;
                        }
                    }

                    if (_frameIntervalMs > 0)
                    {
                        Thread.Sleep(_frameIntervalMs);
                    }
                }
            }
            catch (Exception ex)
            {
                LogWarning($"Capture error: {ex.Message}");
            }
            finally
            {
                LogInfo($"Capture thread ended: {deviceId}, total frames: {frameCount}");
            }
        }

        #endregion

        #region Public API

        public DetectionResult GetDetectionResult(string deviceId)
        {
            return _detectionResults.TryGetValue(deviceId, out var result) ? result : new DetectionResult();
        }

        public Dictionary<string, DetectionResult> GetAllDetectionResults()
        {
            return new Dictionary<string, DetectionResult>(_detectionResults);
        }

        public void UpdateStreamOptions(string deviceId, StreamOptions options)
        {
            _streamOptions[deviceId] = options;
            LogInfo($"Updated stream options for {deviceId}");
        }

        public StreamOptions GetStreamOptions(string deviceId)
        {
            return _streamOptions.TryGetValue(deviceId, out var options) ? options : new StreamOptions();
        }

        public byte[] GetLatestFrame(string deviceId)
        {
            return _latestFrames.TryGetValue(deviceId, out var frame) ? frame : null;
        }

        public string[] GetActiveDeviceIds()
        {
            return _sessions.Keys.ToArray();
        }

        public double GetLastFrameAgeMs(string deviceId)
        {
            return _frameTimestamps.TryGetValue(deviceId, out var ts)
                ? (DateTime.Now - ts).TotalMilliseconds
                : -1;
        }

        /// <summary>检测器就绪状态：人脸/眼睛级联缺失时接口与设置页可直接看到</summary>
        public DetectorStatus GetDetectorStatus()
        {
            return new DetectorStatus
            {
                FaceCascadeLoaded = _detectionEngine?.FaceCascadeLoaded ?? false,
                EyeCascadeLoaded = _detectionEngine?.EyeCascadeLoaded ?? false,
                QrAvailable = _detectionEngine?.QrAvailable ?? false
            };
        }

        #endregion

        #region Helpers

        private string BuildStreamUrl(string deviceId)
        {
            var base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(deviceId));
            return $"http://localhost:{_httpPort}/stream/{base64}";
        }

        /// <summary>
        /// 插件自诊断日志文件名：uvc.winrt 写 uvc_winrt_diag.log，其余（uvc.dshow 等）写 uvc_dshow_diag.log。
        /// </summary>
        private static string DiagFileNameFor(string providerId)
        {
            if (!string.IsNullOrEmpty(providerId) &&
                providerId.IndexOf("winrt", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "uvc_winrt_diag.log";
            }
            return "uvc_dshow_diag.log";
        }

        /// <summary>
        /// 读取插件自诊断日志尾部（位于临时目录），
        /// 用于在主机主日志中直接呈现“Failed to open camera”的真实原因。
        /// </summary>
        private static System.Collections.Generic.IEnumerable<string> ReadDiagTail(string diagFileName)
        {
            // 注意：迭代器方法不能在含 catch 的 try 块体内 yield，故文件读取与 yield 分离
            string[] lines;
            try
            {
                var path = Path.Combine(Path.GetTempPath(), diagFileName);
                lines = File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
            }
            catch
            {
                lines = Array.Empty<string>();
            }

            // 仅取与最近一次启动相关的尾部 40 行，避免历史噪音
            foreach (var l in lines.Reverse().Take(40).Reverse())
            {
                if (!string.IsNullOrWhiteSpace(l)) yield return l;
            }
        }

        private void CleanupDeviceResources(string deviceId)
        {
            _latestFrames.TryRemove(deviceId, out _);
            _frameTimestamps.TryRemove(deviceId, out _);
            _frameCounters.TryRemove(deviceId, out _);
            _streamOptions.TryRemove(deviceId, out _);
            _detectionResults.TryRemove(deviceId, out _);
            _detectionEngine.CleanupDevice(deviceId);
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            StopAll();
            _detectionEngine.Dispose();
        }

        #endregion
    }
}