using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using OpenCvSharp;
using OpenCvSharp.Dnn;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Base;

namespace ThisDLL.Infrastructure.CV.Modules
{
    public class ObjectDetectionModule : BaseCVModule
    {
        private const int MaxDetections = 100;
        private const float DefaultConfidenceThreshold = 0.5f;
        private const float DefaultNmsThreshold = 0.4f;
        private static readonly Scalar BoxColor = Scalar.Green;
        private static readonly Scalar TextColor = Scalar.White;

        public override string ModuleName => "ObjectDetection";
        public override CVModuleType ModuleType => CVModuleType.ObjectDetection;

        private Net _net;
        private string[] _classNames;
        private Mat _blobBuffer;
        private Size _inputSize;

        public ObjectDetectionModule(Logger logger) : base(logger) { }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;
                var opts = options.ObjectDetection;

                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var modelPath = opts.ModelPath ?? Path.Combine(baseDir, "config", "models", "yolov4.onnx");

                if (!File.Exists(modelPath))
                {
                    var alternativePaths = new[]
                    {
                        Path.Combine(baseDir, "yolov4.onnx"),
                        Path.Combine(baseDir, "config", "yolov4.weights"),
                        Path.Combine(baseDir, "config", "yolov3.weights")
                    };

                    foreach (var altPath in alternativePaths)
                    {
                        if (File.Exists(altPath))
                        {
                            modelPath = altPath;
                            break;
                        }
                    }
                }

                if (!File.Exists(modelPath))
                {
                    LogWarning("Object detection model not found. Please download YOLO model.");
                    LogWarning("Recommended: yolov4.onnx or yolov4.weights");
                    _initialized = false;
                    return false;
                }

                if (modelPath.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                {
                    _net = Net.ReadNetFromONNX(modelPath);
                }
                else
                {
                    var configPath = opts.ConfigPath;
                    if (string.IsNullOrEmpty(configPath))
                    {
                        configPath = modelPath.Replace(".weights", ".cfg");
                    }

                    _net = Net.ReadNetFromDarknet(configPath, modelPath);
                }

                _net.SetPreferableBackend(Backend.OPENCV);
                _net.SetPreferableTarget(Target.CPU);

                LoadClassNames(baseDir, opts.NamesPath);

                _inputSize = new Size(opts.InputWidth > 0 ? opts.InputWidth : 416, 
                                      opts.InputHeight > 0 ? opts.InputHeight : 416);

                _initialized = true;
                LogInfo($"Object detection module initialized from {modelPath}");
                return true;
            }
            catch (Exception ex)
            {
                LogError("Failed to initialize", ex);
                return false;
            }
        }

        private void LoadClassNames(string baseDir, string namesPath)
        {
            var defaultNamesPath = Path.Combine(baseDir, "config", "coco.names");
            var path = !string.IsNullOrEmpty(namesPath) ? namesPath : defaultNamesPath;

            if (!File.Exists(path))
            {
                path = Path.Combine(baseDir, "coco.names");
            }

            if (File.Exists(path))
            {
                _classNames = File.ReadAllLines(path);
                LogInfo($"Loaded {_classNames.Length} class names from {path}");
            }
            else
            {
                _classNames = Array.Empty<string>();
                LogWarning("Class names file not found. Using generic labels.");
            }
        }

