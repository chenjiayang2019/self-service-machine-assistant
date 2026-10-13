using System.Reflection;
using System.Text.RegularExpressions;
using ThisDLL.Camera.Abstractions;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Camera.Plugin
{
    /// <summary>已加载插件信息（供 /camera/plugins 查询）</summary>
    public sealed class CameraPluginInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ContractVersion { get; set; }
        public int Priority { get; set; }
        public string[] MatchHardwareIds { get; set; }
        public string Directory { get; set; }
    }

    /// <summary>
    /// 插件宿主：管理已加载插件（按优先级排序），负责插件实例创建、
    /// 设备 → 插件路由（providerId::physicalId 直连 或 硬件 ID 通配匹配）与热重扫。
    /// </summary>
    public sealed class CameraPluginHost
    {
        private sealed class LoadedPlugin
        {
            public CameraPluginManifest Manifest;
            public CameraPluginLoadContext Context;
            public Type ProviderType;
            public string Directory;
        }

        private readonly Logger _logger;
        private readonly List<LoadedPlugin> _plugins = new();
        private readonly Dictionary<string, ICameraProvider> _probes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Regex> _regexCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new();

        public string PluginsRoot { get; }

        public int LoadedCount
        {
            get { lock (_sync) return _plugins.Count; }
        }

        public CameraPluginHost(Logger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            PluginsRoot = ResolvePluginsRoot();
        }

        private static string ResolvePluginsRoot()
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "plugins", "cameras"),
                Path.Combine(Environment.CurrentDirectory, "plugins", "cameras")
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }

        /// <summary>扫描插件目录并加载全部可用插件</summary>
        public void Load()
        {
            lock (_sync)
            {
                _plugins.Clear();
                ClearProbes();

                if (!Directory.Exists(PluginsRoot))
                {
                    _logger.Info($"[PluginHost] 插件目录不存在：{PluginsRoot}");
                    return;
                }

                foreach (var dir in Directory.GetDirectories(PluginsRoot))
                {
                    if (CameraPluginLoader.TryLoad(dir, _logger, out var result))
                    {
                        _plugins.Add(new LoadedPlugin
                        {
                            Manifest = result.Manifest,
                            Context = result.Context,
                            ProviderType = result.ProviderType,
                            Directory = dir
                        });
                        _logger.Info($"[PluginHost] 已加载摄像头插件 '{result.Manifest.Id}' " +
                                     $"(契约 v{result.Manifest.ContractVersion}, 优先级 {result.Manifest.Priority})");
                    }
                }

                _plugins.Sort((a, b) =>
                {
                    var byPriority = b.Manifest.Priority.CompareTo(a.Manifest.Priority);
                    return byPriority != 0 ? byPriority : string.Compare(a.Manifest.Id, b.Manifest.Id, StringComparison.OrdinalIgnoreCase);
                });

                _logger.Info($"[PluginHost] 插件加载完成：{_plugins.Count} 个（{PluginsRoot}）");
            }
        }

        /// <summary>热重扫：卸载后重新扫描（对运行中的会话无影响，仅影响后续 Start）</summary>
        public void Reload()
        {
            lock (_sync)
            {
                ClearProbes();
                foreach (var plugin in _plugins)
                {
                    CameraPluginLoader.TryUnload(plugin.Context);
                }
                _plugins.Clear();
            }
            Load();
        }

        public IReadOnlyList<CameraPluginInfo> GetPluginInfos()
        {
            lock (_sync)
            {
                return _plugins.Select(p => new CameraPluginInfo
                {
                    Id = p.Manifest.Id,
                    Name = p.Manifest.Name,
                    ContractVersion = p.Manifest.ContractVersion,
                    Priority = p.Manifest.Priority,
                    MatchHardwareIds = p.Manifest.MatchHardwareIds ?? Array.Empty<string>(),
                    Directory = p.Directory
                }).ToList();
            }
        }

        /// <summary>创建新的插件实例（一个实例对应一台已打开设备）</summary>
        public ICameraProvider CreateInstance(string providerId)
        {
            lock (_sync)
            {
                var plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, providerId, StringComparison.OrdinalIgnoreCase));
                if (plugin == null)
                {
                    _logger.Warning($"[PluginHost] 未找到插件：{providerId}");
                    return null;
                }

                try
                {
                    return Activator.CreateInstance(plugin.ProviderType) as ICameraProvider;
                }
                catch (Exception ex)
                {
                    _logger.Error($"[PluginHost] 创建插件实例失败：{providerId}", ex);
                    return null;
                }
            }
        }

        /// <summary>获取/创建用于 Enumerate 的探测实例（按插件缓存）</summary>
        private ICameraProvider AcquireProbe(string providerId)
        {
            if (_probes.TryGetValue(providerId, out var probe)) return probe;

            var instance = CreateInstance(providerId);
            if (instance != null)
            {
                _probes[providerId] = instance;
            }
            return instance;
        }

        /// <summary>
        /// 设备 → 插件路由：
        /// 1) deviceId 形如 "providerId::physicalId" 直连；
        /// 2) 按 manifest.matchHardwareIds 通配匹配，再经插件枚举定位物理设备。
        /// </summary>
        public bool TryResolveForDevice(string deviceId, out string providerId, out string physicalId)
        {
            providerId = null;
            physicalId = null;

            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    var id = plugin.Manifest.Id;

                    // 直连格式：providerId::physicalId
                    var prefix = id + "::";
                    if (deviceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        providerId = id;
                        physicalId = deviceId.Substring(prefix.Length);
                        return true;
                    }

                    // 硬件 ID 通配匹配
                    if (!MatchesHardwareIds(plugin.Manifest, deviceId)) continue;

                    var probe = AcquireProbe(id);
                    if (probe == null) continue;

                    try
                    {
                        var descriptors = probe.Enumerate();
                        var hit = descriptors.FirstOrDefault(d =>
                            string.Equals(d.HardwareId, deviceId, StringComparison.OrdinalIgnoreCase)) ??
                          descriptors.FirstOrDefault(d =>
                            !string.IsNullOrEmpty(d.HardwareId) && deviceId.StartsWith(d.HardwareId, StringComparison.OrdinalIgnoreCase));
                        if (hit != null)
                        {
                            providerId = id;
                            physicalId = hit.PhysicalId;
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"[PluginHost] 插件 {id} 枚举设备失败：{ex.Message}");
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 按插件枚举全部物理设备（优先级序）。设备 ID 由主机拼为 "providerId::physicalId"，所见即可开。
        /// </summary>
        public IReadOnlyList<CameraDeviceDescriptor> EnumerateDevices()
        {
            var list = new List<CameraDeviceDescriptor>();
            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    var probe = AcquireProbe(plugin.Manifest.Id);
                    if (probe == null) continue;

                    try
                    {
                        foreach (var d in probe.Enumerate())
                        {
                            list.Add(new CameraDeviceDescriptor
                            {
                                PhysicalId = d.PhysicalId,
                                Name = d.Name,
                                HardwareId = d.HardwareId,
                                ProviderId = plugin.Manifest.Id
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"[PluginHost] 插件 {plugin.Manifest.Id} 枚举设备失败：{ex.Message}");
                    }
                }
            }
            return list;
        }

        /// <summary>获取插件声明的设置页 URL（未声明返回 null）</summary>
        public string GetSettingsPage(string providerId)
        {
            lock (_sync)
            {
                var plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, providerId, StringComparison.OrdinalIgnoreCase));
                if (plugin == null || string.IsNullOrWhiteSpace(plugin.Manifest.SettingsPage)) return null;
                return $"/plugins/{plugin.Manifest.Id}/{plugin.Manifest.SettingsPage.TrimStart('/')}";
            }
        }

        /// <summary>插件静态文件根路径（用于按插件提供文件服务）</summary>
        public bool TryGetPluginFile(string providerId, string fileName, out string filePath)
        {
            filePath = null;
            lock (_sync)
            {
                var plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, providerId, StringComparison.OrdinalIgnoreCase));
                if (plugin == null) return false;
            }

            // 仅允许取插件目录内的文件名（防路径穿越）
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") ||
                fileName.Contains('/') || fileName.Contains('\\'))
            {
                return false;
            }

            var candidate = Path.Combine(PluginsRoot, providerId, fileName);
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
                    foreach (var m in plugin.Manifest.Menu ?? new List<CameraPluginMenuItemDecl>())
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

        /// <summary>读取插件私有配置（plugins/cameras/{id}/config.json），不存在返回 null</summary>
        public string GetPluginConfigJson(string providerId)
        {
            var path = GetPluginConfigPath(providerId);
            return path != null && File.Exists(path) ? File.ReadAllText(path) : null;
        }

        /// <summary>保存插件私有配置（仅允许已加载插件，固定写 config.json）</summary>
        public void SavePluginConfigJson(string providerId, string json)
        {
            var path = GetPluginConfigPath(providerId);
            if (path == null)
            {
                throw new InvalidOperationException($"Plugin not found: {providerId}");
            }
            File.WriteAllText(path, json);
            _logger.Info($"[PluginHost] 插件 {providerId} 私有配置已更新");
        }

        private string GetPluginConfigPath(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId) || providerId.Contains("..") ||
                providerId.Contains('/') || providerId.Contains('\\'))
            {
                return null;
            }

            lock (_sync)
            {
                var exists = _plugins.Any(p =>
                    string.Equals(p.Manifest.Id, providerId, StringComparison.OrdinalIgnoreCase));
                if (!exists) return null;
            }

            return Path.Combine(PluginsRoot, providerId, "config.json");
        }

        /// <summary>获取插件详情：清单信息 + 能力（分辨率/帧率/枚举支持）+ 枚举到的物理设备</summary>
        public object GetPluginDetail(string providerId)
        {
            LoadedPlugin plugin;
            lock (_sync)
            {
                plugin = _plugins.FirstOrDefault(p =>
                    string.Equals(p.Manifest.Id, providerId, StringComparison.OrdinalIgnoreCase));
            }
            if (plugin == null) return null;

            var probe = AcquireProbe(plugin.Manifest.Id);
            CameraCapabilities capabilities = null;
            var devices = new List<CameraDeviceDescriptor>();
            if (probe != null)
            {
                try { capabilities = probe.GetCapabilities(); } catch { }
                try { devices = probe.Enumerate().ToList(); } catch { }
            }

            return new
            {
                id = plugin.Manifest.Id,
                name = plugin.Manifest.Name,
                contractVersion = plugin.Manifest.ContractVersion,
                priority = plugin.Manifest.Priority,
                enabled = plugin.Manifest.Enabled,
                matchHardwareIds = plugin.Manifest.MatchHardwareIds ?? Array.Empty<string>(),
                settingsPage = string.IsNullOrWhiteSpace(plugin.Manifest.SettingsPage)
                    ? null
                    : $"/plugins/{plugin.Manifest.Id}/{plugin.Manifest.SettingsPage.TrimStart('/')}",
                assembly = plugin.Manifest.Assembly,
                type = plugin.Manifest.Type,
                directory = plugin.Directory,
                capabilities = capabilities == null ? null : new
                {
                    resolutions = capabilities.Resolutions,
                    fpsOptions = capabilities.FpsOptions,
                    supportsEnumeration = capabilities.SupportsEnumeration
                },
                devices = devices.Select(d => new
                {
                    physicalId = d.PhysicalId,
                    name = d.Name,
                    hardwareId = d.HardwareId
                }).ToList()
            };
        }

        private bool MatchesHardwareIds(CameraPluginManifest manifest, string deviceId)
        {
            if (manifest.MatchHardwareIds == null || manifest.MatchHardwareIds.Length == 0) return false;

            foreach (var pattern in manifest.MatchHardwareIds)
            {
                try
                {
                    if (!_regexCache.TryGetValue(pattern, out var regex))
                    {
                        regex = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        _regexCache[pattern] = regex;
                    }
                    if (regex.IsMatch(deviceId)) return true;
                }
                catch (ArgumentException ex)
                {
                    _logger.Warning($"[PluginHost] 无效的硬件匹配规则 '{pattern}'：{ex.Message}");
                }
            }
            return false;
        }

        private void ClearProbes()
        {
            foreach (var probe in _probes.Values)
            {
                try { probe?.Dispose(); } catch { }
            }
            _probes.Clear();
        }
    }
}