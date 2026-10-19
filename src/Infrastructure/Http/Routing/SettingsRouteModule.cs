using System.Net;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.RemoteConfig;
using ThisDLL.Infrastructure.Reporting;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 设置类路由：服务器地址（内网/外网）、终端显示名、本机设置读写、下发配置快照与一键重置。
    ///
    /// 自 HttpServer 抽出。上报服务与远程配置服务都是构造后注入的（SetReportService /
    /// SetRemoteConfigService），故用取值委托而不是实例，避免模块持有过期引用。
    /// </summary>
    internal sealed class SettingsRouteModule : HttpRouteModule
    {
        private readonly ServerConfigService _serverConfigService;
        private readonly Func<StatusReportService> _reportService;
        private readonly Func<RemoteConfigService> _remoteConfigService;

        public SettingsRouteModule(Settings settings, Logger logger, ServerConfigService serverConfigService,
            Func<StatusReportService> reportService, Func<RemoteConfigService> remoteConfigService)
            : base(settings, logger)
        {
            _serverConfigService = serverConfigService;
            _reportService = reportService;
            _remoteConfigService = remoteConfigService;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/system/server-config"] = HandleServerConfigGetAsync;
            routes["POST:/system/server-config/verify"] = HandleServerConfigVerifyAsync;
            routes["POST:/system/server-config"] = HandleServerConfigSaveAsync;
            routes["POST:/system/report-name"] = HandleReportNameSaveAsync;
            routes["GET:/system/settings"] = HandleSystemSettingsGetAsync;
            routes["POST:/system/settings"] = HandleSystemSettingsSaveAsync;
            // 本机已生效的控制中心下发配置（管理页「连接配置 → 终端配置」）
            routes["GET:/system/remote-config"] = HandleRemoteConfigStatusAsync;
            // 一键重置：清除本机已生效的下发覆盖，回落本地配置
            routes["POST:/system/remote-config/reset"] = HandleRemoteConfigResetAsync;
            // 立即补拉：唤醒拉取循环（后台刚起来 / 网络刚恢复时不用等周期，也不用重启终端）
            routes["POST:/system/remote-config/refresh"] = HandleRemoteConfigRefreshAsync;
        }

        private async Task HandleServerConfigGetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = _serverConfigService.GetConfig() });
        }

        private async Task HandleServerConfigVerifyAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                string intranetUrl = null, extranetUrl = null;
                if (!string.IsNullOrWhiteSpace(body))
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        intranetUrl = doc.RootElement.TryGetProperty("intranetUrl", out var i) ? i.GetString() : null;
                        extranetUrl = doc.RootElement.TryGetProperty("extranetUrl", out var e) ? e.GetString() : null;
                    }
                }

                var outcome = await _serverConfigService.VerifyAsync(intranetUrl, extranetUrl);

                // 连通性刚验证通过 ⇒ 立即补拉一次远程配置。
                // 解决「终端先起、后台后起」时插件读不到 enabled=true、要空等一个完整周期的坑。
                if (outcome.Passed)
                {
                    try { _remoteConfigService()?.TriggerNow(); } catch { /* 触发失败不影响验证结果 */ }
                }

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = outcome.Passed ? "success" : "error",
                    message = outcome.Message,
                    data = new
                    {
                        passed = outcome.Passed,
                        intranet = outcome.Intranet,
                        extranet = outcome.Extranet,
                        verifyToken = outcome.VerifyToken
                    }
                });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("[ServerConfig] Verify error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleServerConfigSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                var intranetUrl = doc.RootElement.TryGetProperty("intranetUrl", out var i) ? i.GetString() : null;
                var extranetUrl = doc.RootElement.TryGetProperty("extranetUrl", out var e) ? e.GetString() : null;
                var verifyToken = doc.RootElement.TryGetProperty("verifyToken", out var t) ? t.GetString() : null;

                int? reportIntervalSec = null;
                if (doc.RootElement.TryGetProperty("reportIntervalSec", out var ri) && ri.ValueKind == JsonValueKind.Number)
                {
                    reportIntervalSec = ri.GetInt32();
                }

                var (success, message) = _serverConfigService.Save(intranetUrl, extranetUrl, reportIntervalSec, verifyToken);

                if (success)
                {
                    // 配置保存成功后立即触发一次上报（服务器地址/频率变更即时生效）
                    _reportService()?.TriggerNow();
                }

                await SendJsonResponseAsync(context, success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                    new { status = success ? "success" : "error", message });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("[ServerConfig] Save error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleReportNameSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);

                var deviceName = doc.RootElement.TryGetProperty("deviceName", out var n) ? n.GetString() : null;

                var (success, message) = _serverConfigService.SaveReportName(deviceName);

                if (success)
                {
                    // 名称变更后立即触发一次上报，管理端尽快看到新名称
                    _reportService()?.TriggerNow();
                }

                await SendJsonResponseAsync(context, success ? HttpStatusCode.OK : HttpStatusCode.BadRequest,
                    new { status = success ? "success" : "error", message });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("[ServerConfig] Save report name error", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleRemoteConfigStatusAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var remoteConfigService = _remoteConfigService();
                if (remoteConfigService == null)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                    {
                        status = "success",
                        data = new
                        {
                            enabled = false,
                            message = "远程配置服务未初始化",
                            mainItems = new Dictionary<string, object>(),
                            pluginItems = new Dictionary<string, object>()
                        }
                    });
                    return;
                }

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = remoteConfigService.GetAppliedSnapshot()
                });
            }
            catch (Exception ex)
            {
                Logger.Error("[RemoteConfig] 读取下发配置快照失败", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>一键重置：清除本机已生效的全部下发覆盖（回落本地配置）</summary>
        private async Task HandleRemoteConfigResetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var remoteConfigService = _remoteConfigService();
                if (remoteConfigService == null)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.OK,
                        new { status = "error", message = "远程配置服务未初始化" });
                    return;
                }

                remoteConfigService.ResetRemoteOverrides();
                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    message = "已清除本机下发覆盖，回落本地配置（若控制中心仍在下发，下个拉取周期会重新应用）",
                    data = remoteConfigService.GetAppliedSnapshot()
                });
            }
            catch (Exception ex)
            {
                Logger.Error("[RemoteConfig] 一键重置失败", ex);
                await SendInternalErrorAsync(context);
            }
        }

        /// <summary>立即补拉远程配置（唤醒拉取循环；后台刚起来/网络刚恢复时免等一个周期，也不用重启终端）</summary>
        private async Task HandleRemoteConfigRefreshAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var remoteConfigService = _remoteConfigService();
                if (remoteConfigService == null)
                {
                    await SendJsonResponseAsync(context, HttpStatusCode.OK,
                        new { status = "error", message = "远程配置服务未初始化" });
                    return;
                }

                remoteConfigService.TriggerNow();
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", message = "已触发立即补拉，结果见日志与配置快照" });
            }
            catch (Exception ex)
            {
                Logger.Error("[RemoteConfig] 立即补拉失败", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleSystemSettingsGetAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    httpPort = Settings.HttpPort,
                    apiKey = Settings.ApiKey,
                    enableCors = Settings.EnableCors,
                    autoStart = Settings.AutoStart,
                    autoOpenBrowser = Settings.AutoOpenBrowser,
                    isKioskMode = Settings.IsKioskMode,
                    kioskAddress = Settings.KioskAddress ?? "",
                    deviceTypes = Settings.DeviceTypes ?? new List<string>(),
                    upgrade = new
                    {
                        enabled = Settings.Upgrade?.Enabled ?? false,
                        checkIntervalMin = Settings.Upgrade?.CheckIntervalMin ?? 30,
                        downloadSpeedLimitKBps = Settings.Upgrade?.DownloadSpeedLimitKBps ?? 0
                    },
                    notification = new
                    {
                        showConnectionToast = Settings.Notification?.ShowConnectionToast ?? true
                    }
                }
            });
        }

        private async Task HandleSystemSettingsSaveAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (!root.TryGetProperty("httpPort", out var portEl) || !portEl.TryGetInt32(out var httpPort) ||
                    httpPort < 1 || httpPort > 65535)
                {
                    await SendBadRequestAsync(context, "httpPort 需为 1~65535 的整数");
                    return;
                }

                var apiKey = root.TryGetProperty("apiKey", out var keyEl) ? keyEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    await SendBadRequestAsync(context, "apiKey 不能为空");
                    return;
                }

                var isKioskMode = root.TryGetProperty("isKioskMode", out var kioskEl) && kioskEl.ValueKind == JsonValueKind.True;
                var kioskAddress = root.TryGetProperty("kioskAddress", out var addrEl) ? (addrEl.GetString() ?? "").Trim() : "";
                if (isKioskMode)
                {
                    if (string.IsNullOrEmpty(kioskAddress) ||
                        !Uri.TryCreate(kioskAddress.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? kioskAddress : "http://" + kioskAddress,
                            UriKind.Absolute, out var uri) ||
                        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    {
                        await SendBadRequestAsync(context, "启用全屏访问时，kioskAddress 需为有效的 http/https 地址");
                        return;
                    }
                }

                var deviceTypes = new List<string>();
                if (root.TryGetProperty("deviceTypes", out var typesEl) && typesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in typesEl.EnumerateArray())
                    {
                        var v = t.GetString();
                        if (!string.IsNullOrWhiteSpace(v)) deviceTypes.Add(v);
                    }
                }
                if (deviceTypes.Count == 0)
                {
                    await SendBadRequestAsync(context, "请至少选择一个设备类型");
                    return;
                }

                var portChanged = httpPort != Settings.HttpPort;
                var autoStart = root.TryGetProperty("autoStart", out var asEl) && asEl.ValueKind == JsonValueKind.True;

                Settings.HttpPort = httpPort;
                Settings.ApiKey = apiKey;
                if (root.TryGetProperty("enableCors", out var corsEl)) Settings.EnableCors = corsEl.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("autoOpenBrowser", out var aobEl)) Settings.AutoOpenBrowser = aobEl.ValueKind == JsonValueKind.True;
                Settings.IsKioskMode = isKioskMode;
                Settings.KioskAddress = kioskAddress;
                Settings.DeviceTypes = deviceTypes.Distinct().ToList();

                // 远程升级配置（选填段，缺省保持不变；升级服务下一检测周期读取新值）
                var upgradeChanged = false;
                if (root.TryGetProperty("upgrade", out var upgradeEl) && upgradeEl.ValueKind == JsonValueKind.Object)
                {
                    Settings.Upgrade ??= new UpgradeSettings();
                    if (upgradeEl.TryGetProperty("enabled", out var upEnabledEl))
                    {
                        Settings.Upgrade.Enabled = upEnabledEl.ValueKind == JsonValueKind.True;
                        upgradeChanged = true;
                    }
                    if (upgradeEl.TryGetProperty("checkIntervalMin", out var upIntervalEl) &&
                        upIntervalEl.TryGetInt32(out var upInterval) && upInterval >= 1 && upInterval <= 1440)
                    {
                        Settings.Upgrade.CheckIntervalMin = upInterval;
                        upgradeChanged = true;
                    }
                    if (upgradeEl.TryGetProperty("downloadSpeedLimitKBps", out var upSpeedEl) &&
                        upSpeedEl.TryGetInt32(out var upSpeed) && upSpeed >= 0 && upSpeed <= 102400)
                    {
                        Settings.Upgrade.DownloadSpeedLimitKBps = upSpeed;
                        upgradeChanged = true;
                    }
                }

                // 开机自启：写注册表并持久化
                Settings.SetAutoStart(autoStart);

                // 通知提示配置（选填段，缺省保持不变）
                if (root.TryGetProperty("notification", out var notificationEl) && notificationEl.ValueKind == JsonValueKind.Object)
                {
                    Settings.Notification ??= new NotificationSettings();
                    if (notificationEl.TryGetProperty("showConnectionToast", out var toastEl))
                    {
                        Settings.Notification.ShowConnectionToast = toastEl.ValueKind == JsonValueKind.True;
                    }
                }

                Settings.Save();

                Logger.Info($"[Settings] 已通过管理控制台更新设置（portChanged={portChanged}, autoStart={autoStart}, upgradeChanged={upgradeChanged}）");

                await SendJsonResponseAsync(context, HttpStatusCode.OK, new
                {
                    status = "success",
                    data = new
                    {
                        restartRequired = portChanged,
                        message = portChanged ? "已保存。HTTP 端口修改将在重启程序后生效。" : "已保存并生效。"
                    }
                });
            }
            catch (JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (Exception ex)
            {
                Logger.Error("[Settings] Save error", ex);
                await SendInternalErrorAsync(context);
            }
        }
    }
}
