using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>入库空库位分配策略。</summary>
public interface ILocationAllocationStrategy
{
    Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        CancellationToken cancellationToken = default);
}
