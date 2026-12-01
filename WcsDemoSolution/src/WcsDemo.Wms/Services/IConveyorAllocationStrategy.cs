using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>出库输送线出入口自动分配策略接口，便于后续扩展单向口或加权策略。</summary>
public interface IConveyorAllocationStrategy
{
    /// <summary>为指定出库源库位分配最优可达输送线设备实例。</summary>
    Task<DeviceInstance> AllocateForOutboundAsync(
        Location sourceLocation,
        IReadOnlyDictionary<string, int>? batchAssignedCounts = null,
        CancellationToken ct = default);
}
