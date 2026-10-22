namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// 倒计时确认窗的尺寸计算（**纯逻辑**，可单测）。
    ///
    /// 缩放依据（v2，推翻 v1 的「工作区/1920」方案）：
    /// **跟随 Windows 显示缩放**（DeviceDpi / 96）。
    ///
    /// 为什么改：探针实测发现现场机器是 2880×1800 @ **175% 缩放**（DeviceDpi=168）。
    /// Windows 的缩放百分比本来就是根据屏幕 PPI 调好的——跟着它走，弹窗的**物理尺寸**（厘米）
    /// 在任何机器上都和 Windows 自家对话框一致。
    /// 之前用「工作区宽 / 1920」会得出 1.5，比 Windows 标准的 1.75 小 14%，
    /// 用户看到的就是「比系统其他窗口小一圈」。
    ///
    /// 与 v1 的另一个差异：v1 假设 SystemAware 下 WorkingArea 是逻辑像素（1920×1200），
    /// 实测是**物理像素**（2880×1800）——SystemAware 应用看到的就是物理坐标，
    /// 之前的推演建立在错误前提上。
    ///
    /// 如果现场某台机器 Windows 缩放没设对（比如 2880 屏设成 100%），
    /// 所有程序都会小——那是系统设置问题，用 SSM_COUNTDOWN_SCALE 强制覆盖即可。
    /// </summary>
    public static class CountdownLayout
    {
        /// <summary>基准 DPI：96 = 100% 缩放</summary>
        public const float BaseDpi = 96F;

        /// <summary>缩放下限：100%（DPI 最低就是 96，不再往下缩）</summary>
        public const double MinScale = 1.0;

        /// <summary>缩放上限：250%（覆盖目前 Windows 支持的最大缩放档）</summary>
        public const double MaxScale = 2.5;

        /// <summary>
        /// 缩放比 = DeviceDpi / 96，夹在 1.0~2.5。
        /// </summary>
        /// <param name="deviceDpi">当前屏幕的实际 DPI（168 = 175% 缩放）</param>
        /// <param name="forcedScale">调试用：SSM_COUNTDOWN_SCALE 显式指定，非正则忽略</param>
        public static float ResolveScale(float deviceDpi, double? forcedScale = null)
        {
            if (forcedScale.HasValue && forcedScale.Value > 0)
            {
                return (float)Clamp(forcedScale.Value);
            }

            if (deviceDpi <= 0) return 1f;
            return (float)Clamp(deviceDpi / BaseDpi);
        }

        /// <summary>
        /// 窗口宽度：内容放得下就用内容宽；放不下则夹到最小宽；超过屏宽上限则封顶
        /// （封顶之后文字才会走 AutoEllipsis，属于极端文案的降级路径）。
        /// </summary>
        public static int ResolveWindowWidth(int contentWidth, int minWidth, int maxWidth)
        {
            if (maxWidth < minWidth) maxWidth = minWidth;
            return Math.Max(minWidth, Math.Min(contentWidth, maxWidth));
        }

        private static double Clamp(double value)
            => Math.Max(MinScale, Math.Min(MaxScale, value));
    }
}
