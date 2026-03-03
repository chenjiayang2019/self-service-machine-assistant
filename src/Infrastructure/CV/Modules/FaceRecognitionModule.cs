using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Base;

namespace ThisDLL.Infrastructure.CV.Modules
{
    public class FaceRecognitionModule : BaseCVModule
    {
        private const int DefaultFaceSize = 112;
        private const int MaxFacesPerFrame = 50;
        private static readonly Scalar BoxColor = Scalar.Red;
        private static readonly Scalar TextColor = Scalar.Red;
        private static readonly Scalar EyeColor = Scalar.Blue;

        public override string ModuleName => "FaceRecognition";
        public override CVModuleType ModuleType => CVModuleType.FaceRecognition;

        private CascadeClassifier _faceCascade;
        private CascadeClassifier _eyeCascade;
        private readonly Dictionary<string, float[]> _knownFaces;
        private readonly Dictionary<string, string> _knownLabels;
        private readonly object _facesLock;
        private int _nextPersonId;
        private Mat _grayBuffer;
        private Mat _resizedBuffer;
        private Size _lastFrameSize;

        public FaceRecognitionModule(Logger logger) : base(logger)
        {
            _knownFaces = new Dictionary<string, float[]>();
            _knownLabels = new Dictionary<string, string>();
            _facesLock = new object();
            _nextPersonId = 1;
        }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;
                var opts = options.FaceRecognition;

                if (!LoadCascadeClassifier(opts))
                {
                    LogWarning("Face detection disabled due to missing cascade file");
                }

                LoadEyeCascade();

                _initialized = true;
                LogInfo("Face recognition module initialized");
                return true;
            }
            catch (Exception ex)
            {
                LogError("Failed to initialize", ex);
                return false;
            }
        }

        private bool LoadCascadeClassifier(FaceRecognitionOptions opts)
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var cascadePath = Path.Combine(baseDir, "config", "haarcascade_frontalface_default.xml");
            
            if (!File.Exists(cascadePath))
            {
                cascadePath = Path.Combine(baseDir, "haarcascade_frontalface_default.xml");
            }

            if (!File.Exists(cascadePath)) return false;

            _faceCascade = new CascadeClassifier(cascadePath);
            LogInfo($"Face cascade loaded from {cascadePath}");
            return true;
        }

        private void LoadEyeCascade()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var cascadePath = Path.Combine(baseDir, "config", "haarcascade_eye.xml");
            
            if (!File.Exists(cascadePath))
            {
                cascadePath = Path.Combine(baseDir, "haarcascade_eye.xml");
            }

            if (!File.Exists(cascadePath)) return;

            _eyeCascade = new CascadeClassifier(cascadePath);
            LogInfo($"Eye cascade loaded from {cascadePath}");
        }

        public override CVModuleResult Process(Mat input)
        {
            var sw = Stopwatch.StartNew();
            var result = new FaceRecognitionResult
            {
                ModuleType = ModuleName,
                Success = true
            };

            try
            {
                if (_faceCascade == null || input.Empty())
                {
                    result.Success = false;
                    result.Message = "Face cascade not initialized or empty input";
                    return result;
                }

                EnsureBuffersInitialized(input.Size());

                Cv2.CvtColor(input, _grayBuffer, ColorConversionCodes.BGR2GRAY);

                var faces = _faceCascade.DetectMultiScale(
                    _grayBuffer,
                    Options.FaceRecognition.DetectionScaleFactor,
                    Options.FaceRecognition.DetectionMinNeighbors,
                    HaarDetectionTypes.ScaleImage,
                    new Size(30, 30)
                );

                var faceCount = Math.Min(faces.Length, MaxFacesPerFrame);

                for (int i = 0; i < faceCount; i++)
                {
                    var face = faces[i];
                    var detectedFace = CreateDetectedFace(face);

                    if (_eyeCascade != null)
                    {
                        DetectEyes(input, face);
                    }

                    DrawFaceResult(input, face, detectedFace.Label);
                    result.Faces.Add(detectedFace);
                }

                result.Data["faceCount"] = result.Faces.Count;
                result.Message = $"Detected {result.Faces.Count} faces";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                LogError("Process error", ex);
            }

            sw.Stop();
            RecordProcessingTime(sw.ElapsedMilliseconds);
            result.ProcessingTimeMs = sw.ElapsedMilliseconds;
            return result;
        }

        private void EnsureBuffersInitialized(Size frameSize)
        {
            if (_lastFrameSize != frameSize)
            {
                _grayBuffer?.Dispose();
                _resizedBuffer?.Dispose();
                
                _grayBuffer = new Mat(frameSize, MatType.CV_8UC1);
                _resizedBuffer = new Mat();
                _lastFrameSize = frameSize;
            }
        }

        private static DetectedFace CreateDetectedFace(Rect face)
        {
            return new DetectedFace
            {
                X = face.X,
                Y = face.Y,
                Width = face.Width,
                Height = face.Height,
                Confidence = 1.0f
            };
        }

        private void DetectEyes(Mat input, Rect face)
        {
            try
            {
                using var faceRoi = new Mat(_grayBuffer, face);
                var eyes = _eyeCascade.DetectMultiScale(faceRoi, 1.1, 3);
                
                foreach (var eye in eyes)
                {
                    var eyeCenter = new Point(face.X + eye.X + eye.Width / 2, 
                                              face.Y + eye.Y + eye.Height / 2);
                    var radius = Math.Max(eye.Width, eye.Height) / 2;
                    Cv2.Circle(input, eyeCenter, radius, EyeColor, 2);
                }
            }
            catch
            {
            }
        }

        private static void DrawFaceResult(Mat input, Rect face, string label)
        {
            Cv2.Rectangle(input, face, BoxColor, 2);
            
            var displayLabel = string.IsNullOrEmpty(label) ? "Face" : label;
            Cv2.PutText(input, displayLabel, new Point(face.X, face.Y - 10),
                HersheyFonts.HersheySimplex, 0.7, TextColor, 2);
        }

        public void RegisterFace(string personName, Mat faceImage)
        {
            if (_faceCascade == null || faceImage == null || faceImage.Empty()) return;

            EnsureBuffersInitialized(faceImage.Size());
            Cv2.CvtColor(faceImage, _grayBuffer, ColorConversionCodes.BGR2GRAY);
            var faces = _faceCascade.DetectMultiScale(_grayBuffer, 1.1, 3);

            if (faces.Length == 0) return;

            var personId = $"person_{_nextPersonId++}";
            lock (_facesLock)
            {
                _knownLabels[personId] = personName;
            }
            LogInfo($"Registered face for {personName}");
        }

        public void ClearKnownFaces()
        {
            lock (_facesLock)
            {
                _knownFaces.Clear();
                _knownLabels.Clear();
                _nextPersonId = 1;
            }
            LogInfo("Cleared all known faces");
        }

        public int GetKnownFaceCount()
        {
            lock (_facesLock)
            {
                return _knownFaces.Count;
            }
        }

        public override void Reset()
        {
            ClearKnownFaces();
            base.Reset();
        }

        public override void Dispose()
        {
            SafeDispose(_faceCascade);
            SafeDispose(_eyeCascade);
            SafeDispose(_grayBuffer);
            SafeDispose(_resizedBuffer);
            
            lock (_facesLock)
            {
                _knownFaces.Clear();
                _knownLabels.Clear();
            }
            
            base.Dispose();
        }
    }
}
