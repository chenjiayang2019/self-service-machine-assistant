using System.Text.Json;

namespace ThisDLL.Plugin.SysMgr
{
    /// <summary>
    /// 系统管理插件私有配置（存放于插件目录 config.json，由 settings.html 或后台管理修改）。
    /// 采用就地更新（ApplyJson）以便运行时热生效：配置对象被 TaskService 共享引用。
    /// </summary>
    public sealed class SystemConfig
    {
        /// <summary>是否启用系统管理插件（关闭后不拉取任务、不执行任何系统命令）</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>闲时阈值（分钟）：超过该时长无用户操作即视为「无人使用」，才执行系统命令</summary>
        public int IdleMinutes { get; set; } = 5;

        /// <summary>任务检测周期（秒）</summary>
        public int CheckIntervalSec { get; set; } = 30;

        /// <summary>系统重启命令延时（秒）：留给终端上报「已触发」的时间</summary>
        public int RebootDelaySec { get; set; } = 15;

        /// <summary>关机命令延时（秒）</summary>
        public int ShutdownDelaySec { get; set; } = 15;

        /// <summary>
        /// 关机/系统重启的**现场确认倒计时**（秒）：右下角弹窗可取消的时间窗，默认 30。
        ///
        /// 为什么独立于 RebootDelaySec/ShutdownDelaySec：那两个字段原本是 `shutdown /t N` 的延时，
        /// 语义是「留给终端上报 pending 的时间」；而确认窗要的是「留给人反应的窗口」，
        /// 两者目的不同、合理取值也不同。复用会导致「配了 15 秒就只给现场 15 秒反应」。
        /// ≤0 表示回退到 RebootDelaySec/ShutdownDelaySec（兼容没有该字段的旧配置）。
        /// </summary>
        public int ConfirmCountdownSec { get; set; } = 30;

        /// <summary>是否允许执行关机命令（默认允许；关闭后关机任务直接上报失败）</summary>
        public bool AllowShutdown { get; set; } = true;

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
                var loaded = JsonSerializer.Deserialize<SystemConfig>(json, JsonOptions);
                if (loaded == null) return;

                Enabled = loaded.Enabled;
                IdleMinutes = loaded.IdleMinutes > 0 ? loaded.IdleMinutes : IdleMinutes;
                CheckIntervalSec = loaded.CheckIntervalSec > 0 ? loaded.CheckIntervalSec : CheckIntervalSec;
                RebootDelaySec = loaded.RebootDelaySec > 0 ? loaded.RebootDelaySec : RebootDelaySec;
                ShutdownDelaySec = loaded.ShutdownDelaySec > 0 ? loaded.ShutdownDelaySec : ShutdownDelaySec;
                // 0/缺失 ⇒ 保留默认 30；显式配负数才回退（下游再回退到 DelaySec）
                if (loaded.ConfirmCountdownSec != 0) ConfirmCountdownSec = loaded.ConfirmCountdownSec;
                AllowShutdown = loaded.AllowShutdown;
            }
            catch
            {
                // 配置非法时保持现状，由调用方记录日志
            }
        }
    }
}
