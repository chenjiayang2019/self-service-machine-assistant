using System.Net.Http;
using System.Text.Json;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.RemoteConfig
{
    /// <summary>
    /// 远程配置服务：进程启动（含升级重启后的程序版本变更）与运行期轮询时，向控制中心请求终端配置项。
    /// - 拉取模型与状态上报/远程升级一致：终端主动轮询 /api/terminal/config
    /// - 命中项仅覆盖内存（Settings 与插件配置读取结果），本地 settings.xml / config.json 不被改写
    /// - 控制中心未下发的键按本地基线回落（「没有的走本地」）；拉取失败保留既有覆盖，且不影响任何既有业务
    /// - 总开关 Settings.RemoteConfig.Enabled，关闭后不发任何请求
    /// </summary>
    public sealed class RemoteConfigService : IDisposable
    {
        private const string ConfigPath = "/api/terminal/config";

        // 直连控制中心，禁用系统代理（与 StatusReportService 同理：绝对 URI 形式会被部分服务端误判为页面路径）
        private static readonly HttpClient HttpClient = new(TerminalAuth.CreateHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        // 配置契约**唯一来源**：admin/scripts/export-config-schema.mjs 由管理端 configSchema.ts 生成的
        // admin/config-schema.json（构建期以 EmbeddedResource 打入），启动时由 ApplySchemaIfNeeded 填充。
        // csproj 有构建期守卫：该文件缺失或 0 键 ⇒ 构建失败，从编译期杜绝"退化为没有来源"。
        private static readonly Dictionary<string, ConfigKeySpec> MainKeys = new(StringComparer.Ordinal);

        private static readonly Dictionary<string, Dictionary<string, ConfigKeySpec>> PluginKeys =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly ServerConfigService _serverConfigService;
        private readonly RemoteConfigStore _store;

        private CancellationTokenSource _cts;
        private Task _loop;
        private string _appliedVersion = "0";
        private int _consecutiveFailures;
        private readonly ManualResetEventSlim _trigger = new(false);

        public RemoteConfigService(
            Settings settings,
            Logger logger,
            ServerConfigService serverConfigService,
            RemoteConfigStore store)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _serverConfigService = serverConfigService ?? throw new ArgumentNullException(nameof(serverConfigService));
            _store = store ?? throw new ArgumentNullException(nameof(store));

            ApplySchemaIfNeeded(_logger);
        }

        private static bool _schemaApplied;

        /// <summary>
        /// 用「配置契约唯一来源」产物（admin/config-schema.json，构建期以 EmbeddedResource 打入）重建键表，
        /// 消除与后端 configSchema.ts 的手写双份漂移。
        /// **叠加式**：手写表保留为兜底；JSON 缺失/解析失败/解析出空表 ⇒ 直接返回、不动手写表，绝不导致配置被拒。
        /// </summary>
        private static void ApplySchemaIfNeeded(Logger logger)
        {
            if (_schemaApplied) return;
            _schemaApplied = true;
            try
            {
                var assembly = typeof(RemoteConfigService).Assembly;
                var resource = assembly.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("config-schema.json", StringComparison.OrdinalIgnoreCase));
                if (resource == null)
                {
                    logger?.Error("[RemoteConfig] 未找到嵌入的 config-schema.json：将忽略全部下发配置（csproj 构建期守卫应已拦截此情况）");
                    return;
                }

                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream == null) return;
                using var reader = new StreamReader(stream);
                using var doc = JsonDocument.Parse(reader.ReadToEnd());
                if (!doc.RootElement.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array) return;

                var main = new Dictionary<string, ConfigKeySpec>(StringComparer.Ordinal);
                var plugin = new Dictionary<string, Dictionary<string, ConfigKeySpec>>(StringComparer.OrdinalIgnoreCase);
                foreach (var el in keys.EnumerateArray())
                {
                    var key = el.TryGetProperty("key", out var k) ? k.GetString() : null;
                    var type = el.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(type)) continue;

                    var spec = new ConfigKeySpec(
                        MapSchemaType(type),
                        Num(el, "min"),
                        Num(el, "max"),
                        Num(el, "maxLength"));

                    if (key.StartsWith("plugin.", StringComparison.Ordinal))
                    {
                        var parts = key.Split('.');
                        if (parts.Length < 3) continue;
                        if (!plugin.TryGetValue(parts[1], out var bucket))
                        {
                            bucket = new Dictionary<string, ConfigKeySpec>(StringComparer.Ordinal);
                            plugin[parts[1]] = bucket;
                        }
                        bucket[parts[2]] = spec;
                    }
                    else
                    {
                        main[key] = spec;
                    }
                }

                if (main.Count == 0 && plugin.Count == 0)
                {
                    logger?.Error("[RemoteConfig] config-schema.json 未解析出任何配置项：将忽略全部下发配置（请重新运行 admin/scripts/export-config-schema.mjs 并重建终端）");
                    return;
                }

                MainKeys.Clear();
                foreach (var kv in main) MainKeys[kv.Key] = kv.Value;
                PluginKeys.Clear();
                foreach (var kv in plugin) PluginKeys[kv.Key] = kv.Value;

                logger?.Info($"[RemoteConfig] 已从 config-schema.json 重建契约表（主程序 {main.Count} 项，插件 {plugin.Count} 组）");
            }
            catch (Exception ex)
            {
                // 任何异常都保留手写兜底表：契约加载绝不能影响配置拉取
                logger?.Debug($"[RemoteConfig] 读取 config-schema.json 失败，使用手写兜底表：{ex.Message}");
            }
        }

        private static int Num(JsonElement el, string name) =>
            el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

        private static ConfigValueType MapSchemaType(string type) => type switch
        {
            "bool" => ConfigValueType.Bool,
            "int" => ConfigValueType.Int,
            _ => ConfigValueType.String
        };

        /// <summary>当前程序版本（升级重启后即变更，作为「版本号变更后重新拉取」的判定依据）</summary>
        public static string AppVersion =>
            typeof(RemoteConfigService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        /// <summary>最近一次成功上报给控制中心的配置版本号</summary>
        public string AppliedVersion => _appliedVersion;

        /// <summary>
        /// 已生效的「控制中心下发配置」快照：当前被接管的键与生效值、配置版本号、拉取状态。
        /// 供本机管理页「连接配置 → 终端配置」展示（只读，不触发任何拉取）。
        /// </summary>
        public object GetAppliedSnapshot()
        {
            return new
            {
                enabled = _settings.RemoteConfig?.Enabled == true,
                appVersion = AppVersion,
                appliedVersion = _appliedVersion,
                checkIntervalMin = IntervalMinutes,
                baseUrl = _serverConfigService.ResolveBaseUrl(),
                mainItems = _settings.GetRemoteAppliedSnapshot(),
                pluginItems = _store.GetOverridesSnapshot(),
                allKeys = BuildAllKeys()
            };
        }

        /// <summary>
        /// 全部受管配置项（键表来自 config-schema.json，即"所有配置项"）+ 每项的当前生效值与是否被控制中心接管，
        /// 供本机管理页「连接配置 → 终端配置」展示全量清单并标出"哪些被改过"。
        /// </summary>
        private List<object> BuildAllKeys()
        {
            var list = new List<object>();
            var managed = new HashSet<string>(_settings.RemoteManagedKeys, StringComparer.Ordinal);
            var pluginOverrides = _store.GetOverridesSnapshot();

            foreach (var key in MainKeys.Keys)
            {
                object current = null;
                try { _settings.TryGetEffective(key, out current); }
                catch (Exception ex) { _logger.Debug($"[RemoteConfig] 读取键 {key} 的当前值失败：{ex.Message}"); }
                var isManaged = managed.Contains(key);
                var local = isManaged ? (_settings.GetRemoteLocalBaseline(key) ?? current) : current;
                list.Add(new { key, scope = "main", managed = isManaged, value = current, localValue = local });
            }

            var pluginTypes = new HashSet<string>(PluginKeys.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var pluginId in pluginTypes)
            {
                var specs = PluginKeys[pluginId];
                pluginOverrides.TryGetValue(pluginId, out var overrides);
                var localValues = LoadPluginLocalValues(pluginId);
                foreach (var prop in specs.Keys)
                {
                    var fullKey = $"plugin.{pluginId}.{prop}";
                    object remoteValue = null;
                    var isManaged = overrides != null && overrides.TryGetValue(prop, out remoteValue);
                    object localValue = null;
                    if (localValues != null && localValues.TryGetValue(prop, out var lv)) localValue = lv;

                    list.Add(new
                    {
                        key = fullKey,
                        scope = "plugin",
                        managed = isManaged,
                        // 当前生效值：控制中心下发优先，否则取插件本地 config.json（原先恒为 null，管理页看不到插件实际值）
                        value = isManaged ? remoteValue : localValue,
                        localValue
                    });
                }
            }
            return list;
        }

        /// <summary>
        /// 读取插件本地 config.json 的键值，供管理页展示「当前生效值 / 本地值」。
        /// 读不到或格式异常一律返回 null —— 纯展示用途，绝不影响配置拉取。
        /// </summary>
        private static Dictionary<string, object> LoadPluginLocalValues(string pluginId)
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "plugins", "apps", pluginId, "config.json");
                if (!File.Exists(path)) return null;

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

                var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    map[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.True => (object)true,
                        JsonValueKind.False => false,
                        JsonValueKind.Number => p.Value.TryGetInt64(out var l) ? l : p.Value.GetDouble(),
                        JsonValueKind.String => p.Value.GetString(),
                        JsonValueKind.Null => null,
                        _ => p.Value.GetRawText()
                    };
                }
                return map;
            }
            catch { return null; }
        }

        /// <summary>
        /// 一键重置：清除本机已生效的全部下发覆盖，回落到本地配置。
        /// **注意**：仅清本机覆盖；若控制中心仍在持续下发这些键，下个拉取周期会重新应用（永久取消需在后台删除该项）。
        /// </summary>
        public void ResetRemoteOverrides()
        {
            _settings.RevertRemoteAll();
            _store.Clear();
            _appliedVersion = "0";
            _logger.Info("[RemoteConfig] 已一键重置：清除全部下发覆盖，回落本地配置（若后台仍在下发，下个周期会重新应用）");
        }

        /// <summary>
        /// 立即触发一次拉取（上报服务发现配置版本变更时调用），让配置在 ~1 个上报周期内生效。
        /// 只唤醒等待中的轮询，不并发发请求；未启用/未启动时为空操作。
        /// </summary>
        public void TriggerNow()
        {
            try { _trigger.Set(); } catch { }
        }

        /// <summary>启动后台拉取循环（首次拉取立即执行，不阻塞调用线程/UI）</summary>
        public void Start()
        {
            if (_loop != null) return;

            if (_settings.RemoteConfig?.Enabled != true)
            {
                _logger.Info("[RemoteConfig] 未启用（RemoteConfig.Enabled=false），跳过远程配置拉取");
                return;
            }

            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoop(_cts.Token));
            _logger.Info($"[RemoteConfig] 已启动（拉取周期={IntervalMinutes}min，程序版本={AppVersion}）");
        }

        private int IntervalMinutes => Math.Max(1, _settings.RemoteConfig?.CheckIntervalMin ?? 5);

        private async Task RunLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var outcome = FetchOutcome.Skipped;
                try
                {
                    outcome = await FetchAndApplyAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // 只有「服务自身退出」才终止轮询。请求超时（cts.CancelAfter 触发的 TaskCanceledException）
                    // 属于普通失败，绝不能等同退出——原实现会因此永久停掉配置拉取（服务端慢一次就再也不拉）。
                    break;
                }
                catch (Exception ex)
                {
                    // 拉取失败保留既有覆盖，不使用本地兜底清空，避免网络抖动导致配置反复跳变
                    _logger.Warning($"[RemoteConfig] 拉取异常（保留既有配置）：{ex.Message}");
                    outcome = FetchOutcome.Failed;
                }

                if (outcome == FetchOutcome.Failed)
                {
                    Interlocked.Increment(ref _consecutiveFailures);
                }
                else if (outcome == FetchOutcome.Applied || outcome == FetchOutcome.NotModified)
                {
                    Interlocked.Exchange(ref _consecutiveFailures, 0);
                }

                // 等待下一轮：可被 TriggerNow 提前唤醒；失败时指数退避
                try
                {
                    _trigger.Wait(ComputeWait(outcome), token);
                    _trigger.Reset();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// 下次拉取等待时长：正常=配置周期；连续失败时**先做有界快重试，再按 2 的幂退避**
        /// （5→10→20→30 分钟封顶）。既避免控制中心故障期间被所有终端按固定节拍持续冲击，
        /// 又不会因「终端先起、后台后起」而空等一个完整周期（实测该窗口最长 5 分钟，
        /// 表现为"配置明明下发了、插件就是不启动"）。任一次成功立即回到正常周期。
        /// </summary>
        private TimeSpan ComputeWait(FetchOutcome outcome)
        {
            var baseMinutes = IntervalMinutes;
            if (outcome != FetchOutcome.Failed)
            {
                return TimeSpan.FromMinutes(baseMinutes);
            }

            var failures = Math.Max(1, Volatile.Read(ref _consecutiveFailures));

            // 前 3 次失败：1 分钟快重试。最多多 3 次请求（有界），对服务端压力可忽略，
            // 覆盖启动/重启瞬间后台尚未就绪、或网络刚从断到通的场景。
            if (failures <= 3) return TimeSpan.FromMinutes(1);

            // 第 4 次起进入退避阶梯：base / 2× / 4× / 8×，30 分钟封顶
            var factor = Math.Pow(2, Math.Min(failures - 4, 3));
            return TimeSpan.FromMinutes(Math.Min(baseMinutes * factor, 30));
        }

        /// <summary>单轮拉取结果（驱动失败计数、退避与日志）</summary>
        private enum FetchOutcome
        {
            /// <summary>拉取并应用成功</summary>
            Applied,
            /// <summary>版本未变（服务端轻量响应），无需应用</summary>
            NotModified,
            /// <summary>拉取失败（网络/超时/HTTP 错误/响应非法）</summary>
            Failed,
            /// <summary>未配置服务器地址，跳过本轮</summary>
            Skipped
        }

        private async Task<FetchOutcome> FetchAndApplyAsync(CancellationToken token)
        {
            var baseUrl = _serverConfigService.ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                _logger.Debug("[RemoteConfig] 未配置服务器地址，跳过本次拉取");
                return FetchOutcome.Skipped;
            }

            var url = $"{baseUrl}{ConfigPath}"
                      + $"?deviceId={Uri.EscapeDataString(MachineId.Get())}"
                      + $"&currentVersion={Uri.EscapeDataString(AppVersion)}"
                      + $"&configVersion={Uri.EscapeDataString(_appliedVersion)}"
                      + "&conditional=1"; // 声明支持「版本未变返回轻量响应」，旧版终端不带此参数（保证向后兼容）

            var timeoutMs = Math.Max(_settings.Reporting?.TimeoutMs ?? 5000, 5000);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);

            using var response = await HttpClient.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.Warning($"[RemoteConfig] 控制中心返回 HTTP {(int)response.StatusCode}，保留既有配置");
                return FetchOutcome.Failed;
            }

            var body = await response.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                _logger.Debug("[RemoteConfig] 响应缺少 data 节点，保留既有配置");
                return FetchOutcome.Failed;
            }

            var version = data.TryGetProperty("configVersion", out var versionEl) ? Scalar(versionEl) : "0";

            // 版本未变：服务端只回轻量响应，跳过解析与应用（省掉每轮的赋值与日志噪音）
            if (data.TryGetProperty("notModified", out var notModifiedEl) && notModifiedEl.ValueKind == JsonValueKind.True)
            {
                _appliedVersion = version;
                _logger.Debug($"[RemoteConfig] 配置未变更（configVersion={version}），跳过应用");
                return FetchOutcome.NotModified;
            }

            var items = ConvertMainItems(data.TryGetProperty("items", out var itemsEl) ? itemsEl : default);
            var pluginItems = ConvertPluginItems(data.TryGetProperty("pluginItems", out var pluginEl) ? pluginEl : default);

            var applied = _settings.ApplyRemoteBatch(items);
            _store.Apply(pluginItems, version);
            _appliedVersion = version;

            var detail = items.Count > 0 ? $"，生效项={string.Join(",", items.Keys)}" : "";
            _logger.Info($"[RemoteConfig] 拉取完成（configVersion={version}，主程序项={applied}，插件覆盖={pluginItems.Count} 个{detail}）");
            return FetchOutcome.Applied;
        }

        // ---------- 响应解析与校验（未知键/越界值静默忽略并记日志） ----------

        private Dictionary<string, object> ConvertMainItems(JsonElement itemsEl)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            if (itemsEl.ValueKind != JsonValueKind.Object) return result;

            foreach (var prop in itemsEl.EnumerateObject())
            {
                if (!MainKeys.TryGetValue(prop.Name, out var spec))
                {
                    _logger.Debug($"[RemoteConfig] 忽略不受支持的配置项：{prop.Name}");
                    continue;
                }
                if (TryConvert(prop.Value, spec, prop.Name, out var typed))
                {
                    result[prop.Name] = typed;
                }
            }
            return result;
        }

        private Dictionary<string, Dictionary<string, object>> ConvertPluginItems(JsonElement pluginEl)
        {
            var result = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            if (pluginEl.ValueKind != JsonValueKind.Object) return result;

            foreach (var pluginProp in pluginEl.EnumerateObject())
            {
                if (!PluginKeys.TryGetValue(pluginProp.Name, out var specs))
                {
                    _logger.Debug($"[RemoteConfig] 忽略不受支持的插件配置：{pluginProp.Name}");
                    continue;
                }
                if (pluginProp.Value.ValueKind != JsonValueKind.Object) continue;

                var values = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var prop in pluginProp.Value.EnumerateObject())
                {
                    if (!specs.TryGetValue(prop.Name, out var spec))
                    {
                        _logger.Debug($"[RemoteConfig] 忽略不受支持的插件配置项：{pluginProp.Name}.{prop.Name}");
                        continue;
                    }
                    if (TryConvert(prop.Value, spec, $"{pluginProp.Name}.{prop.Name}", out var typed))
                    {
                        values[prop.Name] = typed;
                    }
                }

                if (values.Count > 0)
                {
                    result[pluginProp.Name] = values;
                }
            }
            return result;
        }

        private bool TryConvert(JsonElement el, ConfigKeySpec spec, string label, out object typed)
        {
            typed = null;
            switch (spec.Type)
            {
                case ConfigValueType.Bool:
                    if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
                    {
                        typed = el.GetBoolean();
                        return true;
                    }
                    if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out var asBool))
                    {
                        typed = asBool;
                        return true;
                    }
                    break;

                case ConfigValueType.Int:
                    if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var asInt))
                    {
                        break;
                    }
                    if (asInt < spec.Min || asInt > spec.Max)
                    {
                        _logger.Debug($"[RemoteConfig] 忽略越界配置项 {label}={asInt}（允许 {spec.Min}~{spec.Max}）");
                        return false;
                    }
                    typed = asInt;
                    return true;

                case ConfigValueType.String:
                    if (el.ValueKind != JsonValueKind.String) break;
                    var asString = el.GetString() ?? "";
                    if (spec.MaxLength > 0 && asString.Length > spec.MaxLength)
                    {
                        _logger.Debug($"[RemoteConfig] 忽略超长配置项 {label}（最大 {spec.MaxLength} 字符）");
                        return false;
                    }
                    typed = asString;
                    return true;
            }

            _logger.Debug($"[RemoteConfig] 忽略类型非法的配置项：{label}");
            return false;
        }

        private static string Scalar(JsonElement el)
        {
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString() ?? "0",
                JsonValueKind.Number => el.GetRawText(),
                _ => "0"
            };
        }

        public void Dispose()
        {
            try
            {
                _cts?.Cancel();
                _loop?.Wait(2000);
                _cts?.Dispose();
                _trigger?.Dispose();
            }
            catch { }
        }

        private enum ConfigValueType
        {
            Bool,
            Int,
            String
        }

        private sealed class ConfigKeySpec
        {
            public readonly ConfigValueType Type;
            public readonly int Min;
            public readonly int Max;
            public readonly int MaxLength;

            public ConfigKeySpec(ConfigValueType type, int min = 0, int max = 0, int maxLength = 0)
            {
                Type = type;
                Min = min;
                Max = max;
                MaxLength = maxLength;
            }
        }
    }
}
