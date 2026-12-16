using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>入库空库位分配策略。</summary>
public interface ILocationAllocationStrategy
{
    /// <summary>为指定物料分配一个可用的空闲目标库位。</summary>
    /// <param name="itemId">入库物料主键。</param>
    /// <param name="excludedLocationIds">需要排除的库位主键集合（如同一入库单前置明细已占用的库位）。</param>
    /// <param name="sourceConveyorCoord">入库输送线网格坐标；用于距离排序与直达/清障可达性校验。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分配到的空闲库位；无满足可达性条件的空位时返回 <see langword="null"/>。</returns>
    Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken cancellationToken = default);
}
