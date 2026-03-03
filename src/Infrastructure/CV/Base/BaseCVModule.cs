using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.CV.Interfaces;

namespace ThisDLL.Infrastructure.CV.Base
{
    public abstract class BaseCVModule : ICVModule
    {
        protected readonly Logger Logger;
        protected CVModuleOptions Options;
        protected bool _initialized;

        private long _totalFramesProcessed;
        private long _totalProcessingTimeMs;
        private DateTime _lastProcessTime;
        private readonly Stopwatch _fpsStopwatch;
        private readonly ConcurrentQueue<long> _processingTimes;
        private const int MaxProcessingTimeSamples = 100;

        public abstract string ModuleName { get; }
        public abstract CVModuleType ModuleType { get; }
        public bool IsInitialized => _initialized;

        protected BaseCVModule(Logger logger)
        {
            Logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _processingTimes = new ConcurrentQueue<long>();
            _fpsStopwatch = Stopwatch.StartNew();
        }

        public abstract bool Initialize(CVModuleOptions options);
        public abstract CVModuleResult Process(Mat input);

        public virtual void Reset()
        {
            _totalFramesProcessed = 0;
            _totalProcessingTimeMs = 0;
            _processingTimes.Clear();
            _fpsStopwatch.Restart();
        }

        public ModuleStatistics GetStatistics()
        {
            var avgTime = CalculateAverageProcessingTime();
            var fps = CalculateFPS();

            return new ModuleStatistics
            {
                ModuleName = ModuleName,
                TotalFramesProcessed = Interlocked.Read(ref _totalFramesProcessed),
                TotalProcessingTimeMs = Interlocked.Read(ref _totalProcessingTimeMs),
                AverageProcessingTimeMs = avgTime,
                FramesPerSecond = fps,
                MemoryUsageBytes = GC.GetTotalMemory(false),
                LastProcessTime = _lastProcessTime
            };
        }

        protected void RecordProcessingTime(long milliseconds)
        {
            Interlocked.Increment(ref _totalFramesProcessed);
            Interlocked.Add(ref _totalProcessingTimeMs, milliseconds);
            _lastProcessTime = DateTime.Now;

            _processingTimes.Enqueue(milliseconds);
            while (_processingTimes.Count > MaxProcessingTimeSamples)
            {
                _processingTimes.TryDequeue(out _);
            }
        }

        private double CalculateAverageProcessingTime()
        {
            if (_processingTimes.IsEmpty) return 0;

            long total = 0;
            int count = 0;
            foreach (var time in _processingTimes)
            {
                total += time;
                count++;
            }

            return count > 0 ? (double)total / count : 0;
        }

        private double CalculateFPS()
        {
            var totalFrames = Interlocked.Read(ref _totalFramesProcessed);
            var elapsedSeconds = _fpsStopwatch.Elapsed.TotalSeconds;
            return elapsedSeconds > 0 ? totalFrames / elapsedSeconds : 0;
        }

        protected void LogInfo(string message)
        {
            Logger?.Info($"[{ModuleName}] {message}");
        }

        protected void LogWarning(string message)
        {
            Logger?.Warning($"[{ModuleName}] {message}");
        }

        protected void LogError(string message, Exception ex = null)
        {
            if (ex != null)
            {
                Logger?.Error($"[{ModuleName}] {message}", ex);
            }
            else
            {
                Logger?.Error($"[{ModuleName}] {message}");
            }
        }

        protected static void SafeDispose(IDisposable obj)
        {
            try
            {
                obj?.Dispose();
            }
            catch { }
        }

        public virtual void Dispose()
        {
            _initialized = false;
            _processingTimes.Clear();
        }
    }
}
