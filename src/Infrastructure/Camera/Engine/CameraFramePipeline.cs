using OpenCvSharp;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Handlers;

namespace ThisDLL.Infrastructure.Camera.Engine
{
    /// <summary>
    /// 帧处理管线：几何变换（含输出分辨率软缩放）/ 图像增强 / 颜色过滤 / 检测 / 叠加绘制（时间戳、FPS、文字水印、图片叠加）/ JPEG 编码。
    /// 自 CameraDeviceHandler 拆出，Legacy 与 Plugin 两个引擎共用。
    /// </summary>
    internal static class CameraFramePipeline
    {
        #region Constants

        internal const double MinMotionArea = 500;
        private const int OverlayMargin = 10;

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
                ApplyEffects(context, options);

                detectionEngine.RunDetections(context, options, detectionResult, deviceId);
                DrawOverlays(context.OutputFrame, options, fps, logger);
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
            if (TryResolveOutputSize(options.Resolution, options.OutputWidth, options.OutputHeight,
                    out var targetWidth, out var targetHeight))
            {
                if (targetWidth != context.OutputFrame.Cols || targetHeight != context.OutputFrame.Rows)
                {
                    // 缩小用 Area（抗锯齿、更清晰），放大用 Linear
                    var shrinking = (long)targetWidth * targetHeight < (long)context.OutputFrame.Cols * context.OutputFrame.Rows;
                    var interpolation = shrinking ? InterpolationFlags.Area : InterpolationFlags.Linear;
                    Cv2.Resize(context.OutputFrame, context.TempBuffer, new Size(targetWidth, targetHeight), 0, 0, interpolation);
                    SwapBuffers(context);
                }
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

        /// <summary>
        /// 解析输出分辨率：original/空 → false（不做缩放，零拷贝）；
        /// custom → 使用自定义宽高；"WxH" → 直接解析。返回值均已限制到 [64,4096] 且为偶数。
        /// </summary>
        internal static bool TryResolveOutputSize(string preset, int customWidth, int customHeight, out int width, out int height)
        {
            width = 0;
            height = 0;

            var value = (preset ?? "").Trim().ToLowerInvariant();
            if (value.Length == 0 || value == "original" || value == "source") return false;

            if (value == "custom")
            {
                width = NormalizeDimension(customWidth);
                height = NormalizeDimension(customHeight);
                return true;
            }

            var parts = value.Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out var parsedWidth) && int.TryParse(parts[1], out var parsedHeight))
            {
                width = NormalizeDimension(parsedWidth);
                height = NormalizeDimension(parsedHeight);
                return true;
            }

            // 未知取值：不缩放（取值合法性由 schema / 保存校验层拦截）
            return false;
        }

        /// <summary>限制到 [64,4096] 并取偶数（编码器友好）</summary>
        private static int NormalizeDimension(int value) => Math.Clamp(value, 64, 4096) & ~1;

        #endregion

        #region Color Transforms

        private static void ApplyColorTransforms(FrameProcessingContext context, StreamOptions options)
        {
            if (options.HistogramEqualize && context.OutputFrame.Channels() == 3)
            {
                ApplyHistogramEqualization(context.OutputFrame, context.TempBuffer);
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
        }

        #endregion

        #region Color Filter

        private static void ApplyEffects(FrameProcessingContext context, StreamOptions options)
        {
            if (!options.ColorFilter) return;

            Cv2.CvtColor(context.OutputFrame, context.TempBuffer, ColorConversionCodes.BGR2HSV);
            using var mask = new Mat();
            Cv2.InRange(context.TempBuffer,
                new Scalar(options.ColorMinH, options.ColorMinS, options.ColorMinV),
                new Scalar(options.ColorMaxH, options.ColorMaxS, options.ColorMaxV),
                mask);
            Cv2.BitwiseAnd(context.OutputFrame, context.OutputFrame, context.TempBuffer, mask);
            SwapBuffers(context);
        }

        #endregion

        #region Overlay Drawing

        private static void DrawOverlays(Mat output, StreamOptions options, double fps, Logger logger)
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

            DrawImageOverlay(output, options, logger);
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

        /// <summary>滤镜图片叠加：图片经缓存单独缩放后按位置/透明度合成到画布（缺图时跳过并告警，不断流）</summary>
        private static void DrawImageOverlay(Mat output, StreamOptions options, Logger logger)
        {
            if (!options.OverlayImageEnabled || string.IsNullOrWhiteSpace(options.OverlayImageName)) return;

            if (!OverlayImageCache.TryGetNaturalSize(options.OverlayImageName, out var naturalSize, logger)) return;

            var targetWidth = Math.Clamp((int)Math.Round(output.Cols * options.OverlayScale), 8, output.Cols);
            var targetHeight = options.OverlayKeepAspect
                ? Math.Clamp((int)Math.Round(targetWidth * naturalSize.Height / (double)naturalSize.Width), 8, output.Rows)
                : Math.Clamp((int)Math.Round(output.Rows * options.OverlayScale), 8, output.Rows);

            if (!OverlayImageCache.TryGet(options.OverlayImageName, targetWidth, targetHeight, out var entry, logger))
            {
                return;
            }

            var position = ResolveOverlayPosition(output, targetWidth, targetHeight, options);
            var rect = new Rect(position.X, position.Y, targetWidth, targetHeight);
            if (rect.Width <= 0 || rect.Height <= 0) return;

            using var roi = new Mat(output, rect);
            if (options.OverlayOpacity >= 0.999)
            {
                entry.Bgr.CopyTo(roi, entry.Mask);
            }
            else
            {
                using var blended = new Mat();
                Cv2.AddWeighted(roi, 1 - options.OverlayOpacity, entry.Bgr, options.OverlayOpacity, 0, blended);
                blended.CopyTo(roi, entry.Mask);
            }
        }

        /// <summary>九宫格或自定义坐标定位（结果始终夹在画布内）</summary>
        private static OpenCvSharp.Point ResolveOverlayPosition(Mat output, int width, int height, StreamOptions options)
        {
            var maxX = Math.Max(0, output.Cols - width);
            var maxY = Math.Max(0, output.Rows - height);
            var position = (options.OverlayPosition ?? "bottom-right").Trim().ToLowerInvariant();

            int x;
            int y;

            if (position == "custom")
            {
                x = Math.Clamp(options.OverlayX, 0, maxX);
                y = Math.Clamp(options.OverlayY, 0, maxY);
            }
            else
            {
                x = position.Contains("left") ? OverlayMargin
                    : position.Contains("right") ? Math.Max(0, maxX - OverlayMargin)
                    : maxX / 2;

                y = position.StartsWith("top") ? OverlayMargin
                    : position.StartsWith("bottom") ? Math.Max(0, maxY - OverlayMargin)
                    : maxY / 2;
            }

            return new OpenCvSharp.Point(Math.Clamp(x, 0, maxX), Math.Clamp(y, 0, maxY));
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
