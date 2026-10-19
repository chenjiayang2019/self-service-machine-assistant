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

        /// <summary>
        /// 上报一次「用户活动」（页面内的触摸/滚动/点击心跳）。
        /// 触摸屏自助机通常没有键鼠，宿主仅靠 Win32 键鼠消息判断空闲，会漏掉「人在看但没操作」的场景；
        /// 前端页面把交互回传后，空闲门控才可靠。插件侧只应在本机（回环）请求时调用。
        /// </summary>
        void PingUserActivity();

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
    /// 插件侧终端认证：给控制中心（/api/terminal/*）的请求自动附加 X-Terminal-Key。
    /// 密钥直接读**主程序目录**的 settings.xml（插件运行在宿主进程内，AppContext.BaseDirectory 即主程序目录），
    /// 因此无需扩展 IPluginContext 契约、也无需逐台手工配置；留空则不发头（后台软模式放行、硬模式 401）。
    /// 用法：把插件里的 `new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false })`
    /// 换成 `new System.Net.Http.HttpClient(PluginTerminalAuth.CreateHandler())` 即可。
    /// </summary>
    public static class PluginTerminalAuth
    {
        private static string _key;
        private static DateTime _readAt = DateTime.MinValue;

        private static string Key()
        {
            // 缓存 60 秒：避免每个请求都读盘，改 settings.xml 后最迟 1 分钟生效
            if (_key != null && (DateTime.UtcNow - _readAt).TotalSeconds < 60) return _key;
            _readAt = DateTime.UtcNow;
            _key = "";
            try
            {
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "settings.xml");
                if (System.IO.File.Exists(path))
                {
                    var text = System.IO.File.ReadAllText(path);
                    var m = System.Text.RegularExpressions.Regex.Match(text, @"<TerminalApiKey>([^<]*)</TerminalApiKey>");
                    if (m.Success) _key = m.Groups[1].Value.Trim();
                }
            }
            catch { }
            return _key;
        }

        /// <summary>附加密钥头（为空则不动；异常吞掉，认证头不得影响插件业务）</summary>
        public static void Apply(System.Net.Http.HttpRequestMessage request)
        {
            if (request == null) return;
            try
            {
                var key = Key();
                if (key.Length == 0) return;
                request.Headers.TryAddWithoutValidation("X-Terminal-Key", key);
            }
            catch { }
        }

        /// <summary>构造自动附加密钥头的 HttpClient 处理器（仍禁用系统代理）</summary>
        public static System.Net.Http.HttpMessageHandler CreateHandler() =>
            new Handler { InnerHandler = new System.Net.Http.HttpClientHandler { UseProxy = false } };

        private sealed class Handler : System.Net.Http.DelegatingHandler
        {
            protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                Apply(request);
                return base.SendAsync(request, cancellationToken);
            }
        }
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
