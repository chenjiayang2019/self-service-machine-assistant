namespace ThisDLL.Infrastructure.Handlers
{
    /// <summary>
    /// 相机处理器统一接口：Legacy 与 Plugin 两个引擎共用。
    /// HttpServer / WebSocketServer / 状态上报采集器均面向此接口编程，不感知引擎实现。
    /// </summary>
    public interface ICameraHandler : IDeviceHandler, IDisposable
    {
        void StopAll();

        byte[] GetLatestFrame(string deviceId);

        DetectionResult GetDetectionResult(string deviceId);

        Dictionary<string, DetectionResult> GetAllDetectionResults();

        StreamOptions GetStreamOptions(string deviceId);

        void UpdateStreamOptions(string deviceId, StreamOptions options);

        /// <summary>当前取流中的设备 ID 列表（供状态上报使用）</summary>
        string[] GetActiveDeviceIds();

        /// <summary>指定设备最后收到帧距今的毫秒数；未收到过帧返回 -1</summary>
        double GetLastFrameAgeMs(string deviceId);

        /// <summary>检测器就绪状态（人脸/眼睛级联、二维码是否可用），供 schema 诊断与接口查看</summary>
        DetectorStatus GetDetectorStatus();
    }
}