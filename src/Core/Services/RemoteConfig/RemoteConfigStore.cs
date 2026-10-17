using System.Text.Json.Nodes;

namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 远程配置覆盖存储（进程内共享，先于插件宿主构造）：
    /// 保存控制中心下发的插件配置覆盖项，供 AppPluginHost 叠加在插件私有配置的读取结果上。
    /// 仅内存生效，插件目录的 config.json 磁盘文件不会被写入远端值。
    /// </summary>
    public sealed class RemoteConfigStore
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, Dictionary<string, object>> _pluginOverrides =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>最近一次成功拉取到的控制中心配置版本号（"0" 表示尚未拉到任何配置）</summary>
        public string ConfigVersion { get; private set; } = "0";

        /// <summary>是否存在插件覆盖项</summary>
        public bool HasAny
        {
            get { lock (_lock) return _pluginOverrides.Count > 0; }
        }

        /// <summary>整批替换插件覆盖项（pluginId → 键 → 值）；传空等同于清空（回落本地配置）</summary>
        public void Apply(IDictionary<string, Dictionary<string, object>> pluginItems, string version)
        {
            lock (_lock)
            {
                _pluginOverrides.Clear();
                if (pluginItems != null)
                {
                    foreach (var kv in pluginItems)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null || kv.Value.Count == 0) continue;
                        _pluginOverrides[kv.Key] = new Dictionary<string, object>(kv.Value, StringComparer.Ordinal);
                    }
                }
                ConfigVersion = string.IsNullOrWhiteSpace(version) ? "0" : version;
            }
        }

        /// <summary>清除全部插件覆盖项（回落本地 config.json）</summary>
        public void Clear()
        {
            Apply(null, "0");
        }

        /// <summary>
        /// 当前生效的插件覆盖项快照（pluginId → 键 → 值，深拷贝），
        /// 供本机管理页「连接配置 → 终端配置」展示。
        /// </summary>
        public Dictionary<string, Dictionary<string, object>> GetOverridesSnapshot()
        {
            lock (_lock)
            {
                return _pluginOverrides.ToDictionary(
                    kv => kv.Key,
                    kv => new Dictionary<string, object>(kv.Value, StringComparer.Ordinal),
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>把控制中心的覆盖项叠加到插件本地配置 JSON 上；无覆盖时原样返回 localJson</summary>
        public string MergePluginConfigJson(string pluginId, string localJson)
        {
            Dictionary<string, object> overlay;
            lock (_lock)
            {
                if (string.IsNullOrWhiteSpace(pluginId) ||
                    !_pluginOverrides.TryGetValue(pluginId, out overlay) ||
                    overlay.Count == 0)
                {
                    return localJson;
                }
                overlay = new Dictionary<string, object>(overlay, StringComparer.Ordinal);
            }

            JsonObject root;
            try
            {
                root = string.IsNullOrWhiteSpace(localJson)
                    ? new JsonObject()
                    : JsonNode.Parse(localJson) as JsonObject ?? new JsonObject();
            }
            catch
            {
                // 本地配置非法时仅以远端项成文（插件侧 ApplyJson 对非法 JSON 会按现状保留）
                root = new JsonObject();
            }

            foreach (var kv in overlay)
            {
                root[kv.Key] = ToJsonNode(kv.Value);
            }

            return root.ToJsonString();
        }

        private static JsonNode ToJsonNode(object value)
        {
            return value switch
            {
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create(i),
                _ => JsonValue.Create(value?.ToString() ?? "")
            };
        }
    }
}
