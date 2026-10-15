using System.Collections.Concurrent;
using OpenCvSharp;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Camera.Engine
{
    /// <summary>
    /// 检测引擎：人脸/眼睛级联 + 二维码检测器 + 运动检测的帧间状态（前一帧缓存）。
    /// 自 CameraDeviceHandler 拆出，供 Legacy 与 Plugin 两个引擎共用（消除重复实现）。
    /// </summary>
    internal sealed class DetectionEngine : IDisposable
    {
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<string, Mat> _previousFrames = new();
        private readonly object _cascadeLock = new();

        private CascadeClassifier _faceCascade;
        private CascadeClassifier _eyeCascade;
        private QRCodeDetector _qrDetector;
        private bool _detectorsInitialized;

        public DetectionEngine(Logger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            InitializeDetectors();
        }

        private void InitializeDetectors()
        {
            if (_detectorsInitialized) return;

            try
            {
                var baseDir = AppContext.BaseDirectory;

                var faceCascadePath = FindCascadeFile(baseDir, "haarcascade_frontalface_default.xml");
                var eyeCascadePath = FindCascadeFile(baseDir, "haarcascade_eye.xml");

                if (faceCascadePath != null)
                {
                    _faceCascade = new CascadeClassifier(faceCascadePath);
                    _logger.Info($"[DetectionEngine] Face cascade loaded from {faceCascadePath}");
                }
                else
                {
                    // 缺失即显式告警（列出候选路径）：避免「开关打开但没有检出」这种静默失败
                    _logger.Warning($"[DetectionEngine] 人脸级联缺失：未在 {Path.Combine(baseDir, "config", "haarcascade_frontalface_default.xml")} "
                                    + $"或 {Path.Combine(baseDir, "haarcascade_frontalface_default.xml")} 找到 haarcascade_frontalface_default.xml "
                                    + "—— 人脸检测已禁用（faceDetection 开关无效）。请检查 config 目录或改用已随包该文件的版本。");
                }

                if (eyeCascadePath != null)
                {
                    _eyeCascade = new CascadeClassifier(eyeCascadePath);
                    _logger.Info($"[DetectionEngine] Eye cascade loaded from {eyeCascadePath}");
                }
                else
                {
                    _logger.Warning("[DetectionEngine] 眼睛级联缺失（haarcascade_eye.xml）：人脸框仍可检出，但 eyeCount 恒为 0。");
                }

                _qrDetector = new QRCodeDetector();
                _detectorsInitialized = true;
                _logger.Info($"[DetectionEngine] Detectors initialized (face={FaceCascadeLoaded}, eye={EyeCascadeLoaded}, qr={QrAvailable})");
            }
            catch (Exception ex)
            {
                _logger.Warning($"[DetectionEngine] Failed to initialize detectors: {ex.Message}");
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

        /// <summary>人脸级联是否已成功加载（缺失时 faceDetection 开关无效）</summary>
        public bool FaceCascadeLoaded => _faceCascade != null;

        /// <summary>眼睛级联是否已成功加载</summary>
        public bool EyeCascadeLoaded => _eyeCascade != null;

        /// <summary>二维码检测器是否可用</summary>
        public bool QrAvailable => _qrDetector != null;

        /// <summary>按 StreamOptions 开关执行检测，结果写入 result</summary>
        public void RunDetections(FrameProcessingContext context, StreamOptions options,
            DetectionResult result, string deviceId)
        {
            // 每帧回填检测器就绪状态：接口/设置页可直接断言「级联到底加载没有」
            result.Detectors = new DetectorStatus
            {
                FaceCascadeLoaded = FaceCascadeLoaded,
                EyeCascadeLoaded = EyeCascadeLoaded,
                QrAvailable = QrAvailable,
                OverlayImageLoaded = !options.OverlayImageEnabled
                                     || OverlayImageCache.ResolvePath(options.OverlayImageName) != null
            };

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

            CascadeClassifier faceCascade;
            lock (_cascadeLock)
            {
                faceCascade = _faceCascade;
            }
            var faces = faceCascade.DetectMultiScale(context.TempBuffer, 1.1, 3);

            foreach (var face in faces)
            {
                Cv2.Rectangle(context.OutputFrame, face, CameraFramePipeline.FaceBoxColor, 2);
                Cv2.PutText(context.OutputFrame, "Face", new OpenCvSharp.Point(face.X, face.Y - 10),
                    HersheyFonts.HersheySimplex, 0.7, CameraFramePipeline.FaceBoxColor, 2);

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
                    new OpenCvSharp.Point(face.X + eye.X, face.Y + eye.Y),
                    new OpenCvSharp.Point(face.X + eye.X + eye.Width, face.Y + eye.Y + eye.Height),
                    CameraFramePipeline.EyeBoxColor, 1);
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
                    if (area <= CameraFramePipeline.MinMotionArea) continue;

                    var boundingRect = Cv2.BoundingRect(contour);
                    Cv2.Rectangle(context.OutputFrame, boundingRect, CameraFramePipeline.MotionBoxColor, 2);
                    Cv2.PutText(context.OutputFrame, "Motion", new OpenCvSharp.Point(boundingRect.X, boundingRect.Y - 10),
                        HersheyFonts.HersheySimplex, 0.5, CameraFramePipeline.MotionBoxColor, 1);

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

            var pointArray = new OpenCvSharp.Point[4];
            for (int i = 0; i < 4; i++)
            {
                pointArray[i] = new OpenCvSharp.Point((int)points[i].X, (int)points[i].Y);
            }

            Cv2.Polylines(context.OutputFrame, new[] { pointArray }, true, CameraFramePipeline.QrBoxColor, 2);
            var displayText = decoded.Length > 20 ? decoded.Substring(0, 20) + "..." : decoded;
            Cv2.PutText(context.OutputFrame, $"QR: {displayText}",
                new OpenCvSharp.Point(pointArray[0].X, pointArray[0].Y - 10),
                HersheyFonts.HersheySimplex, 0.5, CameraFramePipeline.QrBoxColor, 1);

            result.QrCodes.Add(new QrCodeInfo
            {
                Data = decoded, X = (int)points[0].X, Y = (int)points[0].Y
            });
            result.QrCodeCount = result.QrCodes.Count;
        }

        /// <summary>设备停止后清理其帧间状态</summary>
        public void CleanupDevice(string deviceId)
        {
            if (_previousFrames.TryRemove(deviceId, out var previousFrame))
            {
                previousFrame?.Dispose();
            }
        }

        public void Dispose()
        {
            _faceCascade?.Dispose();
            _eyeCascade?.Dispose();

            foreach (var frame in _previousFrames.Values)
            {
                frame?.Dispose();
            }
            _previousFrames.Clear();
        }
    }
}