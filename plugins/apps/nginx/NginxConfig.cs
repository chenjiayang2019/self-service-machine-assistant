using System.Text.Json;

namespace ThisDLL.Plugin.Nginx
{
    /// <summary>
    /// nginx 运行插件私有配置（存放于插件目录 config.json，由 settings.html 或后台管理修改）。
    /// 采用就地更新（ApplyJson）以便运行时热生效：配置对象被 Manager/TaskService 共享引用。
    /// </summary>
    public sealed class NginxConfig
    {
        /// <summary>是否启用 nginx 运行插件</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// nginx 监听端口（自助机前端由 nginx 在此端口托管）。
        /// 默认 8083：主程序占用 HttpPort 与 WebSocket(HttpPort+1)。HttpPort 默认 8080（占 8080/8081）、
        /// 本机实测配成 8081（占 8081/8082），8083 对这两种情况都能避开，故比原 8082 更安全。
        /// </summary>
        public int Port { get; set; } = 8083;

        /// <summary>web 内容根目录（相对主程序目录为 wwwroot，也可填绝对路径）</summary>
        public string RootDir { get; set; } = "wwwroot";

        /// <summary>nginx 可执行文件绝对路径；留空时优先主程序目录 nginx\nginx.exe，否则取 PATH</summary>
        public string ExecutablePath { get; set; } = "";

        /// <summary>nginx.conf 绝对路径；留空时使用运行时自动生成的配置（nginx-runtime\conf\nginx.conf）</summary>
        public string ConfPath { get; set; } = "";

        /// <summary>闲时阈值（分钟）：超过该时长无用户操作即视为「无人使用」，可执行更新</summary>
        public int IdleMinutes { get; set; } = 5;

        /// <summary>更新完成后是否自动通知全屏页面刷新（reload）</summary>
        public bool AutoReloadPage { get; set; } = true;

        /// <summary>任务检测周期（秒）</summary>
        public int CheckIntervalSec { get; set; } = 30;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>用 JSON 文本就地更新本实例；解析失败或为空时保留原值（热生效，不换引用）</summary>
        public void ApplyJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                var loaded = JsonSerializer.Deserialize<NginxConfig>(json, JsonOptions);
                if (loaded == null) return;

                Enabled = loaded.Enabled;
                Port = loaded.Port > 0 ? loaded.Port : Port;
                RootDir = string.IsNullOrWhiteSpace(loaded.RootDir) ? RootDir : loaded.RootDir;
                ExecutablePath = loaded.ExecutablePath ?? "";
                ConfPath = loaded.ConfPath ?? "";
                IdleMinutes = loaded.IdleMinutes > 0 ? loaded.IdleMinutes : IdleMinutes;
                AutoReloadPage = loaded.AutoReloadPage;
                CheckIntervalSec = loaded.CheckIntervalSec > 0 ? loaded.CheckIntervalSec : CheckIntervalSec;
            }
            catch
            {
                // 配置非法时保持现状，由调用方记录日志
            }
        }
    }
}