        public override CVModuleResult Process(Mat input)
        {
            var sw = Stopwatch.StartNew();
            var result = new ObjectDetectionResult
            {
                ModuleType = ModuleName,
                Success = true
            };

            try
            {
                if (_net == null || input.Empty())
                {
                    result.Success = false;
                    result.Message = "Network not initialized or empty input";
                    return result;
                }

                var opts = Options.ObjectDetection;
                var confThreshold = opts.ConfidenceThreshold > 0 ? opts.ConfidenceThreshold : DefaultConfidenceThreshold;
                var nmsThreshold = opts.NmsThreshold > 0 ? opts.NmsThreshold : DefaultNmsThreshold;

                _blobBuffer ??= new Mat();
                var blob = CvDnn.BlobFromImage(input, 1.0 / 255.0, _inputSize, new Scalar(0, 0, 0), true, false);
                _net.SetInput(blob);

                var outputLayers = GetOutputLayerNames();
                var outputs = new List<Mat>();
                foreach (var layerName in outputLayers)
                {
                    outputs.Add(_net.Forward(layerName));
                }

                var detections = ProcessOutputs(outputs.ToArray(), input.Size(), confThreshold);
                var filteredDetections = ApplyNMS(detections, nmsThreshold);

                DrawDetections(input, filteredDetections);

                result.Objects = filteredDetections;
                result.Data["detectionCount"] = filteredDetections.Count;
                result.Message = $"Detected {filteredDetections.Count} objects";

                foreach (var output in outputs)
                {
                    output.Dispose();
                }
                blob.Dispose();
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

        private string[] GetOutputLayerNames()
        {
            var layers = _net.GetUnconnectedOutLayersNames();
            return layers;
        }

        private List<DetectedObject> ProcessOutputs(Mat[] outputs, Size imageSize, float confThreshold)
        {
            var detections = new List<DetectedObject>();

            foreach (var output in outputs)
            {
                var dims = output.Dims;
                int numDetections = 0;
                int numValues = 0;

                if (dims == 3)
                {
                    numDetections = output.Size(1);
                    numValues = output.Size(2);
                }
                else if (dims == 2)
                {
                    numDetections = output.Size(0);
                    numValues = output.Size(1);
                }
                else
                {
                    continue;
                }

                for (int i = 0; i < numDetections && detections.Count < MaxDetections; i++)
                {
                    float confidence = 0;
                    int classId = 0;

                    if (numValues >= 5)
                    {
                        for (int c = 5; c < numValues; c++)
                        {
                            var score = output.Get<float>(dims == 3 ? new[] { 0, i, c } : new[] { i, c });
                            if (score > confidence)
                            {
                                confidence = score;
                                classId = c - 5;
                            }
                        }
                    }

                    if (confidence >= confThreshold)
                    {
                        float centerX, centerY, width, height;

                        if (dims == 3)
                        {
                            centerX = output.Get<float>(new[] { 0, i, 0 }) * imageSize.Width;
                            centerY = output.Get<float>(new[] { 0, i, 1 }) * imageSize.Height;
                            width = output.Get<float>(new[] { 0, i, 2 }) * imageSize.Width;
                            height = output.Get<float>(new[] { 0, i, 3 }) * imageSize.Height;
                        }
                        else
                        {
                            centerX = output.Get<float>(new[] { i, 0 }) * imageSize.Width;
                            centerY = output.Get<float>(new[] { i, 1 }) * imageSize.Height;
                            width = output.Get<float>(new[] { i, 2 }) * imageSize.Width;
                            height = output.Get<float>(new[] { i, 3 }) * imageSize.Height;
                        }

                        detections.Add(new DetectedObject
                        {
                            X = (int)(centerX - width / 2),
                            Y = (int)(centerY - height / 2),
                            Width = (int)width,
                            Height = (int)height,
                            ClassId = classId,
                            ClassName = classId < _classNames.Length ? _classNames[classId] : $"Class_{classId}",
                            Confidence = confidence
                        });
                    }
                }
            }

            return detections;
        }

        private static List<DetectedObject> ApplyNMS(List<DetectedObject> detections, float nmsThreshold)
        {
            if (detections.Count == 0) return detections;

            var boxes = new Rect[detections.Count];
            var scores = new float[detections.Count];

            for (int i = 0; i < detections.Count; i++)
            {
                boxes[i] = new Rect(detections[i].X, detections[i].Y, detections[i].Width, detections[i].Height);
                scores[i] = detections[i].Confidence;
            }

            CvDnn.NMSBoxes(boxes, scores, 0.1f, nmsThreshold, out int[] indices);

            var result = new List<DetectedObject>();
            foreach (var idx in indices)
            {
                result.Add(detections[idx]);
            }

            return result;
        }

        private void DrawDetections(Mat input, List<DetectedObject> detections)
        {
            foreach (var obj in detections)
            {
                var rect = new Rect(obj.X, obj.Y, obj.Width, obj.Height);
                Cv2.Rectangle(input, rect, BoxColor, 2);

                var label = $"{obj.ClassName}: {obj.Confidence:F2}";
                int baseline;
                var labelSize = Cv2.GetTextSize(label, HersheyFonts.HersheySimplex, 0.5, 1, out baseline);

                var top = Math.Max(obj.Y, labelSize.Height);
                Cv2.Rectangle(input, new Point(obj.X, top - labelSize.Height - 5),
                    new Point(obj.X + labelSize.Width, top), BoxColor, -1);
                Cv2.PutText(input, label, new Point(obj.X, top - 3),
                    HersheyFonts.HersheySimplex, 0.5, TextColor, 1);
            }
        }

        public override void Dispose()
        {
            SafeDispose(_net);
            SafeDispose(_blobBuffer);
            base.Dispose();
        }
    }
}
