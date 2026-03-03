using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using OpenCvSharp;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Handlers
{
    #region Data Models

    public class StreamOptions
    {
        public bool Grayscale { get; set; }
        public bool Blur { get; set; }
        public int BlurKernelSize { get; set; } = 5;
        public bool EdgeDetection { get; set; }
        public string EdgeMethod { get; set; } = "canny";
        public int CannyThreshold1 { get; set; } = 50;
        public int CannyThreshold2 { get; set; } = 150;
        public bool FaceDetection { get; set; }
        public bool MotionDetection { get; set; }
        public double MotionThreshold { get; set; } = 25;
        public bool QrCodeDetection { get; set; }
        public bool Sharpen { get; set; }
        public bool ContrastEnhance { get; set; }
        public double ContrastAlpha { get; set; } = 1.5;
        public int ContrastBeta { get; set; } = 0;
        public bool Flip { get; set; }
        public int FlipCode { get; set; } = 1;
        public bool Rotate { get; set; }
        public double RotateAngle { get; set; } = 90;
        public bool Resize { get; set; }
        public int ResizeWidth { get; set; } = 640;
        public int ResizeHeight { get; set; } = 480;
        public bool DrawTimestamp { get; set; }
        public bool DrawFps { get; set; }
        public int JpegQuality { get; set; } = 75;
        public bool HistogramEqualize { get; set; }
        public bool Sepia { get; set; }
        public bool Invert { get; set; }
        public bool Emboss { get; set; }
        public bool Dilate { get; set; }
        public bool Erode { get; set; }
        public int MorphKernelSize { get; set; } = 3;
        public bool Threshold { get; set; }
        public int ThresholdValue { get; set; } = 127;
        public string ThresholdType { get; set; } = "binary";
        public bool Contours { get; set; }
        public bool HoughLines { get; set; }
        public bool CornerDetection { get; set; }
        public bool MedianBlur { get; set; }
        public int MedianKernelSize { get; set; } = 5;
        public bool BilateralFilter { get; set; }
        public int BilateralD { get; set; } = 9;
        public int BilateralSigmaColor { get; set; } = 75;
        public int BilateralSigmaSpace { get; set; } = 75;
        public bool AdaptiveThreshold { get; set; }
        public int AdaptiveBlockSize { get; set; } = 11;
        public int AdaptiveC { get; set; } = 2;
        public bool ColorFilter { get; set; }
        public int ColorMinH { get; set; } = 0;
        public int ColorMaxH { get; set; } = 180;
        public int ColorMinS { get; set; } = 50;
        public int ColorMaxS { get; set; } = 255;
        public int ColorMinV { get; set; } = 50;
        public int ColorMaxV { get; set; } = 255;
        public bool BackgroundSubtract { get; set; }
        public bool OpticalFlow { get; set; }
        public bool CartoonEffect { get; set; }
        public bool SketchEffect { get; set; }
        public bool Watermark { get; set; }
        public string WatermarkText { get; set; } = "OpenCV";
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

    public class DetectionResult
    {
        public DateTime Timestamp { get; set; }
        public List<FaceInfo> Faces { get; set; } = new();
        public List<MotionInfo> Motions { get; set; } = new();
        public List<QrCodeInfo> QrCodes { get; set; } = new();
        public int MotionCount { get; set; }
        public int FaceCount { get; set; }
        public int QrCodeCount { get; set; }
    }

    #endregion

    public class CameraDeviceHandler : BaseDeviceHandler
    {
        #region Constants

        private const int DefaultFrameWidth = 640;
        private const int DefaultFrameHeight = 480;
        private const int DefaultBufferSize = 1;
        private const int DefaultFps = 30;
        private const int DefaultFrameIntervalMs = 8;
        private const int ThreadJoinTimeoutMs = 1000;
        private const int StatsLogIntervalSeconds = 10;
        private const double MinMotionArea = 500;
        private const int MaxDetectionResults = 100;

        private static readonly Scalar FaceBoxColor = Scalar.Red;
        private static readonly Scalar EyeBoxColor = Scalar.Blue;
        private static readonly Scalar MotionBoxColor = Scalar.Yellow;
        private static readonly Scalar QrBoxColor = Scalar.Green;
        private static readonly Scalar TextColorLight = Scalar.White;
        private static readonly Scalar TextColorDark = Scalar.Black;

        #endregion

        #region Fields

        private readonly ConcurrentDictionary<string, VideoCapture> _cameraCaptures;
        private readonly ConcurrentDictionary<string, Thread> _cameraThreads;
        private readonly ConcurrentDictionary<string, byte[]> _latestFrames;
        private readonly ConcurrentDictionary<string, DateTime> _frameTimestamps;
        private readonly ConcurrentDictionary<string, int> _frameCounters;
        private readonly ConcurrentDictionary<string, StreamOptions> _streamOptions;
        private readonly ConcurrentDictionary<string, Mat> _previousFrames;
        private readonly ConcurrentDictionary<string, DetectionResult> _detectionResults;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _captureTokens;
        private readonly ConcurrentDictionary<string, FrameProcessingContext> _processingContexts;
        
        private readonly int _frameIntervalMs;
        private readonly int _httpPort;

        private CascadeClassifier _faceCascade;
        private CascadeClassifier _eyeCascade;
        private QRCodeDetector _qrDetector;
        private readonly object _cascadeLock = new();
        private bool _detectorsInitialized;

        #endregion

        #region Properties

        public override string DeviceType => "Camera";

        #endregion

        #region Constructor

        public CameraDeviceHandler(
            Logger logger, 
            DeviceManager deviceManager,
            Dictionary<string, VideoCapture> cameraCaptures,
            Dictionary<string, Thread> cameraThreads,
            Dictionary<string, byte[]> latestFrames,
            Dictionary<string, DateTime> frameTimestamps,
            Dictionary<string, int> frameCounters,
            Dictionary<string, StreamOptions> streamOptions,
            object frameLock,
            int httpPort,
            int frameIntervalMs = DefaultFrameIntervalMs) : base(logger, deviceManager)
        {
            _cameraCaptures = new ConcurrentDictionary<string, VideoCapture>(cameraCaptures);
            _cameraThreads = new ConcurrentDictionary<string, Thread>(cameraThreads);
            _latestFrames = new ConcurrentDictionary<string, byte[]>(latestFrames);
            _frameTimestamps = new ConcurrentDictionary<string, DateTime>(frameTimestamps);
            _frameCounters = new ConcurrentDictionary<string, int>(frameCounters);
            _streamOptions = new ConcurrentDictionary<string, StreamOptions>(streamOptions);
            _previousFrames = new ConcurrentDictionary<string, Mat>();
            _detectionResults = new ConcurrentDictionary<string, DetectionResult>();
            _captureTokens = new ConcurrentDictionary<string, CancellationTokenSource>();
            _processingContexts = new ConcurrentDictionary<string, FrameProcessingContext>();
            _httpPort = httpPort;
            _frameIntervalMs = frameIntervalMs;
            
            InitializeDetectors();
        }

        #endregion

        #region Detector Initialization

        private void InitializeDetectors()
        {
            if (_detectorsInitialized) return;
            
            try
            {
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                
                var faceCascadePath = FindCascadeFile(baseDir, "haarcascade_frontalface_default.xml");
                var eyeCascadePath = FindCascadeFile(baseDir, "haarcascade_eye.xml");
                
                if (faceCascadePath != null)
                {
                    _faceCascade = new CascadeClassifier(faceCascadePath);
                    LogInfo($"Face cascade loaded from {faceCascadePath}");
                }
                
                if (eyeCascadePath != null)
                {
                    _eyeCascade = new CascadeClassifier(eyeCascadePath);
                    LogInfo($"Eye cascade loaded from {eyeCascadePath}");
                }
                
                _qrDetector = new QRCodeDetector();
                _detectorsInitialized = true;
                LogInfo("Detectors initialized");
            }
            catch (Exception ex)
            {
                LogWarning($"Failed to initialize detectors: {ex.Message}");
            }
        }

        private static string FindCascadeFile(string baseDir, string fileName)
        {
            var paths = new[]
            {
                Path.Combine(baseDir, "config", fileName),
                Path.Combine(baseDir, fileName),
            };

            foreach (var path in paths)
            {
                if (File.Exists(path)) return path;
            }

            return null;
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
                    
                    ProcessFrame(context, options, fpsCounter.Fps, deviceId);
                    
                    var bytes = EncodeFrame(context.OutputFrame, options.JpegQuality);
                    
                    if (bytes != null && bytes.Length > 0)
                    {
                        UpdateFrameData(deviceId, bytes, ref frameCount);
                        
                        if (ShouldLogStats(lastLogTime))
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

        #region Frame Processing

        private void ProcessFrame(FrameProcessingContext context, StreamOptions options, double fps, string deviceId)
        {
            context.InputFrame.CopyTo(context.OutputFrame);
            var detectionResult = context.GetDetectionResult();
            
            try
            {
                ApplyGeometricTransforms(context, options);
                ApplyColorTransforms(context, options);
                ApplyFilters(context, options);
                ApplyMorphologicalOps(context.OutputFrame, options);
                ApplyThresholdOps(context, options);
                ApplyEffects(context, options);
                ApplyEdgeDetection(context, options);
                ApplyFeatureDetection(context, options);
                
                RunDetections(context, options, detectionResult, deviceId);
                DrawOverlays(context.OutputFrame, options, fps);
                
                _detectionResults[deviceId] = detectionResult;
            }
            catch (Exception ex)
            {
                LogWarning($"ProcessFrame error: {ex.Message}");
            }
        }

        private void ApplyGeometricTransforms(FrameProcessingContext context, StreamOptions options)
        {
            if (options.Resize && options.ResizeWidth > 0 && options.ResizeHeight > 0)
            {
                Cv2.Resize(context.OutputFrame, context.TempBuffer, new Size(options.ResizeWidth, options.ResizeHeight));
                SwapBuffers(context);
            }
            
            if (options.Flip)
            {
                var flipMode = options.FlipCode switch
                {
                    0 => FlipMode.X,
                    -1 => FlipMode.XY,
                    _ => FlipMode.Y
                };
                Cv2.Flip(context.OutputFrame, context.TempBuffer, flipMode);
                SwapBuffers(context);
            }
            
            if (options.Rotate && options.RotateAngle != 0)
            {
                var center = new Point2f(context.OutputFrame.Cols / 2f, context.OutputFrame.Rows / 2f);
                using var rotationMatrix = Cv2.GetRotationMatrix2D(center, options.RotateAngle, 1.0);
                Cv2.WarpAffine(context.OutputFrame, context.TempBuffer, rotationMatrix, context.OutputFrame.Size());
                SwapBuffers(context);
            }
        }

        private void ApplyColorTransforms(FrameProcessingContext context, StreamOptions options)
        {
            if (options.Grayscale)
            {
                Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
                Cv2.CvtColor(context.TempBuffer, context.OutputFrame, ColorConversionCodes.GRAY2BGR);
            }
            
            if (options.HistogramEqualize && context.OutputFrame.Channels() == 3)
            {
                ApplyHistogramEqualization(context.OutputFrame, context.TempBuffer);
            }
            
            if (options.ContrastEnhance)
            {
                context.OutputFrame.ConvertTo(context.OutputFrame, -1, options.ContrastAlpha, options.ContrastBeta);
            }
            
            if (options.Invert)
            {
                Cv2.BitwiseNot(context.OutputFrame, context.OutputFrame);
            }
        }

        private static void ApplyHistogramEqualization(Mat output, Mat tempBuffer)
        {
            Cv2.CvtColor(output, tempBuffer, ColorConversionCodes.BGR2YUV);
            var channels = Cv2.Split(tempBuffer);
            Cv2.EqualizeHist(channels[0], channels[0]);
            Cv2.Merge(channels, tempBuffer);
            Cv2.CvtColor(tempBuffer, output, ColorConversionCodes.YUV2BGR);
            foreach (var ch in channels) ch.Dispose();
        }

        private void ApplyFilters(FrameProcessingContext context, StreamOptions options)
        {
            if (options.Blur)
            {
                var ksize = options.BlurKernelSize | 1;
                Cv2.GaussianBlur(context.OutputFrame, context.TempBuffer, new Size(ksize, ksize), 0);
                SwapBuffers(context);
            }
            
            if (options.MedianBlur)
            {
                var ksize = options.MedianKernelSize | 1;
                Cv2.MedianBlur(context.OutputFrame, context.TempBuffer, ksize);
                SwapBuffers(context);
            }
            
            if (options.BilateralFilter)
            {
                Cv2.BilateralFilter(context.OutputFrame, context.TempBuffer, options.BilateralD, 
                    options.BilateralSigmaColor, options.BilateralSigmaSpace);
                SwapBuffers(context);
            }
            
            if (options.Sharpen)
            {
                ApplyKernelFilter(context, new float[,]
                {
                    { 0, -1, 0 },
                    { -1, 5, -1 },
                    { 0, -1, 0 }
                });
            }
            
            if (options.Emboss)
            {
                ApplyKernelFilter(context, new float[,]
                {
                    { -2, -1, 0 },
                    { -1, 1, 1 },
                    { 0, 1, 2 }
                });
            }
            
            if (options.Sepia)
            {
                using var kernel = Mat.FromArray(new float[,]
                {
                    { 0.272f, 0.534f, 0.131f },
                    { 0.349f, 0.686f, 0.168f },
                    { 0.393f, 0.769f, 0.189f }
                });
                Cv2.Transform(context.OutputFrame, context.TempBuffer, kernel);
                SwapBuffers(context);
            }
        }

        private void ApplyKernelFilter(FrameProcessingContext context, float[,] kernel)
        {
            using var kernelMat = Mat.FromArray(kernel);
            Cv2.Filter2D(context.OutputFrame, context.TempBuffer, -1, kernelMat);
            SwapBuffers(context);
        }

        private void ApplyMorphologicalOps(Mat output, StreamOptions options)
        {
            if (!options.Erode && !options.Dilate) return;

            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, 
                new Size(options.MorphKernelSize, options.MorphKernelSize));
            
            if (options.Erode) Cv2.Erode(output, output, kernel);
            if (options.Dilate) Cv2.Dilate(output, output, kernel);
        }

        private void ApplyThresholdOps(FrameProcessingContext context, StreamOptions options)
        {
            if (options.Threshold)
            {
                Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
                var threshType = ParseThresholdType(options.ThresholdType);
                Cv2.Threshold(context.TempBuffer, context.TempBuffer, options.ThresholdValue, 255, threshType);
                Cv2.CvtColor(context.TempBuffer, context.OutputFrame, ColorConversionCodes.GRAY2BGR);
            }
            
            if (options.AdaptiveThreshold)
            {
                Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
                Cv2.AdaptiveThreshold(context.TempBuffer, context.TempBuffer, 255, 
                    AdaptiveThresholdTypes.GaussianC, ThresholdTypes.Binary, 
                    options.AdaptiveBlockSize | 1, options.AdaptiveC);
                Cv2.CvtColor(context.TempBuffer, context.OutputFrame, ColorConversionCodes.GRAY2BGR);
            }
        }

        private static ThresholdTypes ParseThresholdType(string type)
        {
            return type?.ToLower() switch
            {
                "binary_inv" => ThresholdTypes.BinaryInv,
                "trunc" => ThresholdTypes.Trunc,
                "tozero" => ThresholdTypes.Tozero,
                "otsu" => ThresholdTypes.Otsu,
                _ => ThresholdTypes.Binary
            };
        }

        private void ApplyEffects(FrameProcessingContext context, StreamOptions options)
        {
            if (options.ColorFilter)
            {
                Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2HSV);
                using var mask = new Mat();
                Cv2.InRange(context.TempBuffer, 
                    new Scalar(options.ColorMinH, options.ColorMinS, options.ColorMinV),
                    new Scalar(options.ColorMaxH, options.ColorMaxS, options.ColorMaxV), 
                    mask);
                Cv2.BitwiseAnd(context.OutputFrame, context.OutputFrame, context.TempBuffer, mask);
                SwapBuffers(context);
            }
            
            if (options.CartoonEffect)
            {
                ApplyCartoonEffect(context);
            }
            
            if (options.SketchEffect)
            {
                ApplySketchEffect(context);
            }
        }

        private static void ApplyCartoonEffect(FrameProcessingContext context)
        {
            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            Cv2.MedianBlur(context.TempBuffer, context.TempBuffer, 7);
            Cv2.AdaptiveThreshold(context.TempBuffer, context.TempBuffer, 255, 
                AdaptiveThresholdTypes.MeanC, ThresholdTypes.Binary, 9, 9);
            Cv2.CvtColor(context.TempBuffer, context.TempBuffer, ColorConversionCodes.GRAY2BGR);
            using var color = new Mat();
            Cv2.BilateralFilter(context.OutputFrame, color, 9, 300, 300);
            Cv2.BitwiseAnd(color, context.TempBuffer, context.OutputFrame);
        }

        private static void ApplySketchEffect(FrameProcessingContext context)
        {
            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            Cv2.GaussianBlur(context.TempBuffer, context.TempBuffer, new Size(21, 21), 0);
            Cv2.CvtColor(context.OutputFrame, context.OutputFrame, ColorConversionCodes.BGR2GRAY);
            Cv2.Divide(context.OutputFrame, context.TempBuffer, context.OutputFrame, 256);
            Cv2.CvtColor(context.OutputFrame, context.OutputFrame, ColorConversionCodes.GRAY2BGR);
        }

        private void ApplyEdgeDetection(FrameProcessingContext context, StreamOptions options)
        {
            if (!options.EdgeDetection) return;

            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            
            switch (options.EdgeMethod?.ToLower())
            {
                case "sobel":
                    ApplySobelEdgeDetection(context.TempBuffer);
                    break;
                case "laplacian":
                    Cv2.Laplacian(context.TempBuffer, context.TempBuffer, MatType.CV_8U);
                    break;
                default:
                    Cv2.Canny(context.TempBuffer, context.TempBuffer, options.CannyThreshold1, options.CannyThreshold2);
                    break;
            }
            
            Cv2.CvtColor(context.TempBuffer, context.OutputFrame, ColorConversionCodes.GRAY2BGR);
        }

        private static void ApplySobelEdgeDetection(Mat tempBuffer)
        {
            using var sobelX = new Mat();
            using var sobelY = new Mat();
            Cv2.Sobel(tempBuffer, sobelX, MatType.CV_16S, 1, 0);
            Cv2.Sobel(tempBuffer, sobelY, MatType.CV_16S, 0, 1);
            Cv2.ConvertScaleAbs(sobelX, sobelX);
            Cv2.ConvertScaleAbs(sobelY, sobelY);
            Cv2.AddWeighted(sobelX, 0.5, sobelY, 0.5, 0, tempBuffer);
        }

        private void ApplyFeatureDetection(FrameProcessingContext context, StreamOptions options)
        {
            if (options.Contours)
            {
                Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
                Cv2.Threshold(context.TempBuffer, context.TempBuffer, 127, 255, ThresholdTypes.Binary);
                Cv2.FindContours(context.TempBuffer, out var contours, out _, 
                    RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                Cv2.DrawContours(context.OutputFrame, contours, -1, Scalar.Red, 2);
            }
            
            if (options.HoughLines)
            {
                ApplyHoughLines(context.OutputFrame, context.TempBuffer);
            }
            
            if (options.CornerDetection)
            {
                ApplyCornerDetection(context.OutputFrame, context.TempBuffer);
            }
        }

        private static void ApplyHoughLines(Mat output, Mat tempBuffer)
        {
            Cv2.CvtColor(output, tempBuffer, ColorConversionCodes.BGR2GRAY);
            Cv2.Canny(tempBuffer, tempBuffer, 50, 150);
            var lines = Cv2.HoughLinesP(tempBuffer, 1, Math.PI / 180, 50, 50, 10);
            if (lines == null) return;
            
            foreach (var line in lines)
            {
                Cv2.Line(output, line.P1.X, line.P1.Y, line.P2.X, line.P2.Y, Scalar.Green, 2);
            }
        }

        private static void ApplyCornerDetection(Mat output, Mat tempBuffer)
        {
            Cv2.CvtColor(output, tempBuffer, ColorConversionCodes.BGR2GRAY);
            using var corners = new Mat();
            Cv2.CornerHarris(tempBuffer, corners, 2, 3, 0.04);
            Cv2.Normalize(corners, corners, 0, 255, NormTypes.MinMax);
            Cv2.ConvertScaleAbs(corners, corners);
            
            var indexer = corners.GetGenericIndexer<byte>();
            for (int y = 0; y < corners.Rows; y++)
            {
                for (int x = 0; x < corners.Cols; x++)
                {
                    if (indexer[y, x] > 200)
                    {
                        Cv2.Circle(output, new Point(x, y), 3, Scalar.Blue, -1);
                    }
                }
            }
        }

        #endregion

        #region Detection Methods

        private void RunDetections(FrameProcessingContext context, StreamOptions options, 
            DetectionResult result, string deviceId)
        {
            if (options.FaceDetection && _faceCascade != null)
            {
                RunFaceDetection(context, result);
            }
            
            if (options.MotionDetection)
            {
                RunMotionDetection(context, options, result, deviceId);
            }
            
            if (options.QrCodeDetection && _qrDetector != null)
            {
                RunQrCodeDetection(context, result);
            }
        }

        private void RunFaceDetection(FrameProcessingContext context, DetectionResult result)
        {
            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            var faces = _faceCascade.DetectMultiScale(context.TempBuffer, 1.1, 3);
            
            foreach (var face in faces)
            {
                Cv2.Rectangle(context.OutputFrame, face, FaceBoxColor, 2);
                Cv2.PutText(context.OutputFrame, "Face", new Point(face.X, face.Y - 10), 
                    HersheyFonts.HersheySimplex, 0.7, FaceBoxColor, 2);
                
                int eyeCount = DetectEyes(context.TempBuffer, context.OutputFrame, face);
                
                result.Faces.Add(new FaceInfo
                {
                    X = face.X, Y = face.Y, Width = face.Width, Height = face.Height, 
                    EyeCount = eyeCount
                });
            }
            result.FaceCount = result.Faces.Count;
        }

        private int DetectEyes(Mat gray, Mat output, Rect face)
        {
            if (_eyeCascade == null) return 0;
            
            using var faceRoi = new Mat(gray, face);
            var eyes = _eyeCascade.DetectMultiScale(faceRoi);
            
            foreach (var eye in eyes)
            {
                Cv2.Rectangle(output, 
                    new Rect(face.X + eye.X, face.Y + eye.Y, eye.Width, eye.Height), 
                    EyeBoxColor, 1);
            }
            
            return eyes.Length;
        }

        private void RunMotionDetection(FrameProcessingContext context, StreamOptions options, 
            DetectionResult result, string deviceId)
        {
            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            Cv2.GaussianBlur(context.TempBuffer, context.TempBuffer, new Size(21, 21), 0);
            
            if (_previousFrames.TryGetValue(deviceId, out var previousFrame) && 
                previousFrame != null && !previousFrame.Empty())
            {
                using var diff = new Mat();
                Cv2.Absdiff(previousFrame, context.TempBuffer, diff);
                Cv2.Threshold(diff, diff, options.MotionThreshold, 255, ThresholdTypes.Binary);
                Cv2.Dilate(diff, diff, null);
                
                Cv2.FindContours(diff, out var contours, out _, 
                    RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                
                foreach (var contour in contours)
                {
                    var area = Cv2.ContourArea(contour);
                    if (area <= MinMotionArea) continue;

                    var boundingRect = Cv2.BoundingRect(contour);
                    Cv2.Rectangle(context.OutputFrame, boundingRect, MotionBoxColor, 2);
                    Cv2.PutText(context.OutputFrame, "Motion", new Point(boundingRect.X, boundingRect.Y - 10),
                        HersheyFonts.HersheySimplex, 0.5, MotionBoxColor, 1);
                    
                    result.Motions.Add(new MotionInfo
                    {
                        X = boundingRect.X, Y = boundingRect.Y,
                        Width = boundingRect.Width, Height = boundingRect.Height, Area = area
                    });
                }
                result.MotionCount = result.Motions.Count;
            }
            
            UpdatePreviousFrame(deviceId, context.TempBuffer);
        }

        private void UpdatePreviousFrame(string deviceId, Mat frame)
        {
            var newPrevious = frame.Clone();
            _previousFrames.AddOrUpdate(deviceId, newPrevious, (_, old) =>
            {
                old?.Dispose();
                return newPrevious;
            });
        }

        private void RunQrCodeDetection(FrameProcessingContext context, DetectionResult result)
        {
            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2GRAY);
            
            var decoded = _qrDetector.DetectAndDecode(context.TempBuffer, out var points);
            
            if (string.IsNullOrEmpty(decoded) || points == null || points.Length < 4) return;

            var pointArray = new Point[4];
            for (int i = 0; i < 4; i++)
            {
                pointArray[i] = new Point((int)points[i].X, (int)points[i].Y);
            }
            
            Cv2.Polylines(context.OutputFrame, new[] { pointArray }, true, QrBoxColor, 2);
            var displayText = decoded.Length > 20 ? decoded.Substring(0, 20) + "..." : decoded;
            Cv2.PutText(context.OutputFrame, $"QR: {displayText}", 
                new Point(pointArray[0].X, pointArray[0].Y - 10),
                HersheyFonts.HersheySimplex, 0.5, QrBoxColor, 1);
            
            result.QrCodes.Add(new QrCodeInfo
            {
                Data = decoded, X = (int)points[0].X, Y = (int)points[0].Y
            });
            result.QrCodeCount = result.QrCodes.Count;
        }

        #endregion

        #region Overlay Drawing

        private void DrawOverlays(Mat output, StreamOptions options, double fps)
        {
            if (options.DrawTimestamp)
            {
                DrawTimestamp(output);
            }
            
            if (options.DrawFps)
            {
                DrawFps(output, fps);
            }
            
            if (options.Watermark && !string.IsNullOrEmpty(options.WatermarkText))
            {
                DrawWatermark(output, options.WatermarkText);
            }
        }

        private static void DrawTimestamp(Mat output)
        {
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            Cv2.PutText(output, timestamp, new Point(10, 30), 
                HersheyFonts.HersheySimplex, 0.6, TextColorLight, 2);
            Cv2.PutText(output, timestamp, new Point(10, 30), 
                HersheyFonts.HersheySimplex, 0.6, TextColorDark, 1);
        }

        private static void DrawFps(Mat output, double fps)
        {
            var fpsText = $"FPS: {fps:F1}";
            Cv2.PutText(output, fpsText, new Point(10, output.Rows - 10), 
                HersheyFonts.HersheySimplex, 0.6, TextColorLight, 2);
            Cv2.PutText(output, fpsText, new Point(10, output.Rows - 10), 
                HersheyFonts.HersheySimplex, 0.6, TextColorDark, 1);
        }

        private static void DrawWatermark(Mat output, string text)
        {
            var font = HersheyFonts.HersheySimplex;
            const double fontSize = 0.8;
            const int thickness = 2;
            var textSize = Cv2.GetTextSize(text, font, fontSize, thickness, out _);
            var textX = output.Cols - textSize.Width - 15;
            var textY = output.Rows - 15;
            
            Cv2.PutText(output, text, new Point(textX, textY), font, fontSize, 
                new Scalar(128, 128, 128, 128), thickness + 1);
            Cv2.PutText(output, text, new Point(textX, textY), font, fontSize, 
                TextColorLight, thickness);
        }

        #endregion

        #region Helper Methods

        private static void SwapBuffers(FrameProcessingContext context)
        {
            context.TempBuffer.CopyTo(context.OutputFrame);
        }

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

        private static byte[] EncodeFrame(Mat frame, int quality)
        {
            var encodeParams = new ImageEncodingParam(ImwriteFlags.JpegQuality, quality);
            return frame.ToBytes(".jpg", encodeParams);
        }

        private void UpdateFrameData(string deviceId, byte[] bytes, ref int frameCount)
        {
            _latestFrames[deviceId] = bytes;
            _frameTimestamps[deviceId] = DateTime.Now;
            _frameCounters[deviceId] = ++frameCount;
        }

        private static bool ShouldLogStats(DateTime lastLogTime)
        {
            return (DateTime.Now - lastLogTime).TotalSeconds >= StatsLogIntervalSeconds;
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
            
            if (_previousFrames.TryRemove(deviceId, out var previousFrame))
            {
                previousFrame?.Dispose();
            }
            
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

        #endregion

        #region IDisposable

        public void Dispose()
        {
            StopAll();
            
            _faceCascade?.Dispose();
            _eyeCascade?.Dispose();
            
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
