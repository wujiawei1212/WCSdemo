using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>出库单业务服务：创建、整托分配、拣货下发与取消。</summary>
public interface IOutboundService
{
    /// <summary>创建出库单；单号为空时自动生成并校验明细物料存在性。</summary>
    Task<OutboundOrder> CreateAsync(
        string? orderNo,
        IReadOnlyList<OrderLineInput> lines,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>按出库分配策略为全单明细执行原子整托库存预留。</summary>
    Task<OutboundOrder> AllocateAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>开始拣货：在事务内为全部明细分配输送线、批量规划清障并生成出库及前置清障任务。</summary>
    Task<OutboundOrder> StartPickingAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>取消出库单；若处于已分配状态则同步释放已预留源库位的预留标记。</summary>
    Task<OutboundOrder> CancelAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>按出库单号查询出库单详情（含明细）。</summary>
    Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default);

    /// <summary>按状态筛选查询出库单列表。</summary>
    Task<IReadOnlyList<OutboundOrder>> ListAsync(
        OutboundOrderStatus? status = null,
        CancellationToken ct = default);
}

/// <summary>出库单业务服务实现。</summary>
public sealed class OutboundService(
    IOutboundOrderRepository outboundOrders,
    IItemRepository items,
    IContainerRepository containers,
    ILocationRepository locations,
    ITransferTaskRepository tasks,
    IOutboundAllocationStrategy outboundAllocationStrategy,
    IConveyorAllocationStrategy conveyorAllocationStrategy,
    IReachabilityService reachability,
    IRelocationService relocation,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : IOutboundService
{
    private const int DefaultOutboundPriority = 60;

    public async Task<OutboundOrder> CreateAsync(
        string? orderNo,
        IReadOnlyList<OrderLineInput> lines,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            throw new DomainException("出库单明细不能为空");
        if (lines.Any(l => l is null))
            throw new DomainException("单据明细包含空条目");

        var resolvedOrderNo = string.IsNullOrWhiteSpace(orderNo)
            ? OrderNoGenerator.Next("OUT")
            : orderNo.Trim();

        if (!string.IsNullOrWhiteSpace(orderNo)
            && await outboundOrders.GetByNoAsync(resolvedOrderNo, ct) is not null)
        {
            throw new InvalidOperationException($"出库单号 {resolvedOrderNo} 已存在");
        }

        var order = new OutboundOrder(resolvedOrderNo);
        foreach (var line in lines)
            order.AddLine(line.ItemId, line.Quantity);

        await OrderServiceHelper.EnsureItemsExistAsync(items, lines, ct);

        await outboundOrders.AddAsync(order, ct);
        await operationLogs.AddAsync(
            new OperationLog("OutboundOrder", $"创建出库单 {order.OrderNo}，共 {lines.Count} 条明细", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return order;
    }

    public async Task<OutboundOrder> AllocateAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("出库单号不能为空");

        var order = await outboundOrders.GetByNoAsync(orderNo.Trim(), ct)
            ?? throw new KeyNotFoundException($"出库单 {orderNo} 不存在");

        if (order.Status != OutboundOrderStatus.Created)
            throw new DomainException($"出库单 {order.OrderNo} 当前状态 {order.Status} 不能分配");
        if (order.Lines.Count == 0)
            throw new DomainException($"出库单 {order.OrderNo} 没有明细，不能分配");

        var allContainers = await containers.ListAllAsync(ct);
        var occupiedLocationsById = (await locations.ListByStatusAsync(LocationStatus.Occupied, ct))
            .ToDictionary(l => l.Id);

        var candidates = allContainers
            .Where(c => c.Status == ContainerStatus.InStock && c.LocationId.HasValue)
            .Select(c => occupiedLocationsById.TryGetValue(c.LocationId!.Value, out var loc)
                ? new OutboundAllocationCandidate(c, loc)
                : null)
            .Where(pair => pair is not null)
            .Select(pair => pair!)
            .ToList();

        // 整托原子匹配：委托出库分配策略（默认 FIFO），任一明细无精确整托库存则整体失败，不产生部分预留
        var usedContainerIds = new HashSet<long>();
        var usedLocationIds = new HashSet<long>();
        var allocations = new List<(OutboundOrderLine Line, Container Container, Location Location)>(order.Lines.Count);

        foreach (var line in order.Lines)
        {
            var match = outboundAllocationStrategy.SelectForLine(
                line,
                candidates,
                usedContainerIds,
                usedLocationIds);

            if (match is null)
            {
                var item = await items.GetByIdAsync(line.ItemId, ct);
                var skuLabel = item?.Sku ?? line.ItemId.ToString();
                throw new DomainException($"物料 {skuLabel} 缺少数量为 {line.Quantity} 的可用整托库存");
            }

            usedContainerIds.Add(match.Container.Id);
            usedLocationIds.Add(match.Location.Id);
            allocations.Add((line, match.Container, match.Location));
        }

        order.Allocate();
        foreach (var (line, container, loc) in allocations)
        {
            line.Reserve(container.Id, loc.Id);
            loc.Reserve();
        }

        await operationLogs.AddAsync(
            new OperationLog("OutboundOrder", $"出库单 {order.OrderNo} 完成整托分配（{allocations.Count} 托）", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return order;
    }

    public async Task<OutboundOrder> StartPickingAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("出库单号不能为空");

        OutboundOrder? resultOrder = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var order = await outboundOrders.GetByNoAsync(orderNo.Trim(), innerCt)
                ?? throw new KeyNotFoundException($"出库单 {orderNo} 不存在");

            if (order.Status != OutboundOrderStatus.Allocated)
                throw new DomainException($"出库单 {order.OrderNo} 当前状态 {order.Status} 不能开始拣货");

            // 先按序为全部明细分配目标输送线（批内累加计数实现多托负载均衡），再批量规划可达性与清障，任一明细受阻时不修改单据状态
            var lineList = order.Lines.ToList();
            var sourceLocations = new List<Location>(lineList.Count);
            foreach (var line in lineList)
            {
                if (!line.SourceLocationId.HasValue)
                    throw new DomainException($"出库单 {order.OrderNo} 存在未分配源库位的明细");

                var sourceLoc = await locations.GetByIdAsync(line.SourceLocationId.Value, innerCt)
                    ?? throw new KeyNotFoundException($"出库源库位 {line.SourceLocationId.Value} 不存在");

                sourceLocations.Add(sourceLoc);
            }

            var batchAssignedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var assignedConveyors = new List<DeviceInstance>(lineList.Count);
            var conveyorCoords = new List<GridCoord?>(lineList.Count);

            foreach (var sourceLoc in sourceLocations)
            {
                var conveyor = await conveyorAllocationStrategy.AllocateForOutboundAsync(
                    sourceLoc,
                    batchAssignedCounts,
                    innerCt);

                assignedConveyors.Add(conveyor);
                conveyorCoords.Add(new GridCoord(conveyor.Layer, conveyor.Row, conveyor.Column));
                batchAssignedCounts[conveyor.DeviceId] = batchAssignedCounts.GetValueOrDefault(conveyor.DeviceId) + 1;
            }

            var plans = await reachability.PlanBatchForInboundOrOutboundAsync(
                sourceLocations,
                extraBlockedLocationIds: null,
                conveyorCoords: conveyorCoords,
                cancellationToken: innerCt);

            order.StartPicking();

            var tasksWithClearance = new List<(TransferTask Task, IReadOnlyList<ClearanceStepPlan> Steps)>();
            for (var i = 0; i < lineList.Count; i++)
            {
                var line = lineList[i];
                var sourceLoc = sourceLocations[i];
                var conveyor = assignedConveyors[i];
                var plan = plans[i];

                line.AssignConveyor(conveyor.DeviceId);

                var task = new TransferTask(
                    OrderNoGenerator.Next("TSK"),
                    TransferTaskType.Outbound,
                    DefaultOutboundPriority,
                    sourceLoc.Code,
                    conveyor.DeviceId,
                    order.OrderNo);

                await tasks.AddAsync(task, innerCt);
                if (plan.ClearanceSteps.Count > 0)
                {
                    // 先标记等待清障再落库取 Id，避免并发调度线程在清障子任务落库前提前抢派父任务
                    task.MarkWaitingForClearance();
                    tasksWithClearance.Add((task, plan.ClearanceSteps));
                }
            }

            await operationLogs.AddAsync(
                new OperationLog("OutboundOrder", $"出库单 {order.OrderNo} 开始拣货，生成 {sourceLocations.Count} 个出库任务", operatorName),
                innerCt);

            // 先保存主任务以获取自增 Id，再关联清障子任务
            await unitOfWork.SaveChangesAsync(innerCt);

            await OrderServiceHelper.ScheduleClearancesAsync(relocation, unitOfWork, tasksWithClearance, operatorName, innerCt);
            resultOrder = order;
        }, ct);

        return resultOrder!;
    }

    public async Task<OutboundOrder> CancelAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("出库单号不能为空");

        var order = await outboundOrders.GetByNoAsync(orderNo.Trim(), ct)
            ?? throw new KeyNotFoundException($"出库单 {orderNo} 不存在");

        var wasAllocated = order.Status == OutboundOrderStatus.Allocated;
        order.Cancel();

        if (wasAllocated)
        {
            var sourceLocationIds = order.Lines
                .Where(l => l.SourceLocationId.HasValue)
                .Select(l => l.SourceLocationId!.Value)
                .Distinct()
                .ToList();

            if (sourceLocationIds.Count > 0)
            {
                var sourceLocations = await locations.ListByIdsAsync(sourceLocationIds, ct);
                foreach (var loc in sourceLocations)
                {
                    if (loc.Status == LocationStatus.Reserved)
                        loc.CancelReservation();
                }
            }
        }

        await operationLogs.AddAsync(
            new OperationLog("OutboundOrder", $"取消出库单 {order.OrderNo}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return order;
    }

    public Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default) =>
        outboundOrders.GetByNoAsync(orderNo, ct);

    public Task<IReadOnlyList<OutboundOrder>> ListAsync(
        OutboundOrderStatus? status = null,
        CancellationToken ct = default) =>
        outboundOrders.ListAsync(status, ct);
}
