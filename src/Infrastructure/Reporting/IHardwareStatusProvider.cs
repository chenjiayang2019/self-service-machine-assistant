using ThisDLL.Core.Models;

namespace ThisDLL.Infrastructure.Reporting
{
    /// <summary>
    /// 硬件状态采集器 SPI：每个采集器负责一个模块（camera/printer/cardReader/network/system）。
    /// 实现要求：Collect 内部消化所有异常（异常时返回 error 状态），单次耗时不超过 2 秒。
    /// </summary>
    public interface IHardwareStatusProvider
    {
        /// <summary>模块名，如 camera / printer / cardReader / network</summary>
        string ModuleName { get; }

        ReportModuleStatus Collect();
    }
}