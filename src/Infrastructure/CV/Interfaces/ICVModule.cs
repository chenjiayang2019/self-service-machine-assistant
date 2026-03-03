using System;
using OpenCvSharp;
using ThisDLL.Core.Models.CV;

namespace ThisDLL.Infrastructure.CV.Interfaces
{
    public interface ICVModule : IDisposable
    {
        string ModuleName { get; }
        CVModuleType ModuleType { get; }
        bool IsInitialized { get; }

        bool Initialize(CVModuleOptions options);
        CVModuleResult Process(Mat input);
        void Reset();
        ModuleStatistics GetStatistics();
    }
}
