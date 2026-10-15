using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using OpenCvSharp;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Camera.Engine;

namespace ThisDLL.Infrastructure.Handlers
{
    #region Data Models

    public class StreamOptions
    {
        // ---------- 分辨率（输出软缩放） ----------
        /// <summary>输出分辨率：original | 640x480 | 800x600 | 1280x720 | 1920x1080 | custom</summary>
        public string Resolution { get; set; } = "original";
        /// <summary>自定义输出宽（仅 resolution=custom 生效）</summary>
        public int OutputWidth { get; set; } = 640;
        /// <summary>自定义输出高（仅 resolution=custom 生效）</summary>
        public int OutputHeight { get; set; } = 480;

        // ---------- 几何变换 ----------
        public bool Flip { get; set; }
        public int FlipCode { get; set; } = 1;
        public bool Rotate { get; set; }
        public double RotateAngle { get; set; } = 90;

        // ---------- 图像增强 ----------
        public bool HistogramEqualize { get; set; }
        public bool MedianBlur { get; set; }
        public int MedianKernelSize { get; set; } = 5;
        public bool BilateralFilter { get; set; }
        public int BilateralD { get; set; } = 9;
        public int BilateralSigmaColor { get; set; } = 75;
        public int BilateralSigmaSpace { get; set; } = 75;

        // ---------- 颜色过滤 ----------
        public bool ColorFilter { get; set; }
        public int ColorMinH { get; set; } = 0;
        public int ColorMaxH { get; set; } = 180;
        public int ColorMinS { get; set; } = 50;
        public int ColorMaxS { get; set; } = 255;
        public int ColorMinV { get; set; } = 50;
        public int ColorMaxV { get; set; } = 255;

        // ---------- 检测 ----------
        public bool FaceDetection { get; set; }
        public bool MotionDetection { get; set; }
        public double MotionThreshold { get; set; } = 25;
        public bool QrCodeDetection { get; set; }

        // ---------- 滤镜图片叠加 ----------
        public bool OverlayImageEnabled { get; set; }
        /// <summary>图片文件名（runtime\overlays 目录内的 id）</summary>
        public string OverlayImageName { get; set; } = "";
        /// <summary>位置：top-left|top-center|top-right|middle-left|center|middle-right|bottom-left|bottom-center|bottom-right|custom</summary>
        public string OverlayPosition { get; set; } = "bottom-right";
        /// <summary>自定义位置 X（仅 overlayPosition=custom 生效，像素）</summary>
        public int OverlayX { get; set; }
        /// <summary>自定义位置 Y（仅 overlayPosition=custom 生效，像素）</summary>
        public int OverlayY { get; set; }
        /// <summary>叠加宽度占帧宽比例（0.05~1）</summary>
        public double OverlayScale { get; set; } = 0.2;
        /// <summary>透明度（0.1~1）</summary>
        public double OverlayOpacity { get; set; } = 1.0;
        /// <summary>是否保持图片宽高比</summary>
        public bool OverlayKeepAspect { get; set; } = true;

        // ---------- 水印与编码 ----------
        public bool Watermark { get; set; }
        public string WatermarkText { get; set; } = "OpenCV";
        public bool DrawTimestamp { get; set; }
        public bool DrawFps { get; set; }
        public int JpegQuality { get; set; } = 75;
    }

