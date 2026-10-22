using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Reporting;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Infrastructure.Plugin
{
    /// <summary>已加载的通用插件信息</summary>
    public sealed class AppPluginInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ContractVersion { get; set; }
        public int Priority { get; set; }
        public string SettingsPage { get; set; }
        public string Directory { get; set; }
    }

    /// <summary>
    /// 通用应用插件宿主：扫描 plugins/apps 下的插件，按「单例常驻」生命周期管理
    /// （每个插件一个实例，启动时 OnStart、退出时 OnStop），并对外提供静态文件、私有配置、
    /// 状态采集器与菜单项等统一能力。与摄像头插件宿主（按设备实例化）相互独立。
    /// </summary>
    public sealed class AppPluginHost
    {
        private sealed class LoadedPlugin
        {
            public AppPluginManifest Manifest;
            public AppPluginLoadContext Context;
            public Type PluginType;
            public string Directory;
            public IPlugin Instance;
        }

        /// <summary>插件上下文作用域：在宿主提供的公共上下文上叠加插件自身的目录与配置读写</summary>
        private sealed class ScopedContext : PluginCapabilityBase, IPluginContext
        {
            private readonly AppPluginHost _host;
            private readonly string _pluginId;
            private readonly string _pluginDir;
            private readonly IPluginContext _base;

            public ScopedContext(AppPluginHost host, string pluginId, string pluginDir, IPluginContext baseCtx)
            {
                _host = host;
                _pluginId = pluginId;
                _pluginDir = pluginDir;
                _base = baseCtx;
            }

            public IPluginLogger Logger => _base.Logger;
            public string PluginDirectory => _pluginDir;
            public string DeviceId => _base.DeviceId;
            public string ServerBaseUrl => _base.ServerBaseUrl;
            public string AppBaseDirectory => _base.AppBaseDirectory;
            public bool IsUserIdle(int minutes) => _base.IsUserIdle(minutes);
            public int IdleMinutesElapsed() => _base.IdleMinutesElapsed();
            public void PingUserActivity() => _base.PingUserActivity();
            public void ReloadKioskPage() => _base.ReloadKioskPage();
            public void RequestRestart(string reason) => _base.RequestRestart(reason);
            public string GetConfigJson() => _host.GetPluginConfigJson(_pluginId, includeRemote: true);
            public void SaveConfigJson(string json) => _host.SavePluginConfigJson(_pluginId, json);

            /// <summary>
            /// 危险动作的现场确认：**必须显式转发**——插件拿到的是本类而不是 PluginContextAdapter，
            /// 少这一层转发，插件的能力探测就永远返回 null，倒计时窗口根本弹不出来。
            /// 宿主未提供该能力时返回 true（退化为直接执行）。
            /// </summary>
            protected override bool ConfirmDangerousActionCore(string actionText, string detail, int countdownSec, System.Threading.CancellationToken token)
            {
                if (_base is IDangerousActionConfirmer confirmer)
                {
                    return confirmer.ConfirmDangerousAction(actionText, detail, countdownSec, token);
                }
                return true;
            }
        }

        private readonly Logger _logger;
        private readonly RemoteConfigStore _remoteConfigStore;
        private readonly List<LoadedPlugin> _plugins = new();
        private readonly object _sync = new();

        public string PluginsRoot { get; }

        public int LoadedCount
        {
            get { lock (_sync) return _plugins.Count; }
        }

        public AppPluginHost(Logger logger, RemoteConfigStore remoteConfigStore = null)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _remoteConfigStore = remoteConfigStore;
            PluginsRoot = ResolvePluginsRoot();
        }

        private static string ResolvePluginsRoot()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "plugins", "apps"),
                Path.Combine(Environment.CurrentDirectory, "plugins", "apps")
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }

        /// <summary>扫描插件目录并加载全部可用插件（仅解析清单与程序集，不创建实例）</summary>
        public void Load()
        {
            lock (_sync)
            {
                _plugins.Clear();

                if (!Directory.Exists(PluginsRoot))
                {
                    _logger.Info($"[AppPluginHost] 插件目录不存在：{PluginsRoot}");
                    return;
                }

                foreach (var dir in Directory.GetDirectories(PluginsRoot))
                {
                    if (AppPluginLoader.TryLoad(dir, _logger, out var result))
                    {
                        _plugins.Add(new LoadedPlugin
                        {
                            Manifest = result.Manifest,
                            Context = result.Context,
                            PluginType = result.PluginType,
                            Directory = dir
                        });
                        _logger.Info($"[AppPluginHost] 已加载插件 '{result.Manifest.Id}' " +
                                     $"(契约 v{result.Manifest.ContractVersion}, 优先级 {result.Manifest.Priority})");
                    }
                }

                _plugins.Sort((a, b) =>
                {
                    var byPriority = b.Manifest.Priority.CompareTo(a.Manifest.Priority);
                    return byPriority != 0 ? byPriority : string.Compare(a.Manifest.Id, b.Manifest.Id, StringComparison.OrdinalIgnoreCase);
                });

                _logger.Info($"[AppPluginHost] 插件加载完成：{_plugins.Count} 个（{PluginsRoot}）");
            }
        }

        /// <summary>启动全部插件：为每个插件创建单例实例并注入上下文（逐个失败隔离）</summary>
        public void StartAll(IPluginContext ctx)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));

            List<LoadedPlugin> snapshot;
            lock (_sync) snapshot = _plugins.ToList();

            foreach (var plugin in snapshot)
            {
                try
                {
                    if (plugin.Instance != null) continue;

                    var instance = Activator.CreateInstance(plugin.PluginType) as IPlugin;
                    if (instance == null)
                    {
                        _logger.Warning($"[AppPluginHost] 插件 {plugin.Manifest.Id} 实例创建失败（非 IPlugin），跳过");
                        continue;
                    }

                    // 先挂载实例再启动：即使 OnStart 抛异常，状态采集器仍可用（插件内应保持防御式实现）
                    plugin.Instance = instance;
                    var scoped = new ScopedContext(this, plugin.Manifest.Id, plugin.Directory, ctx);
                    instance.OnStart(scoped);
                    _logger.Info($"[AppPluginHost] 插件 {plugin.Manifest.Id} 已启动");
                }
                catch (Exception ex)
                {
                    _logger.Error($"[AppPluginHost] 插件 {plugin.Manifest.Id} 启动失败（已隔离）", ex);
                }
            }
        }

        /// <summary>停止全部插件并释放实例（幂等）</summary>
        public void StopAll()
        {
            List<LoadedPlugin> snapshot;
            lock (_sync) snapshot = _plugins.ToList();

            foreach (var plugin in snapshot)
            {
                try
                {
                    plugin.Instance?.OnStop();
                }
                catch (Exception ex)
                {
                    _logger.Error($"[AppPluginHost] 插件 {plugin.Manifest.Id} 停止失败（已隔离）", ex);
                }
                finally
                {
                    plugin.Instance = null;
                }
            }
        }

        /// <summary>热重扫：停止并卸载后再重新扫描加载（实例被重建，配置随后续 StartAll 生效）</summary>
        public void Reload(IPluginContext ctx)
        {
            StopAll();
            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    AppPluginLoader.TryUnload(plugin.Context);
                }
                _plugins.Clear();
            }
            Load();
            if (ctx != null) StartAll(ctx);
        }

        public IReadOnlyList<AppPluginInfo> GetInfos()
        {
            lock (_sync)
            {
                return _plugins.Select(p => new AppPluginInfo
                {
                    Id = p.Manifest.Id,
                    Name = p.Manifest.Name,
                    ContractVersion = p.Manifest.ContractVersion,
                    Priority = p.Manifest.Priority,
                    SettingsPage = string.IsNullOrWhiteSpace(p.Manifest.SettingsPage)
                        ? null
                        : $"/plugins/{p.Manifest.Id}/{p.Manifest.SettingsPage.TrimStart('/')}",
                    Directory = p.Directory
                }).ToList();
            }
        }

        /// <summary>获取全部插件状态采集器（适配为主程序上报 SPI）；未实现 IPluginStatusProvider 的插件不参与</summary>
        public IReadOnlyList<IHardwareStatusProvider> GetStatusProviders()
        {
            var list = new List<IHardwareStatusProvider>();
            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    if (!typeof(IPluginStatusProvider).IsAssignableFrom(plugin.PluginType)) continue;
                    list.Add(new PluginStatusProviderAdapter(this, plugin.Manifest.Id));
                }
            }
            return list;
        }

        /// <summary>获取插件当前的状态采集实现（未启动或未实现时返回 null）</summary>
        internal IPluginStatusProvider ResolveStatusProvider(string pluginId)
        {
            lock (_sync)
            {
                var plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
                return plugin?.Instance as IPluginStatusProvider;
            }
        }

        /// <summary>获取插件声明的设置页 URL（未声明返回 null）</summary>
        public string GetSettingsPage(string pluginId)
        {
            lock (_sync)
            {
                var plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
                if (plugin == null || string.IsNullOrWhiteSpace(plugin.Manifest.SettingsPage)) return null;
                return $"/plugins/{plugin.Manifest.Id}/{plugin.Manifest.SettingsPage.TrimStart('/')}";
            }
        }

        /// <summary>插件静态文件绝对路径（仅允许取插件目录内的文件名，防路径穿越）</summary>
        public bool TryGetPluginFile(string pluginId, string fileName, out string filePath)
        {
            filePath = null;
            lock (_sync)
            {
                var exists = _plugins.Any(p =>
                    string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
                if (!exists) return false;
            }

            if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Contains("..") ||
                pluginId.Contains('/') || pluginId.Contains('\\'))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") ||
                fileName.Contains('/') || fileName.Contains('\\'))
            {
                return false;
            }

            var candidate = Path.Combine(PluginsRoot, pluginId, fileName);
            if (!File.Exists(candidate)) return false;
            filePath = candidate;
            return true;
        }

        /// <summary>合并所有插件注册的菜单项（按 order 排序），url 指向插件静态文件</summary>
        public IReadOnlyList<object> GetMenuItems()
        {
            var items = new List<object>();
            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    foreach (var m in plugin.Manifest.Menu ?? new List<AppPluginMenuItemDecl>())
                    {
                        if (string.IsNullOrWhiteSpace(m?.Id) || string.IsNullOrWhiteSpace(m.Page)) continue;
                        items.Add(new
                        {
                            pluginId = plugin.Manifest.Id,
                            pluginName = plugin.Manifest.Name,
                            itemId = $"{plugin.Manifest.Id}.{m.Id}",
                            title = string.IsNullOrWhiteSpace(m.Title) ? m.Id : m.Title,
                            order = m.Order,
                            url = $"/plugins/{plugin.Manifest.Id}/{m.Page.TrimStart('/')}"
                        });
                    }
                }
            }
            return items.OrderBy(i => i.GetType().GetProperty("order").GetValue(i)).ToList();
        }

        /// <summary>
        /// 读取插件私有配置（plugins/apps/{id}/config.json），不存在返回 null。
        /// includeRemote=true 时叠加控制中心下发的覆盖项（供插件运行时热读，磁盘文件不变）；
        /// 默认 false，插件设置页读取的仍是本地 config.json，不会出现不可编辑的强制值。
        /// </summary>
        public string GetPluginConfigJson(string pluginId, bool includeRemote = false)
        {
            var path = GetPluginConfigPath(pluginId);
            var local = path != null && File.Exists(path) ? File.ReadAllText(path) : null;

            if (!includeRemote) return local;
            return _remoteConfigStore?.MergePluginConfigJson(pluginId, local) ?? local;
        }

        /// <summary>保存插件私有配置（仅允许已加载插件，固定写 config.json）</summary>
        public void SavePluginConfigJson(string pluginId, string json)
        {
            var path = GetPluginConfigPath(pluginId);
            if (path == null)
            {
                throw new InvalidOperationException($"Plugin not found: {pluginId}");
            }
            File.WriteAllText(path, json);
            _logger.Info($"[AppPluginHost] 插件 {pluginId} 私有配置已更新");
        }

        private string GetPluginConfigPath(string pluginId)
        {
            if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Contains("..") ||
                pluginId.Contains('/') || pluginId.Contains('\\'))
            {
                return null;
            }

            lock (_sync)
            {
                var exists = _plugins.Any(p =>
                    string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
                if (!exists) return null;
            }

            return Path.Combine(PluginsRoot, pluginId, "config.json");
        }
    }
}
