using OpenCvSharp;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Camera.Engine
{
    /// <summary>
    /// 帧处理管线：几何变换 / 颜色变换 / 滤波 / 形态学 / 阈值 / 特效 / 边缘与特征 / 检测 / 叠加绘制 / JPEG 编码。
    /// 自 CameraDeviceHandler 拆出，Legacy 与 Plugin 两个引擎共用，行为与一期保持一致。
    /// </summary>
    internal static class CameraFramePipeline
    {
        #region Constants

        internal const double MinMotionArea = 500;

        internal static readonly Scalar FaceBoxColor = Scalar.Red;
        internal static readonly Scalar EyeBoxColor = Scalar.Blue;
        internal static readonly Scalar MotionBoxColor = Scalar.Yellow;
        internal static readonly Scalar QrBoxColor = Scalar.Green;
        private static readonly Scalar TextColorLight = Scalar.White;
        private static readonly Scalar TextColorDark = Scalar.Black;

        #endregion

        #region Process

        public static DetectionResult ProcessFrame(FrameProcessingContext context, StreamOptions options,
            double fps, string deviceId, DetectionEngine detectionEngine, Logger logger)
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

                detectionEngine.RunDetections(context, options, detectionResult, deviceId);
                DrawOverlays(context.OutputFrame, options, fps);
            }
            catch (Exception ex)
            {
                logger?.Warning($"[Pipeline] ProcessFrame error: {ex.Message}");
            }

            return detectionResult;
        }

        #endregion

        #region Geometric Transforms

        private static void ApplyGeometricTransforms(FrameProcessingContext context, StreamOptions options)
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

        #endregion

        #region Color Transforms

        private static void ApplyColorTransforms(FrameProcessingContext context, StreamOptions options)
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

        #endregion

        #region Filters

        private static void ApplyFilters(FrameProcessingContext context, StreamOptions options)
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

        private static void ApplyKernelFilter(FrameProcessingContext context, float[,] kernel)
        {
            using var kernelMat = Mat.FromArray(kernel);
            Cv2.Filter2D(context.OutputFrame, context.TempBuffer, -1, kernelMat);
            SwapBuffers(context);
        }

        private static void ApplyMorphologicalOps(Mat output, StreamOptions options)
        {
            if (!options.Erode && !options.Dilate) return;

            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect,
                new Size(options.MorphKernelSize, options.MorphKernelSize));

            if (options.Erode) Cv2.Erode(output, output, kernel);
            if (options.Dilate) Cv2.Dilate(output, output, kernel);
        }

        private static void ApplyThresholdOps(FrameProcessingContext context, StreamOptions options)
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

        private static void ApplyEffects(FrameProcessingContext context, StreamOptions options)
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

        #endregion

        #region Edge & Feature Detection

        private static void ApplyEdgeDetection(FrameProcessingContext context, StreamOptions options)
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

        private static void ApplyFeatureDetection(FrameProcessingContext context, StreamOptions options)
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
                        Cv2.Circle(output, new OpenCvSharp.Point(x, y), 3, Scalar.Blue, -1);
                    }
                }
            }
        }

        #endregion

        #region Overlay Drawing

        private static void DrawOverlays(Mat output, StreamOptions options, double fps)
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
            Cv2.PutText(output, timestamp, new OpenCvSharp.Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, TextColorLight, 2);
            Cv2.PutText(output, timestamp, new OpenCvSharp.Point(10, 30),
                HersheyFonts.HersheySimplex, 0.6, TextColorDark, 1);
        }

        private static void DrawFps(Mat output, double fps)
        {
            var fpsText = $"FPS: {fps:F1}";
            Cv2.PutText(output, fpsText, new OpenCvSharp.Point(10, output.Rows - 10),
                HersheyFonts.HersheySimplex, 0.6, TextColorLight, 2);
            Cv2.PutText(output, fpsText, new OpenCvSharp.Point(10, output.Rows - 10),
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

            Cv2.PutText(output, text, new OpenCvSharp.Point(textX, textY), font, fontSize,
                new Scalar(128, 128, 128, 128), thickness + 1);
            Cv2.PutText(output, text, new OpenCvSharp.Point(textX, textY), font, fontSize,
                TextColorLight, thickness);
        }

        #endregion

        #region Helpers

        private static void SwapBuffers(FrameProcessingContext context)
        {
            context.TempBuffer.CopyTo(context.OutputFrame);
        }

        public static byte[] EncodeFrame(Mat frame, int quality)
        {
            var encodeParams = new ImageEncodingParam(ImwriteFlags.JpegQuality, quality);
            return frame.ToBytes(".jpg", encodeParams);
        }

        #endregion
    }
}