using System.Drawing;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// MainForm 中**可单测的纯逻辑**：窗口尺寸上限解析、日志级别分类与配色、日志列表比较。
    ///
    /// 为什么单独拆出来：这些规则以前埋在 645 行的 WinForms 窗体里，只能靠"起界面肉眼点"验证。
    /// 其中窗口上限是真实踩过坑的地方（2.8K 屏 + 高 DPI 下按物理像素取工作区，别按 1080p 猜），
    /// 现在把环境依赖（屏幕工作区 / 最小尺寸）作为参数传入，行为就能用单元测试锁住。
    /// 约束：本类**不得**依赖控件、窗体或 Screen，否则又会退回"测不了"。
    /// </summary>
    public static class MainFormLogic
    {
        /// <summary>
        /// 解析窗口最大尺寸上限：配置值任一 ≤0 表示不限制（返回 null）；
        /// 否则取「配置上限」与「屏幕工作区」的较小者，且不小于窗口最小尺寸
        /// （WinForms 要求 MaximumSize 必须 ≥ MinimumSize，否则抛异常）。
        /// </summary>
        public static System.Drawing.Size? ResolveWindowMaxSize(int configuredWidth, int configuredHeight, System.Drawing.Size workingArea, System.Drawing.Size minimumSize)
        {
            if (configuredWidth <= 0 || configuredHeight <= 0) return null;

            var w = Math.Min(configuredWidth, workingArea.Width);
            var h = Math.Min(configuredHeight, workingArea.Height);

            w = Math.Max(w, minimumSize.Width);
            h = Math.Max(h, minimumSize.Height);
            return new System.Drawing.Size(w, h);
        }

        /// <summary>逐项比较两份日志列表（用于判断是否需要重绘，避免每 2s 无谓刷新）</summary>
        public static bool LogsEqual(IReadOnlyList<string> logs1, IReadOnlyList<string> logs2)
        {
            if (logs1 == null || logs2 == null) return ReferenceEquals(logs1, logs2);
            if (logs1.Count != logs2.Count) return false;
            for (int i = 0; i < logs1.Count; i++)
            {
                if (logs1[i] != logs2[i]) return false;
            }
            return true;
        }

        /// <summary>从日志行中提取级别（[Error]/[Warning]/[Info]/[Debug]），无标记按 Info 处理</summary>
        public static string ExtractLogLevel(string log)
        {
            if (string.IsNullOrEmpty(log)) return "Info";

            var levels = new[] { "[Error]", "[Warning]", "[Info]", "[Debug]" };
            foreach (var level in levels)
            {
                if (log.Contains(level))
                {
                    return level.Trim('[', ']');
                }
            }
            return "Info";
        }

        /// <summary>级别 → 日志面板文字颜色（深色面板上的可读配色）</summary>
        public static System.Drawing.Color GetLogColor(string level)
        {
            return level switch
            {
                "Error" => System.Drawing.Color.FromArgb(255, 100, 100),
                "Warning" => System.Drawing.Color.FromArgb(255, 200, 100),
                "Debug" => System.Drawing.Color.FromArgb(150, 150, 150),
                _ => System.Drawing.Color.FromArgb(200, 200, 200)
            };
        }
    }
}
