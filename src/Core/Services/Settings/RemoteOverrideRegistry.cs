namespace ThisDLL.Core.Services
{
    /// <summary>
    /// 远端下发的内存覆盖层：记录「控制中心下发的值」与「本地基线值」，
    /// 只改内存、不写盘，删除后回落本地值。
    ///
    /// 自 Settings 拆出：原先它和 POCO 字段、XML 读写混在同一个 400 行类里，
    /// 三种职责（数据结构 / 持久化 / 覆盖策略）互相牵制。拆开后：
    /// - Settings 只留数据（可被 XmlSerializer 直接序列化）；
    /// - SettingsStore 只管读写盘与自启注册表；
    /// - 本类只负责「远端值覆盖与回落」这一条策略，可独立验证。
    ///
    /// 受管键白名单就是下面 TryReadField/TryWriteField 的两张 switch：
    /// 白名单之外（如 httpPort）**不允许**远程修改 —— 改端口会直接把服务端踢下线。
    /// </summary>
    internal sealed class RemoteOverrideRegistry
    {
        private sealed class OverrideEntry
        {
            /// <summary>控制中心下发的值（运行期以此为准）</summary>
            public object Remote;
            /// <summary>本地基线值（首次接管时记录，用于回落与「没有的走本地」）</summary>
            public object LocalBaseline;
        }

        private readonly Settings _settings;
        private readonly Dictionary<string, OverrideEntry> _overrides = new();
        private readonly object _lock = new();

        public RemoteOverrideRegistry(Settings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>当前被控制中心接管的配置键（供状态展示/排查）</summary>
        public IReadOnlyList<string> ManagedKeys
        {
            get { lock (_lock) return _overrides.Keys.ToList(); }
        }

        /// <summary>
        /// 应用一批远程配置（仅内存生效）。未出现在本次 items 中的受管键按本地基线回落，
        /// 从而满足「控制中心没有的走本地」。返回实际生效的键数。
        /// </summary>
        public int ApplyBatch(IDictionary<string, object> items)
        {
            var applied = 0;
            lock (_lock)
            {
                if (items != null)
                {
                    foreach (var kv in items)
                    {
                        if (!TryReadField(kv.Key, out var current)) continue; // 不支持远程管理的键
                        if (!_overrides.TryGetValue(kv.Key, out var entry))
                        {
                            entry = new OverrideEntry { LocalBaseline = current };
                            _overrides[kv.Key] = entry;
                        }
                        entry.Remote = kv.Value;
                        TryWriteField(kv.Key, kv.Value);
                        applied++;
                    }
                }

                // 本轮未下发的受管键 → 回退本地基线
                var stale = _overrides.Keys
                    .Where(k => items == null || !items.ContainsKey(k))
                    .ToList();
                foreach (var key in stale)
                {
                    TryWriteField(key, _overrides[key].LocalBaseline);
                    _overrides.Remove(key);
                }
            }
            return applied;
        }

        /// <summary>清除全部远程覆盖并按本地基线还原</summary>
        public void RevertAll()
        {
            lock (_lock)
            {
                foreach (var kv in _overrides)
                {
                    TryWriteField(kv.Key, kv.Value.LocalBaseline);
                }
                _overrides.Clear();
            }
        }

        /// <summary>
        /// 当前被控制中心接管的主程序配置项快照（键 → 生效的远端值），
        /// 供本机管理页「连接配置 → 终端配置」展示；未被接管的键不会出现。
        /// </summary>
        public Dictionary<string, object> GetSnapshot()
        {
            lock (_lock)
            {
                return _overrides.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Remote,
                    StringComparer.Ordinal);
            }
        }

        /// <summary>读取受管键的**当前生效值**（远程优先）；不支持远程管理的键返回 false</summary>
        public bool TryGetEffective(string key, out object value) => TryReadField(key, out value);

        /// <summary>该键的**本地基线**（未被控制中心接管时为 null），供本机管理页对照展示</summary>
        public object GetLocalBaseline(string key)
        {
            lock (_lock)
            {
                return _overrides.TryGetValue(key, out var entry) ? entry.LocalBaseline : null;
            }
        }

        /// <summary>
        /// 写盘时执行：把受管键临时回落成本地基线 → 执行 write → 恢复远端值。
        /// 目的是避免把控制中心下发的值写进本地 settings.xml（否则断网后终端会「记住」远端值）。
        /// 若本机改过受管键，顺手把改动记为新的本地基线。
        /// </summary>
        public void RunWithLocalBaseline(Action write)
        {
            var hasRemote = false;
            lock (_lock)
            {
                if (_overrides.Count > 0)
                {
                    hasRemote = true;
                    foreach (var kv in _overrides)
                    {
                        if (TryReadField(kv.Key, out var current) && !Equals(current, kv.Value.Remote))
                        {
                            kv.Value.LocalBaseline = current;
                            Console.WriteLine($"[RemoteConfig] 本机修改了受管键 {kv.Key}（运行期仍以控制中心为准，本地基线已更新）");
                        }
                        TryWriteField(kv.Key, kv.Value.LocalBaseline);
                    }
                }
            }

            try
            {
                write();
            }
            finally
            {
                if (hasRemote)
                {
                    lock (_lock)
                    {
                        foreach (var kv in _overrides)
                        {
                            TryWriteField(kv.Key, kv.Value.Remote);
                        }
                    }
                }
            }
        }

        /// <summary>读取受管键对应的本地字段当前值；key 不支持远程管理时返回 false</summary>
        private bool TryReadField(string key, out object value)
        {
            switch (key)
            {
                case "reporting.enabled": value = _settings.Reporting?.Enabled ?? false; return true;
                case "reporting.intervalSec": value = _settings.Reporting?.IntervalSec ?? 60; return true;
                case "reporting.deviceName": value = _settings.Reporting?.DeviceName ?? ""; return true;
                case "upgrade.enabled": value = _settings.Upgrade?.Enabled ?? false; return true;
                case "upgrade.checkIntervalMin": value = _settings.Upgrade?.CheckIntervalMin ?? 30; return true;
                case "notification.showConnectionToast": value = _settings.Notification?.ShowConnectionToast ?? true; return true;
                case "security.maxPasswordAttempts": value = _settings.Security?.MaxPasswordAttempts ?? 5; return true;
                case "security.lockoutMinutes": value = _settings.Security?.LockoutMinutes ?? 10; return true;
                default: value = null; return false;
            }
        }

        /// <summary>写入受管键对应的本地字段；值类型不匹配或 key 不支持时返回 false（保持原值）</summary>
        private bool TryWriteField(string key, object value)
        {
            switch (key)
            {
                case "reporting.enabled":
                    if (value is not bool re) return false;
                    _settings.Reporting ??= new ReportingSettings();
                    _settings.Reporting.Enabled = re;
                    return true;
                case "reporting.intervalSec":
                    if (value is not int ri) return false;
                    _settings.Reporting ??= new ReportingSettings();
                    _settings.Reporting.IntervalSec = ri;
                    return true;
                case "reporting.deviceName":
                    if (value is not string rd) return false;
                    _settings.Reporting ??= new ReportingSettings();
                    _settings.Reporting.DeviceName = rd;
                    return true;
                case "upgrade.enabled":
                    if (value is not bool ue) return false;
                    _settings.Upgrade ??= new UpgradeSettings();
                    _settings.Upgrade.Enabled = ue;
                    return true;
                case "upgrade.checkIntervalMin":
                    if (value is not int uc) return false;
                    _settings.Upgrade ??= new UpgradeSettings();
                    _settings.Upgrade.CheckIntervalMin = uc;
                    return true;
                case "notification.showConnectionToast":
                    if (value is not bool nt) return false;
                    _settings.Notification ??= new NotificationSettings();
                    _settings.Notification.ShowConnectionToast = nt;
                    return true;
                case "security.maxPasswordAttempts":
                    if (value is not int sp) return false;
                    _settings.Security ??= new SecuritySettings();
                    _settings.Security.MaxPasswordAttempts = sp;
                    return true;
                case "security.lockoutMinutes":
                    if (value is not int sl) return false;
                    _settings.Security ??= new SecuritySettings();
                    _settings.Security.LockoutMinutes = sl;
                    return true;
                default:
                    return false;
            }
        }
    }
}
