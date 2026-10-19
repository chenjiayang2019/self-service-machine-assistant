using System.Text;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// 前端服务门面（对外公开面保持不变，内部由进程内 HttpFrontendServer 承担）：
    /// 生成/校验/热加载 nginx 风格配置，托管 WebContentDeployer 部署的静态目录，并按配置转发接口。
    /// 不再依赖任何外部二进制进程，配置校验由内置解析器取代 nginx -t。
    /// </summary>
    public sealed class NginxManager
    {
        private readonly NginxConfig _config;
        private readonly IPluginLogger _logger;
        private readonly string _baseDir;
        private readonly HttpFrontendServer _server;
        private readonly object _sync = new();

        public NginxManager(NginxConfig config, IPluginLogger logger, string appBaseDirectory, Action onUserActivity = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _baseDir = string.IsNullOrWhiteSpace(appBaseDirectory) ? AppContext.BaseDirectory : appBaseDirectory;
            _server = new HttpFrontendServer(_logger, onUserActivity);
        }

        public string RuntimeDir => Path.Combine(_baseDir, "nginx-runtime");
        public string ConfDir => Path.Combine(RuntimeDir, "conf");
        public string ConfPath => string.IsNullOrWhiteSpace(_config.ConfPath)
            ? Path.Combine(ConfDir, "nginx.conf")
            : _config.ConfPath;
        public string RootDir => Path.IsPathRooted(_config.RootDir)
            ? _config.RootDir
            : Path.Combine(_baseDir, _config.RootDir);
        public string LogsDir => Path.Combine(RuntimeDir, "logs");

        /// <summary>实际监听的端口（以配置文件 listen 为准；未运行时回落插件配置的 port）</summary>
        public int BoundPort
        {
            get
            {
                var bound = _server.BoundPort;
                return bound > 0 ? bound : _config.Port;
            }
        }

        /// <summary>
        /// 兼容位：内置服务无需外部二进制，恒为 true（供 NginxTaskService 的失败文案统一取值）。
        /// </summary>
        public bool HasBinary => true;

        /// <summary>兼容位：内置服务不可用时的兜底文案（正常不会出现）</summary>
        public string MissingBinaryHint => "内置前端服务不可用（详见日志）";

        /// <summary>生成默认配置：托管 RootDir、监听 Port，含 SPA 兜底、静态缓存与转发示例</summary>
        public string GenerateDefaultConfig()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 由内置前端服务托管（无需 nginx 二进制，语法与 nginx 保持兼容）");
            sb.AppendLine("worker_processes  1;");
            sb.AppendLine();
            sb.AppendLine("events {");
            sb.AppendLine("    worker_connections  1024;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("http {");
            sb.AppendLine("    default_type  application/octet-stream;");
            sb.AppendLine("    keepalive_timeout  65;");
            sb.AppendLine("    client_max_body_size 200m;");
            sb.AppendLine();
            sb.AppendLine("    server {");
            sb.AppendLine($"        listen       {_config.Port};");
            sb.AppendLine("        server_name  localhost;");
            sb.AppendLine("        root        " + RootDir.Replace('\\', '/') + ";");
            sb.AppendLine("        index       index.html index.htm;");
            sb.AppendLine();
            sb.AppendLine("        # SPA 兜底：未命中文件时回退 index.html（前端路由用）");
            sb.AppendLine("        location / {");
            sb.AppendLine("            try_files $uri $uri/ /index.html;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        # 静态资源缓存（按需调整扩展名与过期时间）");
            sb.AppendLine("        location ~* \\.(js|css|png|jpg|jpeg|gif|ico|svg|woff2?|ttf|eot|map)$ {");
            sb.AppendLine("            expires 7d;");
            sb.AppendLine("            add_header Cache-Control \"public, immutable\";");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        # ⚠️ 代理转发：下面的上游是【占位地址】，下发前改成你的后端 IP:端口；不改的话 /api/ /v1/ /gw/ 会返回 502");
            sb.AppendLine("        # 语义：proxy_pass 结尾带 / ⇒ 替换匹配到的前缀（/api/user → http://host/user）");
            sb.AppendLine("        #       proxy_pass 结尾不带 / ⇒ 原样转发（/v1/user → http://host/v1/user）");
            sb.AppendLine("        location /api/ {");
            sb.AppendLine("            proxy_pass http://10.0.0.8:8080/;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        location /v1/ {");
            sb.AppendLine("            proxy_pass http://10.0.0.8:8080;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        # proxy_set_header 的值按【字面量】处理（不支持 $变量）；Host 会自动改写为上游地址");
            sb.AppendLine("        location /gw/ {");
            sb.AppendLine("            proxy_pass http://10.0.0.8:8080/;");
            sb.AppendLine("            proxy_set_header X-Gateway kiosk-frontend;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        # 已知限制：不支持 WebSocket 升级（Upgrade 头会被剥离）——实时通道请让前端直连上游");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>确保运行时目录与配置文件就绪（未指定外部 conf 时写入默认配置）</summary>
        public void EnsureRuntime()
        {
            Directory.CreateDirectory(RootDir);
            Directory.CreateDirectory(ConfDir);
            Directory.CreateDirectory(LogsDir);

            if (string.IsNullOrWhiteSpace(_config.ConfPath) && !File.Exists(ConfPath))
            {
                File.WriteAllText(ConfPath, GenerateDefaultConfig(), new UTF8Encoding(false));
                _logger.Info($"[WebServer] 已生成默认配置：{ConfPath}");
            }
        }

        /// <summary>启动内置服务（已在运行则跳过）。返回是否成功。</summary>
        public bool Start()
        {
            lock (_sync)
            {
                try
                {
                    EnsureRuntime();

                    if (_server.IsRunning)
                    {
                        _logger.Info("[WebServer] 已在运行，跳过启动");
                        return true;
                    }

                    if (!TryLoadModel(out var model, out var error))
                    {
                        _logger.Error($"[WebServer] 启动失败：{error}");
                        return false;
                    }

                    if (!_server.Start(model.PrimaryServer.Listen, model, out var startError))
                    {
                        _logger.Error($"[WebServer] 启动失败：{startError}");
                        return false;
                    }

                    LogWarnings(model, "启动");
                    _logger.Info($"[WebServer] 已启动，监听 {model.PrimaryServer.Listen}，静态根目录 {PrimaryRoot(model)}");
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error("[WebServer] 启动异常", ex);
                    return false;
                }
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                try
                {
                    if (!_server.IsRunning)
                    {
                        _logger.Info("[WebServer] 未在运行，无需停止");
                        return;
                    }

                    _server.Stop(TimeSpan.FromSeconds(3));
                }
                catch (Exception ex)
                {
                    _logger.Error("[WebServer] 停止异常", ex);
                }
            }
        }

        /// <summary>重启：停止后重新绑定监听（用于端口/地址变更等无法热切换的场景）。</summary>
        public bool Restart()
        {
            _logger.Info("[WebServer] 重启中");
            Stop();
            Thread.Sleep(300);
            return Start();
        }

        /// <summary>热加载配置：解析失败时完全不触碰运行中的服务；监听地址未变时热替换路由表（不断连接）。</summary>
        public (bool Success, string Error) Reload()
        {
            lock (_sync)
            {
                try
                {
                    if (!TryLoadModel(out var model, out var error))
                    {
                        return (false, error);
                    }

                    if (!_server.IsRunning)
                    {
                        return _server.Start(model.PrimaryServer.Listen, model, out var startError)
                            ? (true, "")
                            : (false, startError);
                    }

                    var current = _server.CurrentBinding;
                    var desired = model.PrimaryServer.Listen;

                    if (current == null || !current.SameAs(desired))
                    {
                        // 先绑定新监听、成功后才切换；绑定失败则保留旧配置继续服务（对齐 nginx 的校验失败不下线）
                        _logger.Info($"[WebServer] 监听地址变更（{current} → {desired}），尝试切换监听");
                        if (!_server.TryRebind(desired, model, out var rebindError))
                        {
                            _logger.Error($"[WebServer] 监听切换失败，保留原配置继续服务：{rebindError}");
                            return (false, rebindError);
                        }

                        LogWarnings(model, "切换");
                        _logger.Info($"[WebServer] 已切换监听至 {desired}");
                        return (true, "");
                    }

                    _server.SwapConfig(model);
                    LogWarnings(model, "热加载");
                    _logger.Info("[WebServer] 配置已热加载（连接未中断）");
                    return (true, "");
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            }
        }

        /// <summary>
        /// 写入并应用新配置：先校验后落盘，校验失败时磁盘仍是上一份可用配置（避免非法内容污染后台回显）。
        /// </summary>
        public (bool Success, string Error) ApplyConfig(string configText)
        {
            lock (_sync)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(configText))
                    {
                        return (false, "配置内容为空");
                    }

                    if (!NginxConfParser.Validate(configText, out _, out var error))
                    {
                        _logger.Error($"[WebServer] 配置校验失败：{error}");
                        return (false, error);
                    }

                    Directory.CreateDirectory(ConfDir);
                    File.WriteAllText(ConfPath, configText, new UTF8Encoding(false));
                    _logger.Info("[WebServer] 配置校验通过并已写入");

                    if (_server.IsRunning)
                    {
                        return Reload();
                    }

                    return (true, "");
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            }
        }

        /// <summary>是否正在提供服务（语义：监听器已绑定）</summary>
        public bool IsRunning()
        {
            lock (_sync) return _server.IsRunning;
        }

        /// <summary>引擎版本（取代原 nginx -v 输出，保证状态上报的 version 字段非空）</summary>
        public string GetVersion() => _server.EngineVersion;

        // ---------- 内部辅助 ----------

        private bool TryLoadModel(out NginxConfModel model, out string error)
        {
            model = null;
            error = "";

            if (!File.Exists(ConfPath))
            {
                error = $"未找到配置文件：{ConfPath}";
                return false;
            }

            string text;
            try
            {
                text = File.ReadAllText(ConfPath);
            }
            catch (Exception ex)
            {
                error = $"读取配置文件失败：{ex.Message}";
                return false;
            }

            if (!NginxConfParser.Validate(text, out model, out var parseError))
            {
                error = parseError;
                return false;
            }

            if (model.PrimaryServer?.Listen == null)
            {
                error = "配置缺少可用的 listen 指令";
                return false;
            }

            return true;
        }

        private void LogWarnings(NginxConfModel model, string phase)
        {
            if (model?.Warnings == null || model.Warnings.Count == 0) return;

            const int maxItems = 5;
            var items = model.Warnings.Take(maxItems).Select(w => w.Message);
            var suffix = model.Warnings.Count > maxItems ? $"，另有 {model.Warnings.Count - maxItems} 条" : "";
            _logger.Warning($"[WebServer] 配置{phase}提示（已忽略项）：{string.Join("；", items)}{suffix}");
        }

        private static string PrimaryRoot(NginxConfModel model)
        {
            var server = model?.PrimaryServer;
            if (server == null) return "(未配置)";

            foreach (var location in server.Locations)
            {
                if (!string.IsNullOrWhiteSpace(location.Root)) return location.Root;
            }

            return string.IsNullOrWhiteSpace(server.Root) ? "(未配置)" : server.Root;
        }
    }
}
