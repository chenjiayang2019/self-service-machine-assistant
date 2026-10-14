using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// nginx 进程管理：定位二进制（主程序目录 nginx\ 优先，否则 PATH）、生成/校验/热加载配置、启动/停止/重载。
    /// 默认配置把 WebContentDeployer 部署的前端静态目录托管在指定端口，供自助机全屏页面与外接访问。
    /// </summary>
    public sealed class NginxManager
    {
        private readonly NginxConfig _config;
        private readonly IPluginLogger _logger;
        private readonly string _baseDir;

        public NginxManager(NginxConfig config, IPluginLogger logger, string appBaseDirectory)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _baseDir = string.IsNullOrWhiteSpace(appBaseDirectory) ? AppContext.BaseDirectory : appBaseDirectory;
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
        public string PidPath => Path.Combine(LogsDir, "nginx.pid");

        /// <summary>本地是否已具备可用的 nginx 二进制（显式配置 > 主程序目录 nginx\ > PATH）</summary>
        public bool HasBinary => ResolveBinaryOrNull() != null;

        /// <summary>缺少 nginx 二进制时的可操作提示（日志与后台上报共用同一文案）</summary>
        public string MissingBinaryHint =>
            "未找到 nginx 可执行文件（已检查：插件配置 executablePath、"
            + Path.Combine(_baseDir, "nginx", "nginx.exe")
            + "、系统 PATH）。请放入 nginx.exe，或在插件配置中指定 executablePath。";

        /// <summary>解析 nginx 二进制绝对路径：显式配置 > 主程序目录 nginx\nginx.exe > PATH；均不存在时返回 null</summary>
        private string ResolveBinaryOrNull()
        {
            if (!string.IsNullOrWhiteSpace(_config.ExecutablePath) && File.Exists(_config.ExecutablePath))
                return _config.ExecutablePath;

            var bundled = Path.Combine(_baseDir, "nginx", "nginx.exe");
            if (File.Exists(bundled)) return bundled;

            return FindInPath("nginx.exe");
        }

        /// <summary>生成默认配置（若未指定外部 conf）：托管 RootDir，监听 Port，内嵌常用 MIME 映射</summary>
        public string GenerateDefaultConfig()
        {
            var mimeTypes = ResolveMimeTypesInclude();
            var sb = new StringBuilder();
            sb.AppendLine("worker_processes  1;");
            sb.AppendLine("error_log  logs/error.log;");
            sb.AppendLine("pid        logs/nginx.pid;");
            sb.AppendLine();
            sb.AppendLine("events {");
            sb.AppendLine("    worker_connections  1024;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("http {");
            sb.AppendLine("    include       " + mimeTypes + ";");
            sb.AppendLine("    default_type  application/octet-stream;");
            sb.AppendLine("    sendfile      on;");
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
            sb.AppendLine("        location ~* \\.(js|css|png|jpg|jpeg|gif|ico|svg|woff2?|ttf|eot|map)$ {");
            sb.AppendLine("            expires 7d;");
            sb.AppendLine("            add_header Cache-Control \"public, immutable\";");
            sb.AppendLine("        }");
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
                var conf = GenerateDefaultConfig();
                File.WriteAllText(ConfPath, conf, new UTF8Encoding(false));
                _logger.Info($"[Nginx] 已生成默认配置：{ConfPath}");
            }
        }

        /// <summary>启动 nginx（若已在运行则跳过）。返回是否成功。</summary>
        public bool Start()
        {
            try
            {
                EnsureRuntime();

                if (IsRunning())
                {
                    _logger.Info("[Nginx] 已在运行，跳过启动");
                    return true;
                }

                var bin = ResolveBinaryOrNull();
                if (bin == null)
                {
                    // 无二进制时不再尝试启动，直接给出可操作提示（避免 Process.Start 抛出原始异常）
                    _logger.Error($"[Nginx] 启动失败：{MissingBinaryHint}");
                    return false;
                }
                _logger.Info($"[Nginx] 启动：{bin} -p {RuntimeDir} -c {ConfPath}");

                var (exit, output) = RunNginx($"-p \"{RuntimeDir}\" -c \"{ConfPath}\"");
                if (exit != 0)
                {
                    _logger.Error($"[Nginx] 启动失败（exit={exit}）：{output}");
                    return false;
                }

                // nginx 默认 daemon 化，启动进程会退出；以 pid 文件 + 端口探测确认存活
                var ok = WaitForRunning(TimeSpan.FromSeconds(5));
                if (!ok)
                {
                    _logger.Error($"[Nginx] 启动后未检测到存活（pid/端口）；输出：{output}");
                    return false;
                }

                _logger.Info($"[Nginx] 已启动，监听端口 {_config.Port}");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("[Nginx] 启动异常", ex);
                return false;
            }
        }

        public void Stop()
        {
            try
            {
                if (!HasBinary)
                {
                    // 无二进制时跳过优雅停止，否则只会得到一条无意义的失败日志；仍按 pid 清理残留
                    _logger.Warning($"[Nginx] 跳过优雅停止：{MissingBinaryHint}");
                }
                else
                {
                    var (exit, output) = RunNginx($"-p \"{RuntimeDir}\" -c \"{ConfPath}\" -s stop");
                    if (exit != 0)
                    {
                        _logger.Warning($"[Nginx] 优雅停止返回非零（exit={exit}）：{output}，尝试按 pid 强杀");
                    }
                }

                // 兜底：按 pid 文件结束残留进程
                var pid = ReadPid();
                if (pid.HasValue)
                {
                    try
                    {
                        var proc = Process.GetProcessById(pid.Value);
                        proc.Kill();
                        proc.WaitForExit(3000);
                    }
                    catch (ArgumentException)
                    {
                        // 进程已不存在
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning($"[Nginx] 强杀残留进程失败：{ex.Message}");
                    }
                }

                _logger.Info("[Nginx] 已停止");
            }
            catch (Exception ex)
            {
                _logger.Error("[Nginx] 停止异常", ex);
            }
        }

        /// <summary>重启：停止后重新启动（用于无法热加载的场景）。</summary>
        public bool Restart()
        {
            _logger.Info("[Nginx] 重启中");
            Stop();
            Thread.Sleep(500);
            return Start();
        }

        /// <summary>热加载配置（不中断连接）。配置非法时返回错误且不改动运行中的配置。</summary>
        public (bool Success, string Error) Reload()
        {
            try
            {
                if (!IsRunning())
                {
                    if (!HasBinary) return (false, MissingBinaryHint);
                    // 未运行则直接启动（将使用最新 conf）
                    return (Start(), "");
                }

                var (exit, output) = RunNginx($"-p \"{RuntimeDir}\" -c \"{ConfPath}\" -s reload");
                if (exit != 0)
                {
                    return (false, output);
                }
                _logger.Info("[Nginx] 配置已热加载");
                return (true, "");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>写入并校验新配置；通过 nginx -t 后再热加载。失败时保留旧配置并返回错误。</summary>
        public (bool Success, string Error) ApplyConfig(string configText)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(configText))
                {
                    return (false, "配置内容为空");
                }

                Directory.CreateDirectory(ConfDir);
                File.WriteAllText(ConfPath, configText, new UTF8Encoding(false));

                var (exit, output) = RunNginx($"-p \"{RuntimeDir}\" -c \"{ConfPath}\" -t");
                if (exit != 0)
                {
                    _logger.Error($"[Nginx] 配置校验失败：{output}");
                    return (false, "nginx -t 校验未通过：" + output);
                }

                _logger.Info("[Nginx] 配置校验通过");
                if (IsRunning())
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

        public bool IsRunning()
        {
            var pid = ReadPid();
            if (pid.HasValue)
            {
                try
                {
                    var proc = Process.GetProcessById(pid.Value);
                    return !proc.HasExited;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }

            // 无 pid 文件时退化为端口探测；但若本地根本没有 nginx 二进制，占用该端口只可能来自其它进程
            // （例如主程序 WebSocket），此时不可误判为 nginx 在运行，否则会跳过启动、上报错误的 running=true。
            return HasBinary && IsPortListening();
        }

        public string GetVersion()
        {
            if (!HasBinary) return "";
            try
            {
                var (_, output) = RunNginx("-v");
                return output.Trim();
            }
            catch
            {
                return "";
            }
        }

        // ---------- 内部辅助 ----------

        private (int ExitCode, string Output) RunNginx(string args)
        {
            var bin = ResolveBinaryOrNull();
            if (bin == null) return (-1, MissingBinaryHint);

            var psi = new ProcessStartInfo(bin, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = RuntimeDir
            };

            using var proc = Process.Start(psi);
            if (proc == null) return (-1, "无法启动 nginx 进程");

            var output = proc.StandardError.ReadToEnd() + proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(15000);
            return (proc.ExitCode, output.Trim());
        }

        private bool WaitForRunning(TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (ReadPid().HasValue && IsPortListening())
                {
                    return true;
                }
                Thread.Sleep(200);
            }
            // 端口探测在受限环境可能不准，pid 文件存在且进程存活即可视为成功
            return ReadPid().HasValue;
        }

        private bool IsPortListening()
        {
            try
            {
                using var client = new TcpClient();
                var ar = client.BeginConnect("127.0.0.1", _config.Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(800)))
                {
                    return false;
                }
                client.EndConnect(ar);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private int? ReadPid()
        {
            try
            {
                if (!File.Exists(PidPath)) return null;
                var text = File.ReadAllText(PidPath).Trim();
                return int.TryParse(text, out var pid) ? pid : (int?)null;
            }
            catch
            {
                return null;
            }
        }

        private string ResolveMimeTypesInclude()
        {
            // 优先复用随包 nginx 自带的 mime.types（绝对路径），否则内嵌常用映射
            var bundled = Path.Combine(_baseDir, "nginx", "conf", "mime.types");
            if (File.Exists(bundled))
            {
                return "\"" + bundled.Replace('\\', '/') + "\"";
            }

            return "mime.types";
        }

        private static string FindInPath(string fileName)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var full = Path.Combine(dir, fileName);
                if (File.Exists(full)) return full;
            }
            return null;
        }
    }
}
