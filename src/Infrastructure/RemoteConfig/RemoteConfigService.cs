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
        private static readonly HttpClient HttpClient = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>允许远程管控的主程序配置键（键名即与控制中心的唯一契约，需与管理端 configSchema 保持一致）</summary>
        private static readonly Dictionary<string, ConfigKeySpec> MainKeys = new(StringComparer.Ordinal)
        {
            ["reporting.enabled"] = new(ConfigValueType.Bool),
            ["reporting.intervalSec"] = new(ConfigValueType.Int, 10, 3600),
            ["reporting.deviceName"] = new(ConfigValueType.String, maxLength: 64),
            ["upgrade.enabled"] = new(ConfigValueType.Bool),
            ["upgrade.checkIntervalMin"] = new(ConfigValueType.Int, 1, 1440),
            ["notification.showConnectionToast"] = new(ConfigValueType.Bool),
            ["security.maxPasswordAttempts"] = new(ConfigValueType.Int, 1, 20),
            ["security.lockoutMinutes"] = new(ConfigValueType.Int, 1, 1440),
            ["security.exitGestureCount"] = new(ConfigValueType.Int, 1, 20),
            ["security.exitGestureWindowMs"] = new(ConfigValueType.Int, 500, 60000)
        };

        /// <summary>允许远程管控的插件配置键（与硬件/路径相关的 rootDir、executablePath、confPath 不在其中）</summary>
        private static readonly Dictionary<string, Dictionary<string, ConfigKeySpec>> PluginKeys =
            new(StringComparer.OrdinalIgnoreCase)
        {
            ["nginx"] = new(StringComparer.Ordinal)
            {
                ["enabled"] = new(ConfigValueType.Bool),
                ["port"] = new(ConfigValueType.Int, 1, 65535),
                ["idleMinutes"] = new(ConfigValueType.Int, 1, 1440),
                ["checkIntervalSec"] = new(ConfigValueType.Int, 5, 3600),
                ["autoReloadPage"] = new(ConfigValueType.Bool)
            },
            ["system"] = new(StringComparer.Ordinal)
            {
                ["enabled"] = new(ConfigValueType.Bool),
                ["idleMinutes"] = new(ConfigValueType.Int, 1, 1440),
                ["checkIntervalSec"] = new(ConfigValueType.Int, 5, 3600),
                ["allowShutdown"] = new(ConfigValueType.Bool),
                ["rebootDelaySec"] = new(ConfigValueType.Int, 0, 3600),
                ["shutdownDelaySec"] = new(ConfigValueType.Int, 0, 3600)
            }
        };

        private readonly Settings _settings;
        private readonly Logger _logger;
        private readonly ServerConfigService _serverConfigService;
        private readonly RemoteConfigStore _store;

        private CancellationTokenSource _cts;
        private Task _loop;
        private string _appliedVersion = "0";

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
        }

        /// <summary>当前程序版本（升级重启后即变更，作为「版本号变更后重新拉取」的判定依据）</summary>
        public static string AppVersion =>
            typeof(RemoteConfigService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        /// <summary>最近一次成功上报给控制中心的配置版本号</summary>
        public string AppliedVersion => _appliedVersion;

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
                try
                {
                    await FetchAndApplyAsync(token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 拉取失败保留既有覆盖，不使用本地兜底清空，避免网络抖动导致配置反复跳变
                    _logger.Warning($"[RemoteConfig] 拉取异常（保留既有配置）：{ex.Message}");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(IntervalMinutes), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task FetchAndApplyAsync(CancellationToken token)
        {
            var baseUrl = _serverConfigService.ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                _logger.Debug("[RemoteConfig] 未配置服务器地址，跳过本次拉取");
                return;
            }

            var url = $"{baseUrl}{ConfigPath}"
                      + $"?deviceId={Uri.EscapeDataString(MachineId.Get())}"
                      + $"&currentVersion={Uri.EscapeDataString(AppVersion)}"
                      + $"&configVersion={Uri.EscapeDataString(_appliedVersion)}";

            var timeoutMs = Math.Max(_settings.Reporting?.TimeoutMs ?? 5000, 5000);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);

            using var response = await HttpClient.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.Warning($"[RemoteConfig] 控制中心返回 HTTP {(int)response.StatusCode}，保留既有配置");
                return;
            }

            var body = await response.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                _logger.Debug("[RemoteConfig] 响应缺少 data 节点，保留既有配置");
                return;
            }

            var version = data.TryGetProperty("configVersion", out var versionEl) ? Scalar(versionEl) : "0";
            var items = ConvertMainItems(data.TryGetProperty("items", out var itemsEl) ? itemsEl : default);
            var pluginItems = ConvertPluginItems(data.TryGetProperty("pluginItems", out var pluginEl) ? pluginEl : default);

            var applied = _settings.ApplyRemoteBatch(items);
            _store.Apply(pluginItems, version);
            _appliedVersion = version;

            var detail = items.Count > 0 ? $"，生效项={string.Join(",", items.Keys)}" : "";
            _logger.Info($"[RemoteConfig] 拉取完成（configVersion={version}，主程序项={applied}，插件覆盖={pluginItems.Count} 个{detail}）");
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
