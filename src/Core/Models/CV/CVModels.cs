using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace ThisDLL.Core.Models.CV
{
    public enum CVModuleType
    {
        FaceRecognition,
        BackgroundSubtraction,
        OpticalFlow,
        ObjectTracking,
        ImageStitching,
        PlateRecognition,
        PoseEstimation,
        ObjectDetection
    }

    public class ModuleStatistics
    {
        public string ModuleName { get; set; }
        public long TotalFramesProcessed { get; set; }
        public long TotalProcessingTimeMs { get; set; }
        public double AverageProcessingTimeMs { get; set; }
        public double FramesPerSecond { get; set; }
        public long MemoryUsageBytes { get; set; }
        public DateTime LastProcessTime { get; set; }
    }

    public class CVModuleResult
    {
        public bool Success { get; set; }
        public string ModuleType { get; set; }
        public string Message { get; set; }
        public Dictionary<string, object> Data { get; set; } = new();
        public long ProcessingTimeMs { get; set; }
    }

    public class FaceRecognitionResult : CVModuleResult
    {
        public List<DetectedFace> Faces { get; set; } = new();
        public List<FaceMatch> Matches { get; set; } = new();
    }

    public class DetectedFace
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public float Confidence { get; set; }
        public float[] Embedding { get; set; }
        public string Label { get; set; }
    }

    public class FaceMatch
    {
        public string PersonId { get; set; }
        public string PersonName { get; set; }
        public double Similarity { get; set; }
        public int FaceIndex { get; set; }
    }

    public class MotionDetectionResult : CVModuleResult
    {
        public List<MotionRegion> MotionRegions { get; set; } = new();
        public int TotalMotionPixels { get; set; }
        public Mat ForegroundMask { get; set; }
    }

    public class MotionRegion
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double Area { get; set; }
        public Point2f[] FlowVectors { get; set; }
    }

    public class TrackingResult : CVModuleResult
    {
        public List<TrackedObject> TrackedObjects { get; set; } = new();
    }

    public class TrackedObject
    {
        public int Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public float Confidence { get; set; }
        public bool IsActive { get; set; }
    }

    public class StitchResult : CVModuleResult
    {
        public Mat PanoramaImage { get; set; }
        public int ImageCount { get; set; }
    }

    public class PlateRecognitionResult : CVModuleResult
    {
        public List<DetectedPlate> Plates { get; set; } = new();
    }

    public class DetectedPlate
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string PlateNumber { get; set; }
        public float Confidence { get; set; }
        public string Color { get; set; }
    }

    public class PoseEstimationResult : CVModuleResult
    {
        public List<DetectedPose> Poses { get; set; } = new();
    }

    public class DetectedPose
    {
        public List<Keypoint> Keypoints { get; set; } = new();
        public int PersonId { get; set; }
    }

    public class Keypoint
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Confidence { get; set; }
    }

    public class ObjectDetectionResult : CVModuleResult
    {
        public List<DetectedObject> Objects { get; set; } = new();
    }

    public class DetectedObject
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string ClassName { get; set; }
        public int ClassId { get; set; }
        public float Confidence { get; set; }
    }

    public class CVModuleOptions
    {
        public CVModuleType ModuleType { get; set; }
        
        public FaceRecognitionOptions FaceRecognition { get; set; } = new();
        public BackgroundSubtractionOptions BackgroundSubtraction { get; set; } = new();
        public OpticalFlowOptions OpticalFlow { get; set; } = new();
        public ObjectTrackingOptions ObjectTracking { get; set; } = new();
        public ImageStitchingOptions ImageStitching { get; set; } = new();
        public PlateRecognitionOptions PlateRecognition { get; set; } = new();
        public PoseEstimationOptions PoseEstimation { get; set; } = new();
        public ObjectDetectionOptions ObjectDetection { get; set; } = new();
    }

    public class FaceRecognitionOptions
    {
        public bool EnableDetection { get; set; } = true;
        public bool EnableRecognition { get; set; } = false;
        public double DetectionScaleFactor { get; set; } = 1.1;
        public int DetectionMinNeighbors { get; set; } = 3;
        public double RecognitionThreshold { get; set; } = 0.6;
        public string ModelPath { get; set; }
        public string KnownFacesPath { get; set; }
    }

    public class BackgroundSubtractionOptions
    {
        public int History { get; set; } = 500;
        public double VarThreshold { get; set; } = 16;
        public bool DetectShadows { get; set; } = true;
        public double LearningRate { get; set; } = -1;
        public int MinArea { get; set; } = 500;
    }

    public class OpticalFlowOptions
    {
        public double PyrScale { get; set; } = 0.5;
        public int Levels { get; set; } = 3;
        public int WinSize { get; set; } = 15;
        public int Iterations { get; set; } = 3;
        public int PolyN { get; set; } = 5;
        public double PolySigma { get; set; } = 1.1;
        public double FlowThreshold { get; set; } = 2.0;
        public int GridSize { get; set; } = 16;
    }

    public class ObjectTrackingOptions
    {
        public string TrackerType { get; set; } = "CSRT";
        public List<TrackingInit> InitialTargets { get; set; } = new();
    }

    public class TrackingInit
    {
        public int Id { get; set; }
        public Rect BoundingBox { get; set; }
    }

    public class ImageStitchingOptions
    {
        public bool TryUseGpu { get; set; } = false;
        public double ConfidenceThreshold { get; set; } = 1.0;
        public string WaveCorrection { get; set; } = "auto";
    }

    public class PlateRecognitionOptions
    {
        public string CascadePath { get; set; }
        public string OcrModelPath { get; set; }
        public double MinPlateArea { get; set; } = 1000;
        public double MaxPlateArea { get; set; } = 50000;
    }

    public class PoseEstimationOptions
    {
        public string ModelPath { get; set; }
        public int InputWidth { get; set; } = 368;
        public int InputHeight { get; set; } = 368;
        public double Scale { get; set; } = 0.003921568627;
        public float ConfidenceThreshold { get; set; } = 0.1f;
    }

    public class ObjectDetectionOptions
    {
        public string ModelType { get; set; } = "YOLO";
        public string ModelPath { get; set; }
        public string ConfigPath { get; set; }
        public string ClassesPath { get; set; }
        public string NamesPath { get; set; }
        public float ConfidenceThreshold { get; set; } = 0.5f;
        public float NmsThreshold { get; set; } = 0.4f;
        public int InputSize { get; set; } = 640;
        public int InputWidth { get; set; } = 640;
        public int InputHeight { get; set; } = 640;
    }
}
