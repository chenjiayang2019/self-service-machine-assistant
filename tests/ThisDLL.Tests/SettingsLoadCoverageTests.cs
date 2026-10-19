using System.Reflection;
using ThisDLL.Core.Services;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 护栏测试：Settings 的**每一个**公开可写属性都必须真的通过 SettingsStore.ApplyLoaded 映射回来。
    ///
    /// 为什么值得测：映射是手抄字段的（22 行赋值）。新增属性却忘了加映射时，配置会**静默失效**——
    /// 不报错、不警告、界面上也看不出来，表现为"settings.xml 里明明配了，程序就是不用"。
    /// 真实事故：TerminalApiKey 就因此丢过一次（终端不发共享密钥 → 后台 401 → 配置拉取与日志采集全挂，
    /// 排查了两轮才定位）。
    ///
    /// 本测试用反射遍历属性：**以后任何人给 Settings 加属性却忘了映射，这里立刻失败并点名属性**。
    /// </summary>
    public class SettingsLoadCoverageTests
    {
        [Fact]
        public void ApplyLoaded_映射覆盖所有公开可写属性()
        {
            var defaults = new Settings();
            var loaded = new Settings();

            var props = typeof(Settings)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                .ToArray();

            Assert.NotEmpty(props);

            // 1) 给 loaded 的每个属性塞一个「与默认值不同」的值
            foreach (var p in props)
            {
                var defaultValue = p.GetValue(defaults);
                p.SetValue(loaded, DistinctValue(p.PropertyType, defaultValue));
            }

            // 2) 映射到一个全新实例（等价于「读了一个全都配了值的 settings.xml」）
            var target = new Settings();
            SettingsStore.ApplyLoaded(target, loaded);

            // 3) 逐个断言，把漏映射的属性全部点名（而不是只报第一个）
            var missing = props
                .Where(p => !ValueEquals(p.GetValue(loaded), p.GetValue(target)))
                .Select(p => p.Name)
                .ToArray();

            Assert.True(missing.Length == 0,
                "以下 Settings 属性未在 SettingsStore.ApplyLoaded 中映射，配置会静默失效："
                + string.Join(", ", missing));
        }

        /// <summary>造一个与该类型默认值不同的值</summary>
        private static object DistinctValue(Type type, object current)
        {
            if (type == typeof(bool)) return !(current is bool b && b);
            if (type == typeof(int)) return (current is int i ? i : 0) + 7;
            if (type == typeof(string)) return "distinct-value";
            if (type == typeof(List<string>)) return new List<string> { "a", "b" };

            // 配置段（引用类型）：换一个全新实例即可——映射语义是「整段替换」，因此断言引用相等
            if (type.IsClass)
            {
                return Activator.CreateInstance(type) ?? current;
            }

            return current;
        }

        private static bool ValueEquals(object expected, object actual)
        {
            if (ReferenceEquals(expected, actual)) return true;

            if (expected is System.Collections.IEnumerable ee && actual is System.Collections.IEnumerable ae
                && expected is not string)
            {
                return ee.Cast<object>().SequenceEqual(ae.Cast<object>());
            }

            return Equals(expected, actual);
        }
    }
}
