using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using ThisDLL.Camera.Abstractions;
using ThisDLL.Core.Services;

namespace ThisDLL.Infrastructure.Camera.Plugin
{
    /// <summary>插件菜单项声明（插件可向控制台左侧菜单注册任意多个页面）</summary>
    public sealed class CameraPluginMenuItemDecl
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Page { get; set; }
        public int Order { get; set; } = 100;
    }

    /// <summary>插件清单（plugins/cameras/{id}/manifest.json）</summary>
    public sealed class CameraPluginManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ContractVersion { get; set; }
        public string Assembly { get; set; }
        public string Type { get; set; }
        public string[] MatchHardwareIds { get; set; } = Array.Empty<string>();
        public int Priority { get; set; } = 100;
        public bool Enabled { get; set; } = true;

        /// <summary>插件自带设置页（相对插件目录的文件名，如 settings.html；声明后系统设置页按插件嵌套）</summary>
        public string SettingsPage { get; set; }

        /// <summary>插件注册的菜单项（控制台左侧菜单，右侧展示对应页面）</summary>
        public List<CameraPluginMenuItemDecl> Menu { get; set; } = new List<CameraPluginMenuItemDecl>();
    }

    /// <summary>
    /// 插件加载上下文：独立 ALC（可卸载）。契约程序集与 OpenCvSharp 委托给默认上下文解析，
    /// 保证跨上下文类型一致；插件私有依赖在其自身目录内解析。
    /// </summary>
    internal sealed class CameraPluginLoadContext : AssemblyLoadContext
    {
        private static readonly HashSet<string> SharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "thisdll.camera.abstractions",
            "opencvsharp",
            // WinRT 投影与运行时（uvc.winrt 插件依赖）：必须委托给默认上下文解析。
            // 若被载入插件自身的可卸载 ALC，WinRT.Runtime 会重复注册 ComWrappers/类型投影，
            // 造成进程级冲突（且与主程序持有的实例类型不一致）。这两个程序集始终随主程序输出。
            "winrt.runtime",
            "microsoft.windows.sdk.net"
        };

        private readonly string _pluginDir;

        public CameraPluginLoadContext(string name, string pluginDir) : base(name, isCollectible: true)
        {
            _pluginDir = pluginDir;
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            var simple = assemblyName.Name ?? "";
            foreach (var shared in SharedAssemblies)
            {
                if (simple.Equals(shared, StringComparison.OrdinalIgnoreCase) ||
                    simple.StartsWith(shared + ".", StringComparison.OrdinalIgnoreCase))
                {
                    return null; // 回退默认上下文
                }
            }

            var candidate = Path.Combine(_pluginDir, simple + ".dll");
            if (File.Exists(candidate))
            {
                return LoadFromAssemblyPath(candidate);
            }
            return null;
        }
    }

    /// <summary>
    /// 插件加载器：解析 manifest → 契约版本校验 → ALC 隔离加载 → 契约实现校验。
    /// 任何一步失败仅记日志并跳过该插件（失败隔离），不影响其它插件与主程序。
    /// </summary>
    internal static class CameraPluginLoader
    {
        internal sealed class LoadResult
        {
            public CameraPluginManifest Manifest { get; init; }
            public CameraPluginLoadContext Context { get; init; }
            public Type ProviderType { get; init; }
        }

        private static readonly JsonSerializerOptions ManifestJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static bool TryLoad(string pluginDir, Logger logger, out LoadResult result)
        {
            result = null;
            try
            {
                var manifestPath = Path.Combine(pluginDir, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    logger.Debug($"[PluginLoader] 跳过 {pluginDir}（无 manifest.json）");
                    return false;
                }

                var manifest = JsonSerializer.Deserialize<CameraPluginManifest>(
                    File.ReadAllText(manifestPath), ManifestJsonOptions);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id) ||
                    string.IsNullOrWhiteSpace(manifest.Assembly) || string.IsNullOrWhiteSpace(manifest.Type))
                {
                    logger.Warning($"[PluginLoader] 插件清单无效，跳过：{pluginDir}");
                    return false;
                }

                if (!manifest.Enabled)
                {
                    logger.Info($"[PluginLoader] 插件已禁用，跳过：{manifest.Id}");
                    return false;
                }

                if (!Version.TryParse(manifest.ContractVersion, out var contractVersion) ||
                    !CameraContract.IsCompatible(contractVersion))
                {
                    logger.Warning($"[PluginLoader] 插件 {manifest.Id} 契约版本 {manifest.ContractVersion} 与主机不兼容" +
                                   $"（主机支持 {CameraContract.SupportedMajor}.{CameraContract.SupportedMinor}.x），跳过");
                    return false;
                }

                var assemblyPath = Path.Combine(pluginDir, manifest.Assembly);
                if (!File.Exists(assemblyPath))
                {
                    // 兼容厂商部署布局：在插件目录内递归查找清单指定的程序集
                    var found = Directory.GetFiles(pluginDir, manifest.Assembly, SearchOption.AllDirectories)
                        .FirstOrDefault();
                    if (found == null)
                    {
                        logger.Warning($"[PluginLoader] 插件 {manifest.Id} 程序集不存在：{assemblyPath}，跳过");
                        return false;
                    }
                    assemblyPath = found;
                }

                var context = new CameraPluginLoadContext("camera-" + manifest.Id, pluginDir);
                try
                {
                    var assembly = context.LoadFromAssemblyPath(assemblyPath);
                    var providerType = assembly.GetType(manifest.Type);
                    if (providerType == null || !typeof(ICameraProvider).IsAssignableFrom(providerType))
                    {
                        logger.Warning($"[PluginLoader] 插件 {manifest.Id} 类型 {manifest.Type} 未实现 ICameraProvider，跳过");
                        context.Unload();
                        return false;
                    }

                    result = new LoadResult { Manifest = manifest, Context = context, ProviderType = providerType };
                    return true;
                }
                catch
                {
                    TryUnload(context);
                    throw;
                }
            }
            catch (Exception ex)
            {
                logger.Error($"[PluginLoader] 加载插件失败（已隔离）：{pluginDir}", ex);
                return false;
            }
        }

        public static void TryUnload(AssemblyLoadContext context)
        {
            try { context?.Unload(); } catch { }
        }
    }
}