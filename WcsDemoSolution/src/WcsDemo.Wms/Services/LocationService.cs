using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>人工介入修改库位状态与容器信息的请求 DTO。</summary>
/// <param name="Status">目标库位状态。</param>
/// <param name="HasContainer">修改后库位是否绑定在库容器；空闲/锁定/禁用态必须为 <see langword="false"/>，占用/预留态必须为 <see langword="true"/>。</param>
/// <param name="ContainerBarcode">容器条码（有货时必填）。</param>
/// <param name="ItemId">物料主键（有货时必填）。</param>
/// <param name="Quantity">容器内物料数量（有货时必填且大于 0）。</param>
/// <param name="Remark">人工调整备注，同时截取前 64 字符记入库存调整流水单号。</param>
/// <param name="BatchNo">批次号；空白时新建容器按当前北京时间切日生成，修改既有容器时保留原批次号。</param>
public sealed record UpdateLocationManualRequest(
    LocationStatus Status,
    bool HasContainer,
    string? ContainerBarcode,
    long? ItemId,
    int? Quantity,
    string? Remark,
    string? BatchNo = null);

/// <summary>库位查询、启禁用、人工恢复编辑与入库分配服务。</summary>
public interface ILocationService
{
    /// <summary>按状态与楼层筛选查询库位列表。</summary>
    Task<IReadOnlyList<Location>> ListAsync(
        LocationStatus? status = null,
        int? layer = null,
        CancellationToken ct = default);

    /// <summary>按主键查询库位。</summary>
    Task<Location?> GetByIdAsync(long id, CancellationToken ct = default);

    /// <summary>启用处于禁用状态的库位。</summary>
    Task<Location> EnableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>禁用空闲库位。</summary>
    Task<Location> DisableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>在事务内人工修正库位状态及其绑定容器，并记录调整流水与操作日志。</summary>
    Task<Location> UpdateManuallyAsync(
        long id,
        UpdateLocationManualRequest request,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>委托入库库位分配策略为指定物料分配目标空库位。</summary>
    Task<Location?> AllocateForInboundAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken ct = default);
}

