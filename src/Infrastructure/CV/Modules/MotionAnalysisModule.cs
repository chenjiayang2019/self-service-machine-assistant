using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Base;

namespace ThisDLL.Infrastructure.CV.Modules
{
    public class MotionAnalysisModule : BaseCVModule
    {
        private const int DefaultMinArea = 500;
        private const int GaussianKernelSize = 5;
        private const int MorphKernelSize = 3;
        private const int MorphKernelSizeLarge = 5;
        private static readonly Scalar MotionBoxColor = Scalar.Green;
        private static readonly Scalar FlowColor = Scalar.Magenta;

        public override string ModuleName => "MotionAnalysis";
        public override CVModuleType ModuleType => CVModuleType.BackgroundSubtraction;

        private BackgroundSubtractorMOG2 _bgSubtractor;
        private Mat _previousGray;
        private Mat _grayBuffer;
        private Mat _fgMaskBuffer;
        private Mat _morphKernel;
        private Mat _morphKernelLarge;
        private bool _enableOpticalFlow;
        private int _frameCount;

        public MotionAnalysisModule(Logger logger) : base(logger) { }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;
                var opts = options.BackgroundSubtraction;

                _bgSubtractor = BackgroundSubtractorMOG2.Create(
                    opts.History,
                    opts.VarThreshold,
                    opts.DetectShadows
                );

                _enableOpticalFlow = options.OpticalFlow != null;
                
                _morphKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, 
                    new Size(MorphKernelSize, MorphKernelSize));
                _morphKernelLarge = Cv2.GetStructuringElement(MorphShapes.Ellipse, 
                    new Size(MorphKernelSizeLarge, MorphKernelSizeLarge));

