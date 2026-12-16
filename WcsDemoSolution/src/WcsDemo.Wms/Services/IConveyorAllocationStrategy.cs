using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>出库输送线出入口自动分配策略接口，便于后续扩展单向口或加权策略。</summary>
public interface IConveyorAllocationStrategy
{
    /// <summary>为指定出库源库位分配最优可达输送线设备实例。</summary>
    /// <param name="sourceLocation">出库货物所在源库位。</param>
    /// <param name="batchAssignedCounts">同一出库单批内已分配给各输送线设备编号的任务计数，用于多托出库时的负载均衡；可为 <see langword="null"/>。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>选定的可达输送线设备实例。</returns>
    Task<DeviceInstance> AllocateForOutboundAsync(
        Location sourceLocation,
        IReadOnlyDictionary<string, int>? batchAssignedCounts = null,
        CancellationToken ct = default);
}
