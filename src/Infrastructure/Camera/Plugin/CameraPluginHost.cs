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
        /// 跨插件按归一化 PnP 实例路径去重：同一颗物理红外头可能被 dshow(WMI) 与 winrt(SENSOR_CAMERA)
        /// 各报一次，保留优先级更高的 provider（uvc.winrt 高于 uvc.dshow），丢弃永远打不开的 dshow IR 记录。
        /// </summary>
        public IReadOnlyList<CameraDeviceDescriptor> EnumerateDevices()
        {
            var raw = new List<CameraDeviceDescriptor>();
            Dictionary<string, int> prioById;
            lock (_sync)
            {
                prioById = _plugins.ToDictionary(p => p.Manifest.Id, p => p.Manifest.Priority,
                    StringComparer.OrdinalIgnoreCase);
                foreach (var plugin in _plugins)
                {
                    var probe = AcquireProbe(plugin.Manifest.Id);
                    if (probe == null) continue;

                    try
                    {
                        foreach (var d in probe.Enumerate())
                        {
                            raw.Add(new CameraDeviceDescriptor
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

            // 跨插件按归一化 PnP 实例去重：同一物理设备只保留优先级更高的 provider 的那条记录。
            var deduped = new List<CameraDeviceDescriptor>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in raw)
            {
                var key = NormalizePnpInstance(d.HardwareId ?? d.PhysicalId ?? "");
                if (!string.IsNullOrEmpty(key))
                {
                    if (seen.TryGetValue(key, out var idx))
                    {
                        var existing = deduped[idx];
                        var curPrio = prioById.TryGetValue(d.ProviderId, out var cp) ? cp : 0;
                        var exPrio = prioById.TryGetValue(existing.ProviderId, out var ep) ? ep : 0;
                        if (curPrio > exPrio)
                        {
                            _logger.Info($"[PluginHost] 设备去重（PnP {key}）：改用高优先级插件 {d.ProviderId} 提供（原 {existing.ProviderId}）。");
                            deduped[idx] = d;
                        }
                        else
                        {
                            _logger.Info($"[PluginHost] 设备去重（PnP {key}）：保留 {existing.ProviderId}，丢弃重复记录 {d.ProviderId}。");
                        }
                        continue;
                    }

                    seen[key] = deduped.Count;
                    deduped.Add(d);
                }
                else
                {
                    // 无法归一化的（虚拟/合成设备，如 demo.sim）原样保留
                    deduped.Add(d);
                }
            }

            return deduped;
        }

        /// <summary>
        /// 将各后端给出的设备硬件 ID 归一化为可比较的 PnP 实例键：
        /// dshow/WMI 给的是 "USB\VID_xxxx&PID_xxxx&MI_xx\实例"（反斜杠、无 GUID），
        /// winrt 给的是 "\\?\USB#VID_xxxx&PID_xxxx#MI_xx#实例#{类别GUID}\GLOBAL"（# 分隔、带类别 GUID 与 GLOBAL 后缀）。
        /// 二者归一化后指向同一颗物理设备，从而能跨插件去重。无法识别的返回空串（交由调用方原样保留）。
        /// </summary>
        private static string NormalizePnpInstance(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim().ToUpperInvariant();
            // 去掉类别 GUID 段（形如 {24E552D7-...}）
            s = Regex.Replace(s, @"\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}", "");
            // # 与 \ 统一为 \
            s = s.Replace('#', '\\');
            // 去掉 \\?\ 前缀
            if (s.StartsWith("\\\\?\\", StringComparison.Ordinal)) s = s.Substring(4);
            // 去掉 \GLOBAL 后缀
            if (s.EndsWith("\\GLOBAL", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 7);
            // 压缩多余分隔符并去首尾 \
            s = Regex.Replace(s, @"\\+", "\\").Trim('\\');
            // 仅当含 USB 实例特征时视为可去重键，避免误并无关设备
            return s.Contains("VID_") && s.Contains("PID_") ? s : string.Empty;
        }

        /// <summary>
        /// 聚合所有已加载插件的真实采集能力（分辨率/帧率并集去重，跨插件缓存）。
        /// 单插件实例缓存其 GetCapabilities（AcquireProbe 复用同一实例）；本方法再跨插件取并集。
        /// 任何插件抛异常都被吞掉，返回 null 表示完全无法获取（交由调用方回退默认值）。
        /// </summary>
        /// <summary>
        /// 后台预热能力探测。
        ///
        /// 首次 <see cref="GetAggregatedCapabilities"/> 需要为每个插件创建并初始化探针
        /// （加载插件、枚举设备、查询格式），实测约 18 秒；之后走的是已缓存的探针，约 2ms。
        /// 不预热的话，设置页第一次打开会卡 18 秒，用户会以为卡死。
        ///
        /// 这里在启动后异步跑一次，把成本挪出用户请求路径。
        /// 注意：预热期间若有并发的 schema 请求，会与本方法争同一个 _sync 锁而等待
        /// —— 与「不预热时第一个请求阻塞」是同一代价，只是发生时机从用户操作挪到了启动阶段。
        /// </summary>
        public void WarmUpInBackground()
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var capabilities = GetAggregatedCapabilities();
                    _logger.Info($"[PluginHost] 能力探测预热完成：{sw.ElapsedMilliseconds}ms，" +
                                 $"{capabilities?.Resolutions?.Count ?? 0} 个分辨率 / {capabilities?.FpsOptions?.Count ?? 0} 个帧率");
                }
                catch (Exception ex)
                {
                    // 预热失败不影响功能，首次真实请求会重新尝试
                    _logger.Warning($"[PluginHost] 能力探测预热失败（不影响功能）：{ex.Message}");
                }
            });
        }

        public CameraCapabilities GetAggregatedCapabilities()
        {            var resolutions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fpsOptions = new HashSet<int>();
            var any = false;
            lock (_sync)
            {
                foreach (var plugin in _plugins)
                {
                    try
                    {
                        var probe = AcquireProbe(plugin.Manifest.Id);
                        if (probe == null) continue;
                        var cap = probe.GetCapabilities();
                        if (cap == null) continue;
                        any = true;
                        if (cap.Resolutions != null)
                        {
                            foreach (var r in cap.Resolutions)
                            {
                                if (!string.IsNullOrWhiteSpace(r)) resolutions.Add(r);
                            }
                        }
                        if (cap.FpsOptions != null)
                        {
                            foreach (var f in cap.FpsOptions) fpsOptions.Add(f);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"[PluginHost] 聚合能力时插件 {plugin.Manifest.Id} 失败：{ex.Message}");
                    }
                }
            }

            if (!any) return null;
            return new CameraCapabilities
            {
                Resolutions = resolutions.OrderBy(ParseRes).ToArray(),
                FpsOptions = fpsOptions.OrderBy(x => x).ToArray(),
                SupportsEnumeration = true
            };
        }

        private static (int Width, int Height) ParseRes(string resolution)
        {
            var parts = resolution.Split('x');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var w) &&
                int.TryParse(parts[1], out var h))
            {
                return (w, h);
            }
            return (0, 0);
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
                // 能力探测失败不阻断设备列表，但必须留痕：否则「相机能力为空」在现场无从排查
                try { capabilities = probe.GetCapabilities(); }
                catch (Exception ex) { _logger.Warning($"[CameraPluginHost] 插件 {plugin.Manifest.Id} 能力探测失败：{ex.Message}"); }

                try { devices = probe.Enumerate().ToList(); }
                catch (Exception ex) { _logger.Warning($"[CameraPluginHost] 插件 {plugin.Manifest.Id} 设备枚举失败：{ex.Message}"); }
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