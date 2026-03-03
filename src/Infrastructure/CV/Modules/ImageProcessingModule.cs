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
    public class ImageProcessingModule : BaseCVModule
    {
        private const int MaxStitchImages = 10;
        private static readonly Scalar PlateBoxColor = Scalar.Blue;
        private static readonly Scalar PlateTextColor = Scalar.White;

        public override string ModuleName => "ImageProcessing";
        public override CVModuleType ModuleType => CVModuleType.ImageStitching;

        private Stitcher _stitcher;
        private CascadeClassifier _plateCascade;
        private readonly List<Mat> _stitchImages;
        private Mat _grayBuffer;

        public ImageProcessingModule(Logger logger) : base(logger)
        {
            _stitchImages = new List<Mat>();
        }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;

                _stitcher = Stitcher.Create(Stitcher.Mode.Panorama);

                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var cascadePath = options.PlateRecognition.CascadePath ?? 
                    Path.Combine(baseDir, "config", "haarcascade_russian_plate_number.xml");

                if (File.Exists(cascadePath))
                {
                    _plateCascade = new CascadeClassifier(cascadePath);
                    LogInfo($"Plate cascade loaded from {cascadePath}");
                }

                _stitchImages.Clear();
                _initialized = true;
                LogInfo("Image processing module initialized");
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
            var result = new PlateRecognitionResult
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

                if (_plateCascade != null)
                {
                    DetectLicensePlates(input, result);
                }

                result.Data["plateCount"] = result.Plates.Count;
                result.Message = $"Detected {result.Plates.Count} license plates";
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

        private void DetectLicensePlates(Mat input, PlateRecognitionResult result)
        {
            _grayBuffer ??= new Mat();
            Cv2.CvtColor(input, _grayBuffer, ColorConversionCodes.BGR2GRAY);

            var plates = _plateCascade.DetectMultiScale(_grayBuffer, 1.1, 4);

            foreach (var plate in plates)
            {
                Cv2.Rectangle(input, plate, PlateBoxColor, 2);
                Cv2.PutText(input, "Plate", new Point(plate.X, plate.Y - 5),
                    HersheyFonts.HersheySimplex, 0.5, PlateTextColor, 1);

                result.Plates.Add(new DetectedPlate
                {
                    X = plate.X,
                    Y = plate.Y,
                    Width = plate.Width,
                    Height = plate.Height,
                    Confidence = 1.0f
                });
            }
        }

        public StitchResult StitchImages(List<Mat> images)
        {
            var sw = Stopwatch.StartNew();
            var result = new StitchResult
            {
                ModuleType = ModuleName,
                Success = true
            };

            try
            {
                if (images == null || images.Count < 2)
                {
                    result.Success = false;
                    result.Message = "At least 2 images required for stitching";
                    return result;
                }

                if (images.Count > MaxStitchImages)
                {
                    result.Success = false;
                    result.Message = $"Maximum {MaxStitchImages} images allowed";
                    return result;
                }

                using var panorama = new Mat();
                var status = _stitcher.Stitch(images, panorama);

                if (status == Stitcher.Status.OK && !panorama.Empty())
                {
                    result.PanoramaImage = panorama.Clone();
                    result.ImageCount = images.Count;
                    result.Data["panoramaWidth"] = panorama.Width;
                    result.Data["panoramaHeight"] = panorama.Height;
                    result.Message = $"Stitched {images.Count} images successfully";
                }
                else
                {
                    result.Success = false;
                    result.Message = $"Stitching failed with status: {status}";
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                LogError("StitchImages error", ex);
            }

            sw.Stop();
            result.ProcessingTimeMs = sw.ElapsedMilliseconds;
            return result;
        }

        public StitchResult StitchImages()
        {
            return StitchImages(_stitchImages);
        }

        public void AddImageForStitch(Mat image)
        {
            if (image == null || image.Empty()) return;
            
            if (_stitchImages.Count >= MaxStitchImages)
            {
                LogWarning($"Maximum {MaxStitchImages} images allowed for stitching");
                return;
            }

            _stitchImages.Add(image.Clone());
            LogInfo($"Added image for stitching. Total: {_stitchImages.Count}");
        }

        public void ClearStitchImages()
        {
            foreach (var img in _stitchImages)
            {
                SafeDispose(img);
            }
            _stitchImages.Clear();
            LogInfo("Cleared all stitch images");
        }

        public int GetStitchImageCount() => _stitchImages.Count;

        public override void Reset()
        {
            ClearStitchImages();
            base.Reset();
        }

        public override void Dispose()
        {
            SafeDispose(_stitcher);
            SafeDispose(_plateCascade);
            SafeDispose(_grayBuffer);
            ClearStitchImages();
            base.Dispose();
        }
    }
}
