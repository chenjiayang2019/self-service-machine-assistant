namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 通用应用插件契约（SPI）。一个插件实例常驻（单例生命周期），
    /// 由宿主在应用启动时调用 OnStart 注入上下文、退出时调用 OnStop 释放资源。
    /// 实现要求：OnStart/OnStop 内部消化异常，不得向宿主抛出；插件不得引用主程序程序集。
    /// </summary>
    public interface IPlugin
    {
        /// <summary>插件唯一标识（与 manifest.id 一致），如 "nginx"</summary>
        string Id { get; }

        /// <summary>展示名</summary>
        string Name { get; }

        /// <summary>宿主注入上下文并启动插件（后台循环请自行开线程，勿阻塞调用方）</summary>
        void OnStart(IPluginContext ctx);

        /// <summary>宿主停止插件并释放资源（应幂等）</summary>
        void OnStop();
    }

    /// <summary>
    /// 宿主向插件暴露的能力集合。插件通过上下文访问日志、路径、设备标识、空闲判定、
    /// 页面刷新与自身私有配置，避免直接依赖主程序类型。
    /// </summary>
    public interface IPluginContext
    {
        /// <summary>日志接口</summary>
        IPluginLogger Logger { get; }

        /// <summary>插件所在目录（plugins/apps/{id}）</summary>
        string PluginDirectory { get; }

        /// <summary>设备唯一标识</summary>
        string DeviceId { get; }

        /// <summary>管理端基础地址（每次访问实时解析，随通道策略变化）</summary>
        string ServerBaseUrl { get; }

        /// <summary>主程序所在目录（AppContext.BaseDirectory）</summary>
        string AppBaseDirectory { get; }

        /// <summary>判定当前是否已无人使用超过指定分钟数</summary>
        bool IsUserIdle(int minutes);

        /// <summary>当前已持续空闲的分钟数</summary>
        int IdleMinutesElapsed();

        /// <summary>通知全屏页面刷新（宿主负责跨线程封送到 UI 线程）</summary>
        void ReloadKioskPage();

        /// <summary>
        /// 请求宿主重启自助机主程序：宿主负责延时拉起新实例并走授权退出通道退出当前进程。
        /// 仅供系统管理类插件在无人使用时调用（非 UI 线程可安全调用）。
        /// </summary>
        void RequestRestart(string reason);

        /// <summary>读取插件私有配置（plugins/apps/{id}/config.json），不存在返回 null</summary>
        string GetConfigJson();

        /// <summary>保存插件私有配置（写入 plugins/apps/{id}/config.json）</summary>
        void SaveConfigJson(string json);
    }

    /// <summary>插件日志接口（宿主实现，前缀自动带上插件标识）</summary>
    public interface IPluginLogger
    {
        void Info(string message);
        void Warning(string message);
        void Error(string message);
        void Error(string message, Exception ex);
        void Debug(string message);
    }

    /// <summary>
    /// 插件状态采集 SPI：插件以统一结构向宿主上报自身运行状态，
    /// 由宿主适配为主程序上报协议（ReportModuleStatus）后随状态上报周期发送。
    /// </summary>
    public interface IPluginStatusProvider
    {
        /// <summary>模块名（如 nginx），与后台约定的模块标识一致</summary>
        string Name { get; }

        PluginModuleStatus Collect();
    }

    /// <summary>插件上报的模块状态（与主程序 ReportModuleStatus 结构一致，由宿主适配）</summary>
    public sealed class PluginModuleStatus
    {
        public string Name { get; set; }

        /// <summary>online / offline / warning / error</summary>
        public string Status { get; set; } = "online";

        /// <summary>模块自定义扩展字段（协议向前兼容）</summary>
        public Dictionary<string, object> Detail { get; set; } = new Dictionary<string, object>();
    }
}
