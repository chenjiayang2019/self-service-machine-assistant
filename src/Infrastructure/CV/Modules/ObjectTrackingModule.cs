using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Base;

namespace ThisDLL.Infrastructure.CV.Modules
{
    public class ObjectTrackingModule : BaseCVModule
    {
        private const int MaxTrackedObjects = 50;
        private static readonly Scalar TrackingBoxColor = Scalar.Cyan;
        private static readonly Scalar TrackingTextColor = Scalar.White;

        public override string ModuleName => "ObjectTracking";
        public override CVModuleType ModuleType => CVModuleType.ObjectTracking;

        private readonly Dictionary<int, Tracker> _trackers;
        private readonly Dictionary<int, TrackedObject> _trackedObjects;
        private readonly object _trackingLock;
        private int _nextObjectId;

        public ObjectTrackingModule(Logger logger) : base(logger)
        {
            _trackers = new Dictionary<int, Tracker>();
            _trackedObjects = new Dictionary<int, TrackedObject>();
            _trackingLock = new object();
            _nextObjectId = 1;
        }

        public override bool Initialize(CVModuleOptions options)
        {
            try
            {
                Options = options;
                _initialized = true;
                LogInfo("Object tracking module initialized");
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
            var result = new TrackingResult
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

                UpdateTrackers(input, result);
                
                result.Data["trackedCount"] = result.TrackedObjects.Count;
                result.Message = $"Tracking {result.TrackedObjects.Count} objects";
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

        private void UpdateTrackers(Mat input, TrackingResult result)
        {
            lock (_trackingLock)
            {
                var toRemove = new List<int>();

                foreach (var kvp in _trackers)
                {
                    var id = kvp.Key;
                    var tracker = kvp.Value;

                    try
                    {
                        var boundingBox = new Rect();
                        if (tracker.Update(input, ref boundingBox))
                        {
                            var tracked = new TrackedObject
                            {
                                Id = id,
                                X = boundingBox.X,
                                Y = boundingBox.Y,
                                Width = boundingBox.Width,
                                Height = boundingBox.Height,
                                IsActive = true,
                                Confidence = 1.0f
                            };

                            DrawTrackedObject(input, tracked);
                            result.TrackedObjects.Add(tracked);
                        }
                        else
                        {
                            toRemove.Add(id);
                        }
                    }
                    catch
                    {
                        toRemove.Add(id);
                    }
                }

                foreach (var id in toRemove)
                {
                    _trackers.Remove(id);
                    _trackedObjects.Remove(id);
                }
            }
        }

        private static void DrawTrackedObject(Mat input, TrackedObject obj)
        {
            var rect = new Rect(obj.X, obj.Y, obj.Width, obj.Height);
            Cv2.Rectangle(input, rect, TrackingBoxColor, 2);
            Cv2.PutText(input, $"ID:{obj.Id}", new Point(obj.X, obj.Y - 5),
                HersheyFonts.HersheySimplex, 0.5, TrackingTextColor, 1);
        }

        public int AddTrackingObject(Mat input, Rect boundingBox)
        {
            lock (_trackingLock)
            {
                if (_trackers.Count >= MaxTrackedObjects)
                {
                    LogWarning("Maximum tracked objects reached");
                    return -1;
                }

                try
                {
                    var tracker = CreateTracker();
                    if (tracker == null)
                    {
                        LogWarning("Failed to create tracker");
                        return -1;
                    }

                    tracker.Init(input, boundingBox);

                    var id = _nextObjectId++;
                    _trackers[id] = tracker;
                    _trackedObjects[id] = new TrackedObject
                    {
                        Id = id,
                        X = boundingBox.X,
                        Y = boundingBox.Y,
                        Width = boundingBox.Width,
                        Height = boundingBox.Height,
                        IsActive = true
                    };

                    LogInfo($"Added tracking object {id}");
                    return id;
                }
                catch (Exception ex)
                {
                    LogError("AddTrackingObject error", ex);
                    return -1;
                }
            }
        }

        private static Tracker CreateTracker()
        {
            try
            {
                return TrackerMIL.Create();
            }
            catch
            {
                return null;
            }
        }

        public void RemoveTrackingObject(int id)
        {
            lock (_trackingLock)
            {
                if (_trackers.TryGetValue(id, out var tracker))
                {
                    tracker.Dispose();
                    _trackers.Remove(id);
                    _trackedObjects.Remove(id);
                    LogInfo($"Removed tracking object {id}");
                }
            }
        }

        public void ClearAllTrackers()
        {
            lock (_trackingLock)
            {
                foreach (var tracker in _trackers.Values)
                {
                    SafeDispose(tracker);
                }
                _trackers.Clear();
                _trackedObjects.Clear();
                LogInfo("Cleared all trackers");
            }
        }

        public int GetTrackedCount()
        {
            lock (_trackingLock)
            {
                return _trackers.Count;
            }
        }

        public override void Reset()
        {
            ClearAllTrackers();
            base.Reset();
        }

        public override void Dispose()
        {
            ClearAllTrackers();
            base.Dispose();
        }
    }
}
