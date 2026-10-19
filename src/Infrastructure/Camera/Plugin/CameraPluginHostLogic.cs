using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ThisDLL.Infrastructure.Camera.Plugin
{
    /// <summary>
    /// 摄像头插件宿主中的**纯逻辑**：PnP 实例名归一化、设备 Id 直连解析、硬件 Id 通配匹配、分辨率解析。
    ///
    /// 为什么单独拆出来：这些规则决定「一台物理摄像头归哪个插件、会不会被去重误并」，
    /// 出错时的表现极其隐蔽——IR 摄像头被归到 RGB 插件、同一台设备出现两条记录、
    /// 设置页分辨率列表错位……而它们原先埋在 599 行的宿主里，只能靠起界面点。
    /// 抽成纯函数后可以用单测锁住，尤其是 **dshow 与 winrt 两种写法必须归一化成同一个键** 这条。
    ///
    /// 约束：不得依赖插件实例、文件系统或 Logger（回调传入），否则又会退回"测不了"。
    /// </summary>
    public static class CameraPluginHostLogic
    {
        private static readonly ConcurrentDictionary<string, Regex> PatternCache = new();

        /// <summary>
        /// 将各后端给出的设备硬件 ID 归一化为可比较的 PnP 实例键。
        /// **实测的真实写法**（本机 Integrated IR Camera）：
        ///   winrt : \\?\USB#VID_30C9&PID_00EC&MI_02#6&3a5c8ec3&1&0002#{24e552d7-…}\GLOBAL
        ///   dshow : \\?\usb#vid_30c9&pid_00ec&mi_00#6&3a5c8ec3&1&0000#{65e8773d-…}\global
        ///   WMI   : USB\VID_30C9&PID_00EC&MI_02\6&3a5c8ec3&1&0002
        /// 注意 `&MI_xx` 与 VID/PID **同段**（不是 `#MI_xx#`），归一化后三者必须相等，否则跨插件去重永远不生效。
        /// 无法识别的返回空串（交由调用方原样保留）。
        /// </summary>
        public static string NormalizePnpInstance(string raw)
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

        /// <summary>解析直连格式 "providerId::physicalId"（大小写不敏感）；不匹配返回 false</summary>
        public static bool TryMatchDirectId(string deviceId, string providerId, out string physicalId)
        {
            physicalId = null;
            if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(providerId)) return false;

            var prefix = providerId + "::";
            if (!deviceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

            physicalId = deviceId.Substring(prefix.Length);
            return true;
        }

        /// <summary>
        /// 按插件清单里的通配规则（只支持 * 通配，其余字符按字面）匹配设备 Id。
        /// 无效正则被吞掉并通过 onInvalidPattern 上报，不让一条坏配置打断整个枚举。
        /// </summary>
        public static bool MatchesAnyHardwareId(IEnumerable<string> patterns, string deviceId, Action<string> onInvalidPattern = null)
        {
            if (patterns == null || string.IsNullOrEmpty(deviceId)) return false;

            foreach (var pattern in patterns)
            {
                if (string.IsNullOrEmpty(pattern)) continue;
                try
                {
                    var regex = PatternCache.GetOrAdd(pattern, p =>
                        new Regex("^" + Regex.Escape(p).Replace(@"\*", ".*") + "$",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

                    if (regex.IsMatch(deviceId)) return true;
                }
                catch (ArgumentException ex)
                {
                    // 回调由调用方提供（宿主用 logger.Warning），但它自己抛错也不能中断匹配——
                    // 用 Debug 留痕而不是空 catch：静默吞异常是无人值守终端的头号隐蔽故障源。
                    try { onInvalidPattern?.Invoke($"{pattern}：{ex.Message}"); }
                    catch (Exception cbEx) { System.Diagnostics.Debug.WriteLine($"[CameraPluginHostLogic] 无效规则回调抛错：{cbEx.Message}"); }
                }
            }
            return false;
        }

        /// <summary>解析 "1920x1080" 形式的分辨率（**仅小写 x**）；非法返回 (0,0)。用于分辨率排序。</summary>
        public static (int Width, int Height) ParseResolution(string resolution)
        {
            if (string.IsNullOrEmpty(resolution)) return (0, 0);

            var parts = resolution.Split('x');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var w) &&
                int.TryParse(parts[1], out var h))
            {
                return (w, h);
            }
            return (0, 0);
        }
    }
}
