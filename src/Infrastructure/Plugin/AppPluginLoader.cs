using System.Reflection;
using System.Runtime.Loader;
using ThisDLL.Core.Services;
using ThisDLL.Plugin.Abstractions;

namespace ThisDLL.Infrastructure.Plugin
{
    /// <summary>
    /// 插件加载上下文：独立 ALC（可卸载）。契约程序集委托给默认上下文解析，
    /// 保证跨上下文类型一致；插件私有依赖在其自身目录内解析。
    /// </summary>
    internal sealed class AppPluginLoadContext : AssemblyLoadContext
    {
        private static readonly HashSet<string> SharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "thisdll.plugin.abstractions"
        };

        private readonly string _pluginDir;

        public AppPluginLoadContext(string name, string pluginDir) : base(name, isCollectible: true)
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
    /// 通用插件加载器：解析 manifest → 契约版本校验 → ALC 隔离加载 → 契约实现校验。
    /// 任何一步失败仅记日志并跳过该插件（失败隔离），不影响其它插件与主程序。
    /// </summary>
    internal static class AppPluginLoader
    {
        internal sealed class LoadResult
        {
            public AppPluginManifest Manifest { get; init; }
            public AppPluginLoadContext Context { get; init; }
            public Type PluginType { get; init; }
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
                    logger.Debug($"[AppPluginLoader] 跳过 {pluginDir}（无 manifest.json）");
                    return false;
                }

                var manifest = JsonSerializer.Deserialize<AppPluginManifest>(
                    File.ReadAllText(manifestPath), ManifestJsonOptions);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id) ||
                    string.IsNullOrWhiteSpace(manifest.Assembly) || string.IsNullOrWhiteSpace(manifest.Type))
                {
                    logger.Warning($"[AppPluginLoader] 插件清单无效，跳过：{pluginDir}");
                    return false;
                }

                if (!manifest.Enabled)
                {
                    logger.Info($"[AppPluginLoader] 插件已禁用，跳过：{manifest.Id}");
                    return false;
                }

                if (!Version.TryParse(manifest.ContractVersion, out var contractVersion) ||
                    !PluginContract.IsCompatible(contractVersion))
                {
                    logger.Warning($"[AppPluginLoader] 插件 {manifest.Id} 契约版本 {manifest.ContractVersion} 与主机不兼容" +
                                   $"（主机支持 {PluginContract.SupportedMajor}.{PluginContract.SupportedMinor}.x），跳过");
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
                        logger.Warning($"[AppPluginLoader] 插件 {manifest.Id} 程序集不存在：{assemblyPath}，跳过");
                        return false;
                    }
                    assemblyPath = found;
                }

                var context = new AppPluginLoadContext("app-" + manifest.Id, pluginDir);
                try
                {
                    var assembly = context.LoadFromAssemblyPath(assemblyPath);
                    var pluginType = assembly.GetType(manifest.Type);
                    if (pluginType == null || !typeof(IPlugin).IsAssignableFrom(pluginType))
                    {
                        logger.Warning($"[AppPluginLoader] 插件 {manifest.Id} 类型 {manifest.Type} 未实现 IPlugin，跳过");
                        context.Unload();
                        return false;
                    }

                    result = new LoadResult { Manifest = manifest, Context = context, PluginType = pluginType };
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
                logger.Error($"[AppPluginLoader] 加载插件失败（已隔离）：{pluginDir}", ex);
                return false;
            }
        }

        public static void TryUnload(AssemblyLoadContext context)
        {
            try { context?.Unload(); } catch { }
        }
    }
}
