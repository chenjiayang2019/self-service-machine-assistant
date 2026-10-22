using System.Threading;

namespace ThisDLL.Plugin.Abstractions
{
    /// <summary>
    /// 危险动作的**本地现场确认**（由宿主实现）：在终端屏幕右下角弹出带倒计时的提示，
    /// 给站在机器前的人一个反悔窗口（例如误下发了关机，现场人员可以点「取消」）。
    ///
    /// 设计说明（为什么是独立接口而不是往 IPluginContext 里加方法）：
    /// IPluginContext 是插件与宿主之间的主契约，**新增方法会让现场残留的旧插件 DLL
    /// 因接口方法表不完整而 TypeLoadException**（插件与主程序分开升级时真实会发生）。
    /// 做成独立的可选接口后，插件用 `ctx as IDangerousActionConfirmer` 做能力探测：
    /// 拿不到（旧宿主）就退化为「直接执行」，行为与改造前一致，不会崩。
    /// </summary>
    public interface IDangerousActionConfirmer
    {
        /// <summary>
        /// 弹出倒计时确认，阻塞到有结果为止。
        /// </summary>
        /// <param name="actionText">动作名，如「系统重启」「关机」</param>
        /// <param name="detail">补充说明（显示在副标题）</param>
        /// <param name="countdownSec">倒计时秒数</param>
        /// <param name="token">插件停止时中止等待（返回 false）</param>
        /// <returns>true = 倒计时自然结束，可以执行；false = 现场用户点了取消，**不得执行**</returns>
        bool ConfirmDangerousAction(string actionText, string detail, int countdownSec, CancellationToken token);
    }
}
