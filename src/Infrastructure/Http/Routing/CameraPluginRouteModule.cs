using System.Net;
using ThisDLL.Core.Models;
using ThisDLL.Core.Services;
using ThisDLL.Infrastructure.Camera.Plugin;
using ThisDLL.Infrastructure.Plugin;

namespace ThisDLL.Infrastructure.Http.Routing
{
    /// <summary>
    /// 插件管理路由：摄像头插件（列表/详情/重载/打开目录/菜单/私有配置）
    /// 与通用应用插件的私有配置、以及插件静态页（<c>GET /plugins/{id}/{file}</c>）。
    ///
    /// 自 HttpServer 抽出。静态页不校验 Api-Key（与本机 localhost 场景一致），
    /// 其余接口均需 Api-Key —— 与原实现逐接口保持一致。
    /// </summary>
    internal sealed class CameraPluginRouteModule : HttpRouteModule
    {
        private readonly CameraPluginHost _pluginHost;
        private readonly AppPluginHost _appPluginHost;

        public CameraPluginRouteModule(Settings settings, Logger logger,
            CameraPluginHost pluginHost, AppPluginHost appPluginHost)
            : base(settings, logger)
        {
            _pluginHost = pluginHost;
            _appPluginHost = appPluginHost;
        }

        public override void Register(IDictionary<string, HttpRouteHandler> routes)
        {
            routes["GET:/camera/plugins"] = HandleCameraPluginsAsync;
            routes["GET:/camera/plugin-menu"] = HandleCameraPluginMenuAsync;
            routes["POST:/camera/plugins/reload"] = HandleCameraPluginsReloadAsync;
            routes["POST:/camera/plugins/open-folder"] = HandleCameraPluginsOpenFolderAsync;
        }

        public override async Task<bool> TryHandleDynamic(HttpListenerContext context, string path, string pathLower)
        {
            var method = context.Request.HttpMethod;

            if (method == "GET" && pathLower.StartsWith("camera/plugins/"))
            {
                var sub = path.Substring("camera/plugins/".Length);
                if (sub.EndsWith("/config", StringComparison.OrdinalIgnoreCase))
                {
                    await HandlePluginConfigGetAsync(context,
                        Uri.UnescapeDataString(sub.Substring(0, sub.Length - "/config".Length)));
                }
                else
                {
                    await HandleCameraPluginDetailAsync(context, Uri.UnescapeDataString(sub));
                }
                return true;
            }

            if (method == "POST" && pathLower.StartsWith("camera/plugins/") &&
                pathLower.EndsWith("/config"))
            {
                var providerId = path.Substring("camera/plugins/".Length,
                    path.Length - "camera/plugins/".Length - "/config".Length);
                await HandlePluginConfigPostAsync(context, Uri.UnescapeDataString(providerId));
                return true;
            }

            // 应用插件私有配置：GET|POST plugins/{pluginId}/config（需 Api-Key）
            if (pathLower.StartsWith("plugins/") && pathLower.EndsWith("/config") &&
                (method == "GET" || method == "POST"))
            {
                var pluginId = path.Substring("plugins/".Length,
                    path.Length - "plugins/".Length - "/config".Length);
                pluginId = Uri.UnescapeDataString(pluginId);
                if (method == "GET")
                {
                    await HandleAppPluginConfigGetAsync(context, pluginId);
                }
                else
                {
                    await HandleAppPluginConfigPostAsync(context, pluginId);
                }
                return true;
            }

            // 插件静态文件（设置页等）：GET plugins/{providerId}/{file}
            if (method == "GET" && pathLower.StartsWith("plugins/"))
            {
                await HandlePluginFileAsync(context, path.Substring("plugins/".Length));
                return true;
            }

            return false;
        }

        private async Task HandleCameraPluginsAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var engine = string.Equals(Settings.CameraEngine, "Plugin", StringComparison.OrdinalIgnoreCase)
                ? "Plugin" : "Legacy";
            await SendJsonResponseAsync(context, HttpStatusCode.OK, new
            {
                status = "success",
                data = new
                {
                    engine,
                    pluginsRoot = _pluginHost?.PluginsRoot,
                    plugins = _pluginHost?.GetPluginInfos() ?? Array.Empty<CameraPluginInfo>()
                }
            });
        }

        private async Task HandleCameraPluginsReloadAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            _pluginHost.Reload();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = new { engine = "Plugin", loaded = _pluginHost.LoadedCount } });
        }

        private async Task HandleCameraPluginMenuAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            var items = _pluginHost?.GetMenuItems() ?? Array.Empty<object>();
            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = items });
        }

        private async Task HandleCameraPluginsOpenFolderAsync(HttpListenerContext context, string path)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            try
            {
                // Legacy 模式下同样可用（便于先部署插件再切换引擎）
                var dir = _pluginHost?.PluginsRoot
                          ?? Path.Combine(AppContext.BaseDirectory, "plugins", "cameras");
                Directory.CreateDirectory(dir);

                System.Diagnostics.Process.Start("explorer.exe", dir);
                Logger.Info($"[Camera] Opened plugin folder in Explorer: {dir}");

                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { path = dir } });
            }
            catch (Exception ex)
            {
                Logger.Error("[Camera] Open plugin folder failed", ex);
                await SendJsonResponseAsync(context, HttpStatusCode.InternalServerError,
                    new { status = "error", message = ex.Message });
            }
        }

        private async Task HandleCameraPluginDetailAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            if (string.IsNullOrWhiteSpace(providerId))
            {
                await SendBadRequestAsync(context, "providerId is required");
                return;
            }

            var detail = _pluginHost.GetPluginDetail(providerId);
            if (detail == null)
            {
                await SendJsonResponseAsync(context, HttpStatusCode.NotFound,
                    new { status = "error", message = $"Plugin not found: {providerId}" });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = detail });
        }

        private async Task HandlePluginFileAsync(HttpListenerContext context, string path)
        {
            var slash = path.IndexOf('/');
            if (slash <= 0 || slash >= path.Length - 1)
            {
                await SendNotFoundAsync(context, "Plugin file not found");
                return;
            }

            var providerId = Uri.UnescapeDataString(path.Substring(0, slash));
            var fileName = Uri.UnescapeDataString(path.Substring(slash + 1));

            // 静态资源与 /stream/ 同级公开（本机 localhost 场景），不要求 Api-Key
            // 先试摄像头插件目录，未命中再试通用应用插件目录（应用插件不影响摄像头分支）
            string filePath = null;
            var resolved = false;
            if (_pluginHost != null && _pluginHost.TryGetPluginFile(providerId, fileName, out filePath))
            {
                resolved = true;
            }
            else if (_appPluginHost != null && _appPluginHost.TryGetPluginFile(providerId, fileName, out filePath))
            {
                resolved = true;
            }

            if (!resolved)
            {
                await SendNotFoundAsync(context, $"Plugin file not found: {providerId}/{fileName}");
                return;
            }

            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                var contentType = ext switch
                {
                    ".html" or ".htm" => "text/html; charset=utf-8",
                    ".js" => "application/javascript; charset=utf-8",
                    ".json" => "application/json; charset=utf-8",
                    ".css" => "text/css; charset=utf-8",
                    ".svg" => "image/svg+xml",
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    _ => "application/octet-stream"
                };

                var buffer = await File.ReadAllBytesAsync(filePath);
                context.Response.ContentType = contentType;
                context.Response.ContentLength64 = buffer.Length;
                // 设置页等 HTML 不允许缓存：插件升级后必须立即看到新页面
                if (ext == ".html" || ext == ".htm")
                {
                    context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                }
                await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            catch (Exception ex)
            {
                Logger.Error($"[PluginFile] 读取插件文件失败：{providerId}/{fileName}", ex);
            }
            finally
            {
                SafeCloseResponse(context);
            }
        }

        private async Task HandlePluginConfigGetAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            var json = _pluginHost.GetPluginConfigJson(providerId);
            if (json == null)
            {
                // 未创建过私有配置：返回空对象，由插件设置页提供默认值
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = System.Text.Json.JsonDocument.Parse(json).RootElement.Clone() });
        }

        private async Task HandlePluginConfigPostAsync(HttpListenerContext context, string providerId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_pluginHost == null)
            {
                await SendBadRequestAsync(context, "Plugin engine disabled (CameraEngine != Plugin)");
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = System.Text.Json.JsonDocument.Parse(body); // 校验 JSON 合法性
                var pretty = System.Text.Json.JsonSerializer.Serialize(
                    doc.RootElement.Clone(),
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                _pluginHost.SavePluginConfigJson(providerId, pretty);
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", message = "配置已保存，下一帧生效" });
            }
            catch (System.Text.Json.JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (InvalidOperationException ex)
            {
                await SendNotFoundAsync(context, ex.Message);
            }
            catch (Exception ex)
            {
                Logger.Error($"[PluginConfig] 保存失败：{providerId}", ex);
                await SendInternalErrorAsync(context);
            }
        }

        private async Task HandleAppPluginConfigGetAsync(HttpListenerContext context, string pluginId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_appPluginHost == null)
            {
                await SendBadRequestAsync(context, "App plugin host disabled");
                return;
            }

            var json = _appPluginHost.GetPluginConfigJson(pluginId);
            if (json == null)
            {
                // 未创建过私有配置：返回空对象，由插件设置页提供默认值
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", data = new { } });
                return;
            }

            await SendJsonResponseAsync(context, HttpStatusCode.OK,
                new { status = "success", data = System.Text.Json.JsonDocument.Parse(json).RootElement.Clone() });
        }

        private async Task HandleAppPluginConfigPostAsync(HttpListenerContext context, string pluginId)
        {
            if (!ValidateApiKey(context.Request))
            {
                await SendJsonResponseAsync(context, HttpStatusCode.Unauthorized,
                    new { status = "error", message = "Invalid API Key" });
                return;
            }

            if (_appPluginHost == null)
            {
                await SendBadRequestAsync(context, "App plugin host disabled");
                return;
            }

            try
            {
                var body = await ReadRequestBodyAsync(context);
                using var doc = System.Text.Json.JsonDocument.Parse(body); // 校验 JSON 合法性
                var pretty = System.Text.Json.JsonSerializer.Serialize(
                    doc.RootElement.Clone(),
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

                _appPluginHost.SavePluginConfigJson(pluginId, pretty);
                await SendJsonResponseAsync(context, HttpStatusCode.OK,
                    new { status = "success", message = "配置已保存，稍后自动生效" });
            }
            catch (System.Text.Json.JsonException)
            {
                await SendBadRequestAsync(context, "Invalid JSON format");
            }
            catch (InvalidOperationException ex)
            {
                await SendNotFoundAsync(context, ex.Message);
            }
            catch (Exception ex)
            {
                Logger.Error($"[AppPluginConfig] 保存失败：{pluginId}", ex);
                await SendInternalErrorAsync(context);
            }
        }
    }
}
