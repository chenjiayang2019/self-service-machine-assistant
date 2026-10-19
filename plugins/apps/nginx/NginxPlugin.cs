using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// nginx 运行插件（单例常驻）：在自助机内嵌 nginx，承载并热更新前端静态资源，
    /// 由后台下发 web 升级包（差分部署）/ 配置 / 控制命令，仅在无人使用时执行。
    /// 插件通过宿主上下文（IPluginContext）访问日志、路径、空闲判定、页面刷新与私有配置，
    /// 不依赖主程序任何类型，可整体从 plugins/apps 目录启停或移除。
    /// </summary>
    public sealed class NginxPlugin : IPlugin, IPluginStatusProvider
    {
        private readonly NginxConfig _config = new NginxConfig();

        private IPluginContext _ctx;
        private IPluginLogger _logger;
        private NginxManager _manager;
        private NginxTaskService _service;

        public string Id => "nginx";

        /// <summary>同时作为 IPlugin 展示名与状态模块名（后台约定模块名为 nginx）</summary>
        public string Name => "nginx";

        public void OnStart(IPluginContext ctx)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _logger = ctx.Logger;

            // 首次读取私有配置（后续由任务服务循环热刷新）
            _config.ApplyJson(ctx.GetConfigJson());

            _manager = new NginxManager(_config, _logger, ctx.AppBaseDirectory, () => ctx.PingUserActivity());
            _service = new NginxTaskService(_config, _logger, ctx, _manager);
            _service.Start();
        }

        public void OnStop()
        {
            try
            {
                _service?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.Warning($"[NginxPlugin] 停止任务服务异常：{ex.Message}");
            }
            finally
            {
                _service = null;
            }
        }

        // ---------- 状态采集（模块名与 detail 键与后台契约保持一致） ----------

        public PluginModuleStatus Collect()
        {
            var enabled = _config.Enabled;
            string rootDir = null;
            try { rootDir = _manager?.RootDir; } catch { }

            var detail = new Dictionary<string, object>
            {
                ["enabled"] = enabled,
                ["port"] = _manager?.BoundPort ?? _config.Port,
                ["rootDir"] = rootDir
            };

            // 未启用或未初始化：仅上报基础信息，状态 offline
            if (!enabled || _manager == null)
            {
                return new PluginModuleStatus
                {
                    Name = Name,
                    Status = "offline",
                    Detail = detail
                };
            }

            try
            {
                var running = _manager.IsRunning();
                detail["running"] = running;
                detail["confPath"] = _manager.ConfPath;
                detail["version"] = _manager.GetVersion();

                string confText;
                try
                {
                    confText = File.Exists(_manager.ConfPath)
                        ? File.ReadAllText(_manager.ConfPath)
                        : _manager.GenerateDefaultConfig();
                }
                catch (Exception ex)
                {
                    _logger?.Debug($"[NginxPlugin] 读取配置失败：{ex.Message}");
                    confText = _manager.GenerateDefaultConfig();
                }
                detail["confText"] = confText;

                return new PluginModuleStatus
                {
                    Name = Name,
                    Status = running ? "online" : "offline",
                    Detail = detail
                };
            }
            catch (Exception ex)
            {
                return new PluginModuleStatus
                {
                    Name = Name,
                    Status = "error",
                    Detail = new Dictionary<string, object> { ["error"] = ex.Message }
                };
            }
        }
    }
}