    public class FaceInfo
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int EyeCount { get; set; }
    }

    public class MotionInfo
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double Area { get; set; }
    }

    public class QrCodeInfo
    {
        public string Data { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
    }

    /// <summary>检测器加载状态（级联/二维码/叠加图片是否可用，供接口与设置页查看）</summary>
    public class DetectorStatus
    {
        public bool FaceCascadeLoaded { get; set; }
        public bool EyeCascadeLoaded { get; set; }
        public bool QrAvailable { get; set; }
        public bool OverlayImageLoaded { get; set; }
    }

    public class DetectionResult
    {
        public DateTime Timestamp { get; set; }
        public List<FaceInfo> Faces { get; set; } = new();
        public List<MotionInfo> Motions { get; set; } = new();
        public List<QrCodeInfo> QrCodes { get; set; } = new();
        public int MotionCount { get; set; }
        public int FaceCount { get; set; }
        public int QrCodeCount { get; set; }
        /// <summary>检测器就绪状态（缺失级联时一眼可见）</summary>
        public DetectorStatus Detectors { get; set; } = new();
    }

    #endregion

    /// <summary>
    /// Legacy 相机引擎门面：负责设备控制与采集循环；
    /// 帧处理与检测委托给共享的 CameraFramePipeline / DetectionEngine（与插件引擎共用）。
    /// </summary>
    public class CameraDeviceHandler : BaseDeviceHandler, ICameraHandler
    {
        #region Constants

        private const int DefaultFrameWidth = 640;
        private const int DefaultFrameHeight = 480;
        private const int DefaultBufferSize = 1;
        private const int DefaultFps = 30;
        private const int DefaultFrameIntervalMs = 8;
        private const int ThreadJoinTimeoutMs = 1000;
        private const int StatsLogIntervalSeconds = 10;

        #endregion

        #region Fields

        private readonly ConcurrentDictionary<string, VideoCapture> _cameraCaptures;
        private readonly ConcurrentDictionary<string, Thread> _cameraThreads;
        private readonly ConcurrentDictionary<string, byte[]> _latestFrames;
        private readonly ConcurrentDictionary<string, DateTime> _frameTimestamps;
        private readonly ConcurrentDictionary<string, int> _frameCounters;
        private readonly ConcurrentDictionary<string, StreamOptions> _streamOptions;
        private readonly ConcurrentDictionary<string, DetectionResult> _detectionResults;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _captureTokens;
        private readonly ConcurrentDictionary<string, FrameProcessingContext> _processingContexts;
        private readonly DetectionEngine _detectionEngine;

        private readonly int _frameIntervalMs;
        private readonly int _httpPort;

        #endregion

        #region Properties

        public override string DeviceType => "Camera";

        #endregion

        #region Constructor

        public CameraDeviceHandler(Logger logger, DeviceManager deviceManager,
            int httpPort, int frameIntervalMs = DefaultFrameIntervalMs) : base(logger, deviceManager)
        {
            _cameraCaptures = new ConcurrentDictionary<string, VideoCapture>();
            _cameraThreads = new ConcurrentDictionary<string, Thread>();
            _latestFrames = new ConcurrentDictionary<string, byte[]>();
            _frameTimestamps = new ConcurrentDictionary<string, DateTime>();
            _frameCounters = new ConcurrentDictionary<string, int>();
            _streamOptions = new ConcurrentDictionary<string, StreamOptions>();
            _detectionResults = new ConcurrentDictionary<string, DetectionResult>();
            _captureTokens = new ConcurrentDictionary<string, CancellationTokenSource>();
            _processingContexts = new ConcurrentDictionary<string, FrameProcessingContext>();
            _detectionEngine = new DetectionEngine(logger);
            _httpPort = httpPort;
            _frameIntervalMs = frameIntervalMs;
        }

        #endregion

        #region Device Control

        public override (bool Success, string Message, object Result) Start(string deviceId)
        {
            try
            {
                LogInfo($"Starting camera: {deviceId}");

                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    return (false, "Device ID cannot be empty", null);
                }

                if (_cameraCaptures.ContainsKey(deviceId))
                {
                    LogInfo("Camera already running");
                    var existingUrl = BuildStreamUrl(deviceId);
                    return (true, "Camera already running", new { deviceId, connectionType = "Camera", streamUrl = existingUrl });
                }

                var capture = CreateOptimizedCapture(0);
                if (capture == null || !capture.IsOpened())
                {
                    LogError("Failed to open camera");
                    return (false, "Failed to open camera", null);
                }

                if (!_cameraCaptures.TryAdd(deviceId, capture))
                {
                    SafeDisposeCapture(capture);
                    return (false, "Camera already running", null);
                }

                _streamOptions.TryAdd(deviceId, new StreamOptions());
                _processingContexts.TryAdd(deviceId, new FrameProcessingContext());

                var cts = new CancellationTokenSource();
                _captureTokens[deviceId] = cts;

                var thread = new Thread(() => CaptureLoop(deviceId, capture, cts.Token))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal
                };
                thread.Start();
                _cameraThreads[deviceId] = thread;

                var streamUrl = BuildStreamUrl(deviceId);
                LogInfo($"Camera started: {streamUrl}");

                return (true, "Camera started", new { deviceId, connectionType = "Camera", streamUrl });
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

                if (_captureTokens.TryRemove(deviceId, out var cts))
                {
                    cts.Cancel();
                    cts.Dispose();
                }

                if (_cameraCaptures.TryRemove(deviceId, out var capture))
                {
                    SafeDisposeCapture(capture);
                }

                if (_cameraThreads.TryRemove(deviceId, out var thread) && thread.IsAlive)
                {
                    if (!thread.Join(ThreadJoinTimeoutMs))
                    {
                        LogWarning("Thread did not stop gracefully");
                    }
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
            var deviceIds = _cameraCaptures.Keys.ToArray();
            foreach (var deviceId in deviceIds)
            {
                Stop(deviceId);
            }
        }

        #endregion

        #region Capture Loop

        private void CaptureLoop(string deviceId, VideoCapture capture, CancellationToken token)
        {
            LogInfo($"Capture thread started: {deviceId}");

            var frameCount = 0;
            var lastLogTime = DateTime.Now;
            var fpsCounter = new FpsCounter();
            var context = _processingContexts.GetOrAdd(deviceId, _ => new FrameProcessingContext());

            try
            {
                while (!token.IsCancellationRequested && capture.IsOpened() && _cameraCaptures.ContainsKey(deviceId))
                {
                    if (!capture.Read(context.InputFrame) || context.InputFrame.Empty())
                    {
                        Thread.Sleep(1);
                        continue;
                    }

                    fpsCounter.Tick();

                    var options = _streamOptions.GetOrAdd(deviceId, _ => new StreamOptions());

                    var detectionResult = CameraFramePipeline.ProcessFrame(
                        context, options, fpsCounter.Fps, deviceId, _detectionEngine, Logger);
                    _detectionResults[deviceId] = detectionResult;

                    var bytes = CameraFramePipeline.EncodeFrame(context.OutputFrame, options.JpegQuality);

                    if (bytes != null && bytes.Length > 0)
                    {
                        UpdateFrameData(deviceId, bytes, ref frameCount);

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

        #region Helper Methods

        private VideoCapture CreateOptimizedCapture(int deviceIndex)
        {
            var capture = new VideoCapture();

            capture.Set(VideoCaptureProperties.BufferSize, 1);

            capture.Open(deviceIndex, VideoCaptureAPIs.DSHOW);

            if (!capture.IsOpened())
            {
                capture.Dispose();
                return null;
            }

            capture.Set(VideoCaptureProperties.FrameWidth, DefaultFrameWidth);
            capture.Set(VideoCaptureProperties.FrameHeight, DefaultFrameHeight);
            capture.Set(VideoCaptureProperties.Fps, DefaultFps);
            capture.Set(VideoCaptureProperties.BufferSize, DefaultBufferSize);
            capture.Set(VideoCaptureProperties.AutoFocus, 1);
            capture.Set(VideoCaptureProperties.AutoExposure, 1);

            using var warmupFrame = new Mat();
            for (int i = 0; i < 3; i++)
            {
                capture.Read(warmupFrame);
                if (!warmupFrame.Empty()) break;
                Thread.Sleep(50);
            }

            return capture;
        }

        private string BuildStreamUrl(string deviceId)
        {
            var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(deviceId));
            return $"http://localhost:{_httpPort}/stream/{base64}";
        }

        private void UpdateFrameData(string deviceId, byte[] bytes, ref int frameCount)
        {
            _latestFrames[deviceId] = bytes;
            _frameTimestamps[deviceId] = DateTime.Now;
            _frameCounters[deviceId] = ++frameCount;
        }

        private static void SafeDisposeCapture(VideoCapture capture)
        {
            try
            {
                capture.Release();
                capture.Dispose();
            }
            catch { }
        }

        private void CleanupDeviceResources(string deviceId)
        {
            _latestFrames.TryRemove(deviceId, out _);
            _frameTimestamps.TryRemove(deviceId, out _);
            _frameCounters.TryRemove(deviceId, out _);
            _streamOptions.TryRemove(deviceId, out _);
            _detectionResults.TryRemove(deviceId, out _);
            _detectionEngine.CleanupDevice(deviceId);

            if (_processingContexts.TryRemove(deviceId, out var context))
            {
                context.Dispose();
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

        /// <summary>当前取流中的摄像头设备 ID 列表（供状态上报使用）</summary>
        public string[] GetActiveDeviceIds()
        {
            return _cameraCaptures.Keys.ToArray();
        }

        /// <summary>指定摄像头最后收到帧距今的毫秒数；未收到过帧返回 -1（供状态上报使用）</summary>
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

        #region IDisposable

        public void Dispose()
        {
            StopAll();

            _detectionEngine.Dispose();

            foreach (var context in _processingContexts.Values)
            {
                context.Dispose();
            }
            _processingContexts.Clear();
        }

        #endregion
    }

    #region Helper Classes

    internal class FrameProcessingContext : IDisposable
    {
        public Mat InputFrame { get; }
        public Mat OutputFrame { get; }
        public Mat TempBuffer { get; }

        private DetectionResult _detectionResult;

        public FrameProcessingContext()
        {
            InputFrame = new Mat();
            OutputFrame = new Mat();
            TempBuffer = new Mat();
        }

        public DetectionResult GetDetectionResult()
        {
            _detectionResult ??= new DetectionResult();
            _detectionResult.Faces.Clear();
            _detectionResult.Motions.Clear();
            _detectionResult.QrCodes.Clear();
            _detectionResult.Timestamp = DateTime.Now;
            return _detectionResult;
        }

        public void Dispose()
        {
            InputFrame?.Dispose();
            OutputFrame?.Dispose();
            TempBuffer?.Dispose();
        }
    }

    internal class FpsCounter
    {
        private const int MaxSamples = 30;
        private static readonly double TicksPerSecond = Stopwatch.Frequency;

        private readonly Queue<long> _frameTicks = new();
        private readonly object _lock = new();

        public double Fps { get; private set; }

        public void Tick()
        {
            var tick = Stopwatch.GetTimestamp();

            lock (_lock)
            {
                _frameTicks.Enqueue(tick);

                while (_frameTicks.Count > MaxSamples)
                {
                    _frameTicks.Dequeue();
                }

                if (_frameTicks.Count >= 2)
                {
                    var elapsed = tick - _frameTicks.Peek();
                    if (elapsed > 0)
                    {
                        Fps = _frameTicks.Count * TicksPerSecond / elapsed;
                    }
                }
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                _frameTicks.Clear();
                Fps = 0;
            }
        }
    }

    #endregion
}