/// <summary>库位查询、启禁用、人工恢复编辑与入库分配服务实现。</summary>
public sealed class LocationService(
    ILocationRepository locations,
    ILocationAllocationStrategy allocationStrategy,
    IContainerRepository containers,
    IItemRepository items,
    IInventoryTransactionRepository transactions,
    ITransferTaskRepository tasks,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : ILocationService
{
    public async Task<IReadOnlyList<Location>> ListAsync(
        LocationStatus? status = null,
        int? layer = null,
        CancellationToken ct = default)
    {
        var list = status.HasValue
            ? await locations.ListByStatusAsync(status.Value, ct)
            : await locations.ListAllAsync(ct);

        if (layer.HasValue)
            return list.Where(l => l.Layer == layer.Value).ToList();

        return list;
    }

    public Task<Location?> GetByIdAsync(long id, CancellationToken ct = default) =>
        locations.GetByIdAsync(id, ct);

    public async Task<Location> EnableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        var location = await locations.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"库位 {id} 不存在");

        location.Enable();
        await operationLogs.AddAsync(
            new OperationLog("Location", $"启用库位 {location.Code}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return location;
    }

    public async Task<Location> DisableAsync(
        long id,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        var location = await locations.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"库位 {id} 不存在");

        location.Disable();
        await operationLogs.AddAsync(
            new OperationLog("Location", $"禁用库位 {location.Code}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return location;
    }

    public async Task<Location> UpdateManuallyAsync(
        long id,
        UpdateLocationManualRequest request,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Location? result = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var location = await locations.GetByIdAsync(id, innerCt)
                ?? throw new KeyNotFoundException($"库位 {id} 不存在");

            // 1. 活跃任务与清障暂存防护：存在 Queued/Executing/WaitingPickup 任务或 Staged 容器引用该库位时拒绝
            var queuedTasks = await tasks.ListQueuedAsync(innerCt);
            var executingTasks = await tasks.ListAllAsync(TransferTaskStatus.Executing, null, 500, innerCt);
            var waitingPickupTasks = await tasks.ListWaitingPickupAsync(innerCt);
            var hasActiveTask = queuedTasks
                .Concat(executingTasks)
                .Concat(waitingPickupTasks)
                .Any(t => string.Equals(t.SourceCode, location.Code, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.TargetCode, location.Code, StringComparison.OrdinalIgnoreCase));

            var allContainers = await containers.ListAllAsync(innerCt);
            var hasStagedRef = allContainers.Any(c =>
                c.Status == ContainerStatus.Staged && c.OriginalLocationId == location.Id);

            if (hasActiveTask || hasStagedRef)
                throw new InvalidOperationException("该库位存在进行中任务或暂存关联，请先处理对应任务后再手动修改");

            var existing = await containers.GetByLocationAsync(location.Id, innerCt);
            var rawOrderNo = string.IsNullOrWhiteSpace(request.Remark)
                ? $"MANUAL-{location.Code}"
                : request.Remark.Trim();
            var orderNo = rawOrderNo.Length > 64 ? rawOrderNo[..64] : rawOrderNo;

            // 2. 状态与容器一致性校验与更新
            if (request.Status is LocationStatus.Free or LocationStatus.Disabled or LocationStatus.Locked)
            {
                if (request.HasContainer)
                    throw new DomainException("空闲/锁定/禁用库位不能绑定在库容器");

                if (existing is not null)
                {
                    var oldItemId = existing.ItemId;
                    var oldQty = existing.Quantity;
                    existing.ClearFromLocationManually();
                    await transactions.AddAsync(
                        new InventoryTransaction(
                            InventoryTransactionType.ManualAdjust,
                            oldItemId,
                            oldQty,
                            existing.Id,
                            fromLocationId: location.Id,
                            toLocationId: null,
                            orderNo: orderNo),
                        innerCt);
                }
            }
            else if (request.Status is LocationStatus.Occupied or LocationStatus.Reserved)
            {
                if (!request.HasContainer)
                    throw new DomainException("占用/预留库位必须绑定在库容器");
                if (string.IsNullOrWhiteSpace(request.ContainerBarcode))
                    throw new DomainException("容器条码不能为空");
                var barcode = request.ContainerBarcode.Trim();
                if (barcode.Length > 64)
                    throw new DomainException("容器条码长度不能超过 64");
                if (request.ItemId is null or < 1)
                    throw new DomainException("必须指定有效的物料");
                if (request.Quantity is null or <= 0)
                    throw new DomainException("容器数量必须大于 0");

                var item = await items.GetByIdAsync(request.ItemId.Value, innerCt)
                    ?? throw new DomainException($"物料 {request.ItemId.Value} 不存在");

                var sameBarcode = await containers.GetByBarcodeAsync(barcode, innerCt);
                if (sameBarcode is not null && (existing is null || sameBarcode.Id != existing.Id))
                    throw new DomainException($"容器条码 {barcode} 已被其他容器占用");

                // 空白批次号归一化为 null：新建时走默认北京时间切日，编辑时保留原批次号
                var normalizedBatchNo = string.IsNullOrWhiteSpace(request.BatchNo)
                    ? null
                    : request.BatchNo;

                if (existing is not null)
                {
                    var oldItemId = existing.ItemId;
                    var oldQty = existing.Quantity;
                    var oldBarcode = existing.Barcode;
                    var oldBatchNo = existing.BatchNo;
                    existing.UpdateInfoManually(barcode, item.Id, request.Quantity.Value, normalizedBatchNo);

                    if (oldItemId != item.Id)
                    {
                        // 更换物料时拆分为“原物料出库调整 + 新物料入库调整”两条流水，保证分 SKU 账目平衡
                        await transactions.AddAsync(
                            new InventoryTransaction(
                                InventoryTransactionType.ManualAdjust,
                                oldItemId,
                                oldQty,
                                existing.Id,
                                fromLocationId: location.Id,
                                toLocationId: null,
                                orderNo: orderNo),
                            innerCt);
                        await transactions.AddAsync(
                            new InventoryTransaction(
                                InventoryTransactionType.ManualAdjust,
                                item.Id,
                                request.Quantity.Value,
                                existing.Id,
                                fromLocationId: null,
                                toLocationId: location.Id,
                                orderNo: orderNo),
                            innerCt);
                    }
                    else if (request.Quantity.Value > oldQty)
                    {
                        await transactions.AddAsync(
                            new InventoryTransaction(
                                InventoryTransactionType.ManualAdjust,
                                item.Id,
                                request.Quantity.Value - oldQty,
                                existing.Id,
                                fromLocationId: null,
                                toLocationId: location.Id,
                                orderNo: orderNo),
                            innerCt);
                    }
                    else if (request.Quantity.Value < oldQty)
                    {
                        await transactions.AddAsync(
                            new InventoryTransaction(
                                InventoryTransactionType.ManualAdjust,
                                item.Id,
                                oldQty - request.Quantity.Value,
                                existing.Id,
                                fromLocationId: location.Id,
                                toLocationId: null,
                                orderNo: orderNo),
                            innerCt);
                    }
                    else if (!string.Equals(oldBarcode, barcode, StringComparison.Ordinal)
                        || !string.Equals(oldBatchNo, existing.BatchNo, StringComparison.Ordinal))
                    {
                        // 数量与物料未变但条码或批次号变更时，记录同库位审计流水留痕
                        await transactions.AddAsync(
                            new InventoryTransaction(
                                InventoryTransactionType.ManualAdjust,
                                item.Id,
                                request.Quantity.Value,
                                existing.Id,
                                fromLocationId: location.Id,
                                toLocationId: location.Id,
                                orderNo: orderNo),
                            innerCt);
                    }
                }
                else
                {
                    var inboundAt = BeijingTime.Now;
                    var created = new Container(barcode, item.Id, request.Quantity.Value, location.Id, inboundAt, normalizedBatchNo);
                    await containers.AddAsync(created, innerCt);
                    await unitOfWork.SaveChangesAsync(innerCt);
                    await transactions.AddAsync(
                        new InventoryTransaction(
                            InventoryTransactionType.ManualAdjust,
                            item.Id,
                            request.Quantity.Value,
                            created.Id,
                            fromLocationId: null,
                            toLocationId: location.Id,
                            orderNo: orderNo,
                            occurredAt: inboundAt),
                        innerCt);
                }
            }
            else
            {
                throw new DomainException($"不支持的库位状态：{request.Status}");
            }

            var oldStatus = location.Status;
            location.SetStatusManually(request.Status);

            var remarkPart = string.IsNullOrWhiteSpace(request.Remark)
                ? string.Empty
                : $"，备注：{request.Remark.Trim()}";
            await operationLogs.AddAsync(
                new OperationLog(
                    "Location",
                    $"人工修改库位 {location.Code}（状态：{oldStatus} -> {request.Status}，有货：{request.HasContainer}{remarkPart}）",
                    operatorName),
                innerCt);

            await unitOfWork.SaveChangesAsync(innerCt);
            result = location;
        }, ct);

        return result!;
    }

    public Task<Location?> AllocateForInboundAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        GridCoord? sourceConveyorCoord = null,
        CancellationToken ct = default) =>
        allocationStrategy.AllocateAsync(itemId, excludedLocationIds, sourceConveyorCoord, ct);
}
