using System.Text.Json;
using ThisDLL.Infrastructure.Http;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 摄像头参数 schema 的核心不变量。
    ///
    /// 为什么值得测：schema 是「前后端唯一契约」——设置页按它渲染、保存接口按它校验。
    /// 一旦「展示的键」和「可保存的键」漂移，症状是「界面能改、保存报未知参数」或
    /// 「保存成功但没生效」，这类问题在界面上一眼看不出来，只能靠不变量兜住。
    /// </summary>
    public class CameraOptionsSchemaTests
    {
        /// <summary>schema 里展示的控件键，必须都能被保存接口接受</summary>
        [Fact]
        public void BuildGroups_展示的每个控件键都必须可保存()
        {
            var allowed = CameraOptionsSchema.AllowedKeys();
            var shown = CameraOptionsSchema.BuildGroups(true)
                .SelectMany(g => g.Controls)
                .Select(c => c.Key)
                .Where(k => !string.IsNullOrEmpty(k))
                .ToList();

            Assert.NotEmpty(shown);
            var notAllowed = shown.Where(k => !allowed.Contains(k)).ToList();
            Assert.True(notAllowed.Count == 0,
                $"schema 展示了无法保存的键：{string.Join(", ", notAllowed)}");
        }

        /// <summary>反向：可保存的键必须在界面上有入口，否则是「只能通过接口改的隐藏参数」</summary>
        [Fact]
        public void AllowedKeys_每个可保存键都必须出现在schema里()
        {
            var shown = CameraOptionsSchema.BuildGroups(true)
                .SelectMany(g => g.Controls)
                .Select(c => c.Key)
                .Where(k => !string.IsNullOrEmpty(k))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var hidden = CameraOptionsSchema.AllowedKeys().Where(k => !shown.Contains(k)).ToList();
            Assert.True(hidden.Count == 0,
                $"以下键可保存但界面上没有控件：{string.Join(", ", hidden)}");
        }

        /// <summary>已移除的参数必须被显式拒绝，不能被 System.Text.Json 静默丢弃</summary>
        [Fact]
        public void TryValidate_已移除的参数进入unknownKeys()
        {
            var posted = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["colorFilter"] = Json("true"),
                ["jpegQuality"] = Json("80")
            };

            var ok = CameraOptionsSchema.TryValidate(posted, _ => true, out var errors, out var unknownKeys);

            Assert.False(ok);
            Assert.Contains("colorFilter", unknownKeys);
            Assert.DoesNotContain("jpegQuality", unknownKeys);
        }

        [Fact]
        public void TryValidate_越界数值进入errors()
        {
            var posted = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["jpegQuality"] = Json("999")
            };

            var ok = CameraOptionsSchema.TryValidate(posted, _ => true, out var errors, out var unknownKeys);

            Assert.False(ok);
            Assert.Empty(unknownKeys);
            Assert.Contains(errors, e => e.Key == "jpegQuality");
        }

        [Fact]
        public void TryValidate_合法值通过()
        {
            var posted = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["jpegQuality"] = Json("80"),
                ["flip"] = Json("true")
            };

            var ok = CameraOptionsSchema.TryValidate(posted, _ => true, out var errors, out var unknownKeys);

            Assert.True(ok, $"不应拒绝合法值：errors={string.Join(";", errors.Select(e => e.Key + ":" + e.Reason))}");
            Assert.Empty(errors);
            Assert.Empty(unknownKeys);
        }

        /// <summary>叠加图片不存在时必须拒绝（否则会存下一个指向不存在的文件名）</summary>
        [Fact]
        public void TryValidate_叠加图片不存在时拒绝()
        {
            var posted = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
            {
                ["overlayImageEnabled"] = Json("true"),
                ["overlayImageName"] = Json("\"not-exists.png\"")
            };

            var ok = CameraOptionsSchema.TryValidate(posted, _ => false, out var errors, out _);

            Assert.False(ok);
            Assert.Contains(errors, e => e.Key == "overlayImageName");
        }

        private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();
    }
}
