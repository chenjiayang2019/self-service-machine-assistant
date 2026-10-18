using ThisDLL.Core.Services;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 远端下发覆盖的核心不变量：只覆盖内存、删除后回落本地基线。
    ///
    /// 为什么值得测：这条链路决定「控制中心改一个值，终端多久生效、删掉后会不会回到本地值」。
    /// 它出错时的表现很隐蔽 —— 要么改不动，要么删了不回落，界面上都看不出来。
    /// </summary>
    public class SettingsRemoteOverrideTests
    {
        [Fact]
        public void ApplyRemoteBatch_覆盖生效()
        {
            var settings = new Settings();

            var applied = settings.ApplyRemoteBatch(new Dictionary<string, object>
            {
                ["reporting.intervalSec"] = 120
            });

            Assert.Equal(1, applied);
            Assert.True(settings.TryGetEffective("reporting.intervalSec", out var effective));
            Assert.Equal(120, effective);
            Assert.Equal(120, settings.Reporting.IntervalSec);
        }

        [Fact]
        public void RevertRemoteAll_回落到本地基线()
        {
            var settings = new Settings();
            var baseline = settings.Reporting.IntervalSec;

            settings.ApplyRemoteBatch(new Dictionary<string, object> { ["reporting.intervalSec"] = 120 });
            settings.RevertRemoteAll();

            Assert.True(settings.TryGetEffective("reporting.intervalSec", out var effective));
            Assert.Equal(baseline, effective);
            Assert.Equal(baseline, settings.Reporting.IntervalSec);
        }

        /// <summary>
        /// 二次下发的「缺失键」要回落：管理端删掉某个键后，下一轮拉取里没有它，
        /// 终端必须回到本地值，而不是保留上一轮的远端值。
        /// </summary>
        [Fact]
        public void ApplyRemoteBatch_本轮缺失的受管键回落基线()
        {
            var settings = new Settings();
            var baseline = settings.Reporting.IntervalSec;

            settings.ApplyRemoteBatch(new Dictionary<string, object> { ["reporting.intervalSec"] = 120 });
            // 第二轮只下发别的键 → intervalSec 属于「本轮缺失」
            settings.ApplyRemoteBatch(new Dictionary<string, object> { ["upgrade.enabled"] = true });

            Assert.True(settings.TryGetEffective("reporting.intervalSec", out var effective));
            Assert.Equal(baseline, effective);
        }

        /// <summary>不在白名单里的键必须被忽略（例如 httpPort 不允许远程改，改了会把服务端踢下线）</summary>
        [Fact]
        public void ApplyRemoteBatch_不支持远程管理的键被忽略()
        {
            var settings = new Settings();
            var port = settings.HttpPort;

            var applied = settings.ApplyRemoteBatch(new Dictionary<string, object>
            {
                ["httpPort"] = 9999
            });

            Assert.Equal(0, applied);
            Assert.Equal(port, settings.HttpPort);
        }

        /// <summary>类型不符的远端值不能污染本地值（bool 位置收到 string 等）</summary>
        [Fact]
        public void ApplyRemoteBatch_类型不符时保持本地值()
        {
            var settings = new Settings();
            var baseline = settings.Reporting.IntervalSec;

            settings.ApplyRemoteBatch(new Dictionary<string, object>
            {
                ["reporting.intervalSec"] = "not-a-number"
            });

            Assert.True(settings.TryGetEffective("reporting.intervalSec", out var effective));
            Assert.Equal(baseline, effective);
        }

        /// <summary>
        /// XML 往返：Settings 拆成 POCO + SettingsStore + RemoteOverrideRegistry 之后，
        /// 序列化形状必须没变（XmlSerializer 只认 public 可读写属性，容易在重构中被悄悄破坏）。
        /// </summary>
        [Fact]
        public void Save与Load_往返保持配置值()
        {
            lock (PersistenceLock)
            {
                var path = Path.Combine(AppContext.BaseDirectory, "settings.xml");
                try
                {
                    var original = new Settings
                    {
                        HttpPort = 18080,
                        ApiKey = "round-trip-key",
                        IsKioskMode = true,
                        KioskAddress = "http://example.test/kiosk"
                    };
                    original.Reporting.IntervalSec = 77;
                    original.Upgrade.CheckIntervalMin = 45;
                    original.DeviceTypes = new List<string> { "摄像头" };

                    original.Save();

                    var loaded = new Settings();
                    loaded.Load();

                    Assert.Equal(18080, loaded.HttpPort);
                    Assert.Equal("round-trip-key", loaded.ApiKey);
                    Assert.True(loaded.IsKioskMode);
                    Assert.Equal("http://example.test/kiosk", loaded.KioskAddress);
                    Assert.Equal(77, loaded.Reporting.IntervalSec);
                    Assert.Equal(45, loaded.Upgrade.CheckIntervalMin);
                    Assert.Single(loaded.DeviceTypes);
                }
                finally
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { /* 清理失败不影响结论 */ }
                }
            }
        }

        private static readonly object PersistenceLock = new();
    }
}
