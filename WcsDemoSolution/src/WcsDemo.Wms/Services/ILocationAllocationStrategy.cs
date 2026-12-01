using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>入库空库位分配策略。</summary>
public interface ILocationAllocationStrategy
{
    Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken cancellationToken = default);
}
