using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.SysMgr
{
    /// <summary>
    /// 系统管理插件（单例常驻）：由后台下发系统级命令（重启程序 / 系统重启 / 关机），
    /// 仅在自助机无人使用时执行并回报结果。
    /// 插件通过宿主上下文（IPluginContext）访问日志、路径、空闲判定与私有配置，
    /// 不依赖主程序任何类型，可整体从 plugins/apps 目录启停或移除。
    /// </summary>
    public sealed class SystemPlugin : IPlugin, IPluginStatusProvider
    {
        private readonly SystemConfig _config = new SystemConfig();

        private IPluginContext _ctx;
        private IPluginLogger _logger;
        private SystemTaskService _service;

        public string Id => "system";

        /// <summary>同时作为 IPlugin 展示名与状态模块名（后台约定模块名为 sysmgr，避免与主程序 system 状态模块重名）</summary>
        public string Name => "sysmgr";

        public void OnStart(IPluginContext ctx)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _logger = ctx.Logger;

            // 首次读取私有配置（后续由任务服务循环热刷新）
            _config.ApplyJson(ctx.GetConfigJson());

            _service = new SystemTaskService(_config, _logger, ctx);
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
                _logger?.Warning($"[SystemPlugin] 停止任务服务异常：{ex.Message}");
            }
            finally
            {
                _service = null;
            }
        }

        // ---------- 状态采集（模块名 sysmgr，detail 键与后台契约保持一致） ----------

        public PluginModuleStatus Collect()
        {
            var enabled = _config.Enabled;

            var detail = new Dictionary<string, object>
            {
                ["enabled"] = enabled
            };

            var snap = _service?.GetStatus();

            // 未启用或未初始化：仅上报基础信息，状态 offline
            if (!enabled || snap == null)
            {
                return new PluginModuleStatus
                {
                    Name = Name,
                    Status = "offline",
                    Detail = detail
                };
            }

            detail["phase"] = snap.Phase ?? "idle";
            detail["message"] = snap.Message ?? "";
            detail["currentTaskId"] = snap.CurrentTaskId ?? "";
            detail["isIdle"] = snap.IsIdle;
            detail["idleMinutesElapsed"] = snap.IdleMinutesElapsed;
            detail["lastAction"] = snap.LastAction ?? "";

            return new PluginModuleStatus
            {
                Name = Name,
                Status = "online",
                Detail = detail
            };
        }
    }
}