                _initialized = true;
                LogInfo($"Motion analysis module initialized (OpticalFlow: {_enableOpticalFlow})");
                return true;
            }
            catch (Exception ex)
            {
                LogError("Failed to initialize", ex);
                return false;
            }
        }

        public override CVModuleResult Process(Mat input)
        {
            var sw = Stopwatch.StartNew();
            var result = new MotionDetectionResult
            {
                ModuleType = ModuleName,
                Success = true
            };

            try
            {
                if (input.Empty())
                {
                    result.Success = false;
                    result.Message = "Empty input image";
                    return result;
                }

                PrepareBuffers(input);
                
                Cv2.CvtColor(input, _grayBuffer, ColorConversionCodes.BGR2GRAY);
                Cv2.GaussianBlur(_grayBuffer, _grayBuffer, new Size(GaussianKernelSize, GaussianKernelSize), 0);

                ApplyBackgroundSubtraction(result);
                
                var motionRegions = DetectMotionRegions(result);
                
                if (_enableOpticalFlow && _previousGray != null)
                {
                    ProcessOpticalFlow(motionRegions);
                }

                DrawMotionRegions(input, motionRegions);

                result.MotionRegions = motionRegions;
                result.Data["regionCount"] = motionRegions.Count;
                result.Data["totalPixels"] = result.TotalMotionPixels;
                result.Message = $"Detected {motionRegions.Count} motion regions";

                UpdatePreviousFrame();
                _frameCount++;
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

        private void PrepareBuffers(Mat input)
        {
            _grayBuffer ??= new Mat();
            _fgMaskBuffer ??= new Mat();
            
            if (_grayBuffer.Size() != input.Size())
            {
                _grayBuffer.Create(input.Size(), MatType.CV_8UC1);
                _fgMaskBuffer.Create(input.Size(), MatType.CV_8UC1);
            }
        }

        private void ApplyBackgroundSubtraction(MotionDetectionResult result)
        {
            var opts = Options.BackgroundSubtraction;
            var learningRate = opts.LearningRate;

            _bgSubtractor.Apply(_grayBuffer, _fgMaskBuffer, learningRate);

            if (opts.DetectShadows)
            {
                Cv2.Threshold(_fgMaskBuffer, _fgMaskBuffer, 200, 255, ThresholdTypes.Binary);
            }

            Cv2.MorphologyEx(_fgMaskBuffer, _fgMaskBuffer, MorphTypes.Open, _morphKernel);
            Cv2.MorphologyEx(_fgMaskBuffer, _fgMaskBuffer, MorphTypes.Close, _morphKernelLarge);

            result.TotalMotionPixels = Cv2.CountNonZero(_fgMaskBuffer);
        }

        private List<MotionRegion> DetectMotionRegions(MotionDetectionResult result)
        {
            var regions = new List<MotionRegion>();
            var minArea = Options.BackgroundSubtraction.MinArea;
            if (minArea <= 0) minArea = DefaultMinArea;

            Cv2.FindContours(_fgMaskBuffer, out var contours, out _, 
                RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            foreach (var contour in contours)
            {
                var area = Cv2.ContourArea(contour);
                if (area <= minArea) continue;

                var boundingRect = Cv2.BoundingRect(contour);
                
                regions.Add(new MotionRegion
                {
                    X = boundingRect.X,
                    Y = boundingRect.Y,
                    Width = boundingRect.Width,
                    Height = boundingRect.Height,
                    Area = area
                });
            }

            return regions;
        }

        private void ProcessOpticalFlow(List<MotionRegion> regions)
        {
            var opts = Options.OpticalFlow;
            
            using var flow = new Mat();
            Cv2.CalcOpticalFlowFarneback(
                _previousGray, _grayBuffer, flow,
                opts.PyrScale, opts.Levels, opts.WinSize,
                opts.Iterations, opts.PolyN, opts.PolySigma,
                OpticalFlowFlags.None
            );

            var threshold = opts.FlowThreshold;
            var step = opts.GridSize;

            foreach (var region in regions)
            {
                region.FlowVectors = ExtractFlowVectors(flow, region, threshold, step);
            }
        }

        private static Point2f[] ExtractFlowVectors(Mat flow, MotionRegion region, double threshold, int step)
        {
            var vectors = new List<Point2f>();
            var startX = Math.Max(0, region.X);
            var endX = Math.Min(flow.Cols, region.X + region.Width);
            var startY = Math.Max(0, region.Y);
            var endY = Math.Min(flow.Rows, region.Y + region.Height);

            for (int y = startY; y < endY; y += step)
            {
                for (int x = startX; x < endX; x += step)
                {
                    var flowVec = flow.Get<Vec2f>(y, x);
                    var dx = flowVec.Item0;
                    var dy = flowVec.Item1;
                    var magnitude = Math.Sqrt(dx * dx + dy * dy);

                    if (magnitude > threshold)
                    {
                        vectors.Add(new Point2f(x + dx, y + dy));
                    }
                }
            }

            return vectors.ToArray();
        }

        private void DrawMotionRegions(Mat input, List<MotionRegion> regions)
        {
            foreach (var region in regions)
            {
                var rect = new Rect(region.X, region.Y, region.Width, region.Height);
                Cv2.Rectangle(input, rect, MotionBoxColor, 2);
                
                var label = $"Motion: {region.Area:F0}";
                Cv2.PutText(input, label, new Point(region.X, region.Y - 5),
                    HersheyFonts.HersheySimplex, 0.5, MotionBoxColor, 1);

                if (region.FlowVectors != null && region.FlowVectors.Length > 0)
                {
                    DrawFlowVectors(input, region, region.FlowVectors);
                }
            }
        }

        private static void DrawFlowVectors(Mat input, MotionRegion region, Point2f[] vectors)
        {
            var startX = region.X;
            var startY = region.Y;
            
            for (int i = 0; i < vectors.Length; i++)
            {
                var end = vectors[i];
                var start = new Point(
                    startX + (i % 16) * 16,
                    startY + (i / 16) * 16
                );
                var endPoint = new Point((int)end.X, (int)end.Y);
                Cv2.ArrowedLine(input, start, endPoint, FlowColor, 1);
            }
        }

        private void UpdatePreviousFrame()
        {
            _previousGray?.Dispose();
            _previousGray = _grayBuffer.Clone();
        }

        public void DrawOpticalFlow(Mat input)
        {
            if (_previousGray == null || _grayBuffer == null) return;

            var opts = Options.OpticalFlow;
            using var flow = new Mat();
            
            Cv2.CalcOpticalFlowFarneback(
                _previousGray, _grayBuffer, flow,
                opts.PyrScale, opts.Levels, opts.WinSize,
                opts.Iterations, opts.PolyN, opts.PolySigma,
                OpticalFlowFlags.None
            );

            var threshold = opts.FlowThreshold;
            var step = opts.GridSize;

            for (int y = 0; y < flow.Rows; y += step)
            {
                for (int x = 0; x < flow.Cols; x += step)
                {
                    var flowVec = flow.Get<Vec2f>(y, x);
                    var dx = flowVec.Item0;
                    var dy = flowVec.Item1;
                    var magnitude = Math.Sqrt(dx * dx + dy * dy);

                    if (magnitude > threshold)
                    {
                        var startPoint = new Point(x, y);
                        var endPoint = new Point((int)(x + dx * 3), (int)(y + dy * 3));
                        Cv2.ArrowedLine(input, startPoint, endPoint, FlowColor, 1);
                    }
                }
            }
        }

        public int GetFrameCount() => _frameCount;

        public override void Reset()
        {
            _previousGray?.Dispose();
            _previousGray = null;
            _frameCount = 0;
            base.Reset();
        }

        public override void Dispose()
        {
            SafeDispose(_bgSubtractor);
            SafeDispose(_previousGray);
            SafeDispose(_grayBuffer);
            SafeDispose(_fgMaskBuffer);
            SafeDispose(_morphKernel);
            SafeDispose(_morphKernelLarge);
            base.Dispose();
        }
    }
}
