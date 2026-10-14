namespace ThisDLL.Infrastructure.Plugin
{
    /// <summary>插件菜单项声明（插件可向控制台左侧菜单注册任意多个页面）</summary>
    public sealed class AppPluginMenuItemDecl
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Page { get; set; }
        public int Order { get; set; } = 100;
    }

    /// <summary>通用应用插件清单（plugins/apps/{id}/manifest.json）</summary>
    public sealed class AppPluginManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ContractVersion { get; set; }
        public string Assembly { get; set; }
        public string Type { get; set; }
        public int Priority { get; set; } = 100;
        public bool Enabled { get; set; } = true;

        /// <summary>插件自带设置页（相对插件目录的文件名，如 settings.html）</summary>
        public string SettingsPage { get; set; }

        /// <summary>插件注册的菜单项（控制台左侧菜单）</summary>
        public List<AppPluginMenuItemDecl> Menu { get; set; } = new List<AppPluginMenuItemDecl>();
    }
}
