namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 通用应用插件契约版本。主机与插件各自声明实现版本，
    /// 兼容规则：主版本必须一致，插件次版本不得高于主机（主机向后兼容旧插件）。
    /// </summary>
    public static class PluginContract
    {
        public const int SupportedMajor = 1;
        public const int SupportedMinor = 0;

        /// <summary>判断插件契约版本是否与主机兼容</summary>
        public static bool IsCompatible(Version pluginVersion)
        {
            return pluginVersion != null &&
                   pluginVersion.Major == SupportedMajor &&
                   pluginVersion.Minor <= SupportedMinor;
        }
    }
}
