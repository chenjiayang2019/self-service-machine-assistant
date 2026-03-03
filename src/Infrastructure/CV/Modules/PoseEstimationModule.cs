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
    public class PoseEstimationModule : BaseCVModule
    {
        private const int MaxPoses = 10;
        private static readonly Scalar[] KeypointColors = 
        {
            Scalar.Red, Scalar.Orange, Scalar.Yellow, Scalar.Green, Scalar.Cyan,
            Scalar.Blue, Scalar.Purple, Scalar.Magenta, Scalar.Pink, Scalar.Lime,
            Scalar.Teal, Scalar.Navy, Scalar.Maroon, Scalar.Olive, Scalar.Aqua,
            Scalar.Fuchsia, Scalar.Silver, Scalar.Gray
        };

        private static readonly int[,] PosePairs = 
        {
            {1, 2}, {1, 5}, {2, 3}, {3, 4}, {5, 6}, {6, 7},
            {1, 8}, {8, 9}, {9, 10}, {1, 11}, {11, 12}, {12, 13},
            {1, 0}, {0, 14}, {14, 16}, {0, 15}, {15, 17}
        };

        private static readonly string[] KeypointNames = 
        {
            "Nose", "Neck", "RShoulder", "RElbow", "RWrist",
            "LShoulder", "LElbow", "LWrist", "RHip", "RKnee",
            "RAnkle", "LHip", "LKnee", "LAnkle", "REye", "LEye",
            "REar", "LEar"
        };

        public override string ModuleName => "PoseEstimation";
        public override CVModuleType ModuleType => CVModuleType.PoseEstimation;

        private Net _net;
        private Size _inputSize;

        public PoseEstimationModule(Logger logger) : base(logger) { }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;
                var opts = options.PoseEstimation;

                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var modelPath = opts.ModelPath ?? Path.Combine(baseDir, "config", "models", "pose.onnx");

                if (!File.Exists(modelPath))
                {
                    var alternativePaths = new[]
                    {
                        Path.Combine(baseDir, "config", "openpose_pose_coco.caffemodel"),
                        Path.Combine(baseDir, "config", "pose_iter_440000.caffemodel"),
                        Path.Combine(baseDir, "pose.onnx")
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
                    LogWarning("Pose model not found. Please download pose estimation model.");
                    LogWarning("Recommended: OpenPose COCO model or MPI model");
                    _initialized = false;
                    return false;
                }

                if (modelPath.EndsWith(".onnx"))
                {
                    _net = Net.ReadNetFromONNX(modelPath);
                }
                else
                {
                    var protoPath = modelPath.Replace(".caffemodel", ".prototxt");
                    if (!File.Exists(protoPath))
                    {
                        protoPath = Path.Combine(baseDir, "config", "pose.prototxt");
                    }
                    _net = Net.ReadNetFromCaffe(protoPath, modelPath);
                }

                _net.SetPreferableBackend(Backend.OPENCV);
                _net.SetPreferableTarget(Target.CPU);

                _inputSize = new Size(
                    opts.InputWidth > 0 ? opts.InputWidth : 368, 
                    opts.InputHeight > 0 ? opts.InputHeight : 368
                );

                _initialized = true;
                LogInfo($"Pose estimation module initialized from {modelPath}");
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
            var result = new PoseEstimationResult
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

                var opts = Options.PoseEstimation;
                var threshold = opts.ConfidenceThreshold > 0 ? opts.ConfidenceThreshold : 0.1f;

                using var blob = CvDnn.BlobFromImage(input, opts.Scale, _inputSize, new Scalar(0, 0, 0), false, false);
                _net.SetInput(blob);
                using var output = _net.Forward();

                var poses = ExtractPoses(output, input.Size(), threshold);
                DrawPoses(input, poses);

                result.Poses = poses;
                result.Data["poseCount"] = poses.Count;
                result.Message = $"Detected {poses.Count} poses";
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

        private List<DetectedPose> ExtractPoses(Mat output, Size imageSize, float threshold)
        {
            var poses = new List<DetectedPose>();
            
            try
            {
                var dims = output.Dims;
                int height, width, keypointCount;

                if (dims == 4)
                {
                    keypointCount = output.Size(1);
                    height = output.Size(2);
                    width = output.Size(3);
                }
                else if (dims == 3)
                {
                    keypointCount = output.Size(0);
                    height = output.Size(1);
                    width = output.Size(2);
                }
                else
                {
                    return poses;
                }

                var pose = new DetectedPose { PersonId = 0 };

                for (int i = 0; i < keypointCount && i < KeypointNames.Length; i++)
                {
                    using var heatMap = output.ExtractChannel(i);
                    double minVal, maxVal;
                    Point minLoc, maxLoc;
                    Cv2.MinMaxLoc(heatMap, out minVal, out maxVal, out minLoc, out maxLoc);

                    if (maxVal > threshold)
                    {
                        var x = (int)(maxLoc.X * imageSize.Width / width);
                        var y = (int)(maxLoc.Y * imageSize.Height / height);

                        pose.Keypoints.Add(new Keypoint
                        {
                            Id = i,
                            Name = KeypointNames[i],
                            X = x,
                            Y = y,
                            Confidence = (float)maxVal
                        });
                    }
                }

                if (pose.Keypoints.Count > 0)
                {
                    poses.Add(pose);
                }
            }
            catch (Exception ex)
            {
                LogWarning($"ExtractPoses error: {ex.Message}");
            }

            return poses;
        }

        private void DrawPoses(Mat input, List<DetectedPose> poses)
        {
            foreach (var pose in poses)
            {
                foreach (var kp in pose.Keypoints)
                {
                    var color = kp.Id < KeypointColors.Length ? KeypointColors[kp.Id] : Scalar.White;
                    Cv2.Circle(input, new Point((int)kp.X, (int)kp.Y), 3, color, -1);
                }

                for (int i = 0; i < PosePairs.GetLength(0); i++)
                {
                    var idx1 = PosePairs[i, 0];
                    var idx2 = PosePairs[i, 1];

                    var kp1 = pose.Keypoints.Find(k => k.Id == idx1);
                    var kp2 = pose.Keypoints.Find(k => k.Id == idx2);

                    if (kp1 != null && kp2 != null)
                    {
                        Cv2.Line(input, 
                            new Point((int)kp1.X, (int)kp1.Y),
                            new Point((int)kp2.X, (int)kp2.Y),
                            Scalar.Green, 2);
                    }
                }
            }
        }

        public override void Dispose()
        {
            SafeDispose(_net);
            base.Dispose();
        }
    }
}
