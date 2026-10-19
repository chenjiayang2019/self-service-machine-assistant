using ThisDLL.Infrastructure.Camera.Plugin;
using Xunit;

namespace ThisDLL.Tests
{
    /// <summary>
    /// 摄像头插件宿主纯逻辑的回归测试。
    /// 这些规则决定「一台物理摄像头归哪个插件、会不会被去重误并」——出错时表现极隐蔽
    /// （IR 摄像头被归到 RGB 插件、同一设备出现两条记录、分辨率列表乱序），
    /// 而它们原先埋在 599 行的宿主里只能靠起界面点。
    /// </summary>
    public class CameraPluginHostLogicTests
    {
        // 运行期实测的真实写法（本机 Integrated IR Camera / Integrated Camera）：
        // winrt:  \\?\USB#VID_30C9&PID_00EC&MI_02#6&3a5c8ec3&1&0002#{24e552d7-…}\GLOBAL
        // dshow:  \\?\usb#vid_30c9&pid_00ec&mi_00#6&3a5c8ec3&1&0000#{65e8773d-…}\global
        // WMI:    USB\VID_30C9&PID_00EC&MI_02\6&3a5c8ec3&1&0002
        private const string InstancePart = "6&3a5c8ec3&1&0002";
        private const string WmiForm = @"USB\VID_30C9&PID_00EC&MI_02\" + InstancePart;
        private const string WinRtForm =
            @"\\?\USB#VID_30C9&PID_00EC&MI_02#" + InstancePart + @"#{24E552D7-6523-47F7-A647-D3465BF1F5CA}\GLOBAL";
        private const string DshowForm =
            @"\\?\usb#vid_30c9&pid_00ec&mi_02#" + InstancePart + @"#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";

        /// <summary>去重的命门：同一颗设备三种后端写法不同，归一化后必须相等</summary>
        [Fact]
        public void NormalizePnpInstance_三种后端写法归一到同一个键()
        {
            var fromWmi = CameraPluginHostLogic.NormalizePnpInstance(WmiForm);
            var fromWinRt = CameraPluginHostLogic.NormalizePnpInstance(WinRtForm);
            var fromDshow = CameraPluginHostLogic.NormalizePnpInstance(DshowForm);

            Assert.False(string.IsNullOrEmpty(fromWmi));
            Assert.Equal(fromWmi, fromWinRt);
            Assert.Equal(fromWmi, fromDshow);
        }

        [Fact]
        public void NormalizePnpInstance_无VID_PID或空输入返回空()
        {
            Assert.Equal("", CameraPluginHostLogic.NormalizePnpInstance(@"ROOT\SOMETHING\0000"));
            Assert.Equal("", CameraPluginHostLogic.NormalizePnpInstance(""));
            Assert.Equal("", CameraPluginHostLogic.NormalizePnpInstance("   "));
            Assert.Equal("", CameraPluginHostLogic.NormalizePnpInstance(null));
        }

        [Fact]
        public void NormalizePnpInstance_去前缀与压缩分隔符()
        {
            Assert.Equal(@"USB\VID_1&PID_2\X", CameraPluginHostLogic.NormalizePnpInstance(@"\\?\usb\\vid_1&pid_2\\x"));
        }

        [Fact]
        public void TryMatchDirectId_前缀匹配且大小写不敏感()
        {
            Assert.True(CameraPluginHostLogic.TryMatchDirectId("uvc.winrt::abc", "uvc.winrt", out var p1));
            Assert.Equal("abc", p1);

            Assert.True(CameraPluginHostLogic.TryMatchDirectId("UVC.WINRT::abc", "uvc.winrt", out var p2));
            Assert.Equal("abc", p2);

            Assert.False(CameraPluginHostLogic.TryMatchDirectId(DshowForm, "uvc.winrt", out var p3));
            Assert.Null(p3);
        }

        [Fact]
        public void MatchesAnyHardwareId_通配与精确()
        {
            var patterns = new[] { @"USB\VID_30C9&PID_00EC&MI_00*" };
            Assert.True(CameraPluginHostLogic.MatchesAnyHardwareId(patterns, @"usb\vid_30c9&pid_00ec&mi_00\5&x"));
            Assert.False(CameraPluginHostLogic.MatchesAnyHardwareId(patterns, @"usb\vid_9999&pid_0000\5&x"));

            // 无通配即精确匹配（大小写不敏感）
            Assert.True(CameraPluginHostLogic.MatchesAnyHardwareId(new[] { @"ROOT\X" }, @"root\x"));
            // 空清单 / 空设备号
            Assert.False(CameraPluginHostLogic.MatchesAnyHardwareId(null, "x"));
            Assert.False(CameraPluginHostLogic.MatchesAnyHardwareId(patterns, ""));
        }

        [Fact]
        public void MatchesAnyHardwareId_正则元字符按字面处理_不抛异常()
        {
            // Regex.Escape 保证规则不会变成非法正则，元字符只按字面匹配
            Assert.True(CameraPluginHostLogic.MatchesAnyHardwareId(new[] { "[abc" }, "[abc"));
            Assert.False(CameraPluginHostLogic.MatchesAnyHardwareId(new[] { "[abc" }, "abc"));
        }

        [Theory]
        [InlineData("1920x1080", 1920, 1080)]
        [InlineData("1280x720", 1280, 720)]
        [InlineData("1280X720", 0, 0)] // 仅小写 x（保持原实现行为）
        [InlineData("abc", 0, 0)]
        [InlineData("", 0, 0)]
        [InlineData("640x", 0, 0)]
        public void ParseResolution_规则(string input, int w, int h)
        {
            Assert.Equal((w, h), CameraPluginHostLogic.ParseResolution(input));
        }
    }
}
