using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ThisDLL.Core.Services;

namespace ThisDLL.UI.Forms
{
    /// <summary>
    /// WebView2 初始化辅助：两个宿主窗体（WebViewForm / FullscreenBrowserForm）共用同一套逻辑，
    /// 避免各自复制导致行为漂移。
    ///
    /// 运行环境解析：
    ///   1) 优先使用发布包内自带的固定版本运行时目录 <see cref="BaseDir"/>\WebView2Runtime
    ///      —— 自助机即使未预装系统 Evergreen 运行时也能独立运行（发布包自带即可）；
    ///   2) 该目录不存在时回退系统 Evergreen 运行时（browserExecutableFolder = null）。
    ///
    /// profile 解析：先用固定目录 WebView2UserData；失败（多为被其他实例占用 / 上次崩溃残留锁）
    /// 再换带进程后缀的独立目录重试一次。管理控制台无 WebGL/硬件解码需求，统一禁用 GPU 合成，
    /// 规避部分机器上 msedgewebview2 GPU 子进程崩溃连带 CrashSender 弹框。
    ///
    /// 注意：WebView2 控件只能初始化一次，因此同一次 EnsureAsync 内不会跨运行环境重试——
    /// 运行环境在入口处一次性选定；profile 维度的重试则安全（首次初始化未完成可重入）。
    /// </summary>
    public static class WebView2Helper
    {
        public static async Task EnsureAsync(WebView2 webView, Logger logger, string logTag, string url)
        {
            if (webView == null) throw new ArgumentNullException(nameof(webView));

            var options = new CoreWebView2EnvironmentOptions("--disable-gpu");
            var baseDir = AppContext.BaseDirectory;

            // 运行环境：发布包自带固定版本运行时优先，不存在则系统运行时
            var localRuntime = Path.Combine(baseDir, "WebView2Runtime");
            var browserFolder = Directory.Exists(localRuntime) ? localRuntime : null;

            // profile 候选：固定目录优先，失败换 per-pid 独立目录
            var profileCandidates = new[]
            {
                Path.Combine(baseDir, "WebView2UserData"),
                Path.Combine(baseDir, $"WebView2UserData-{Environment.ProcessId}")
            };

            Exception lastEx = null;
            foreach (var profile in profileCandidates)
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(browserFolder, profile, options);
                    await webView.EnsureCoreWebView2Async(env);
                    logger?.Info($"[{logTag}] WebView2 ready (runtime={(browserFolder ?? "system")}, profile={Path.GetFileName(profile)})");
                    webView.CoreWebView2.Navigate(url);
                    return;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    logger?.Warning($"[{logTag}] WebView2 init failed (runtime={(browserFolder ?? "system")}, profile={Path.GetFileName(profile)}): {ex.Message}");
                }
            }

            var hint = browserFolder == null
                ? "当前使用系统运行时——请确认目标机已安装 WebView2 Evergreen 运行时，或在发布包内附带 WebView2Runtime 目录。"
                : $"已选定本地运行时 {localRuntime}，但该目录可能不完整或版本不匹配，请核对。";
            throw new InvalidOperationException(
                $"WebView2 初始化失败（已尝试固定/独立 profile）。{hint} 最后错误：{lastEx?.Message}", lastEx);
        }
    }
}
