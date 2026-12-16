using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>单据明细输入（物料与数量）。</summary>
public sealed record OrderLineInput(long ItemId, int Quantity);

/// <summary>入库/出库服务共享辅助方法。</summary>
internal static class OrderServiceHelper
{
    /// <summary>校验单据明细中涉及的物料主数据均存在（按物料主键去重查询）。</summary>
    public static async Task EnsureItemsExistAsync(
        IItemRepository items,
        IEnumerable<OrderLineInput> lines,
        CancellationToken ct)
    {
        var verifiedItemIds = new HashSet<long>();
        foreach (var line in lines)
        {
            if (line.ItemId < 1 || !verifiedItemIds.Add(line.ItemId))
                continue;

            _ = await items.GetByIdAsync(line.ItemId, ct)
                ?? throw new KeyNotFoundException($"物料 {line.ItemId} 不存在");
        }
    }

    /// <summary>在主任务落库取得主键后，批量为其编排前置清障子任务并提交持久化。</summary>
    public static async Task ScheduleClearancesAsync(
        IRelocationService relocation,
        IUnitOfWork unitOfWork,
        IReadOnlyList<(TransferTask Task, IReadOnlyList<ClearanceStepPlan> Steps)> tasksWithClearance,
        string? operatorName,
        CancellationToken ct)
    {
        if (tasksWithClearance.Count == 0)
            return;

        foreach (var (task, steps) in tasksWithClearance)
            await relocation.ScheduleClearanceAsync(task, steps, operatorName, ct);

        await unitOfWork.SaveChangesAsync(ct);
    }
}

/// <summary>入库单业务服务：创建、收货分配与取消。</summary>
public interface IInboundService
{
    /// <summary>创建入库单；单号为空时自动生成，未显式指定输送线且全局仅 1 条输送线时自动绑定。</summary>
    Task<InboundOrder> CreateAsync(
        string? orderNo,
        IReadOnlyList<OrderLineInput> lines,
        string? sourceConveyorId = null,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>开始收货：在事务内批量分配空闲库位、规划清障路径、锁定库位并下发入库及清障任务。</summary>
    Task<InboundOrder> ReceiveAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>取消尚未开始执行或仅存在未派发排队主任务的入库单，并释放已锁定库位。</summary>
    Task<InboundOrder> CancelAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>按入库单号查询入库单详情（含明细）。</summary>
    Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default);

    /// <summary>按状态筛选查询入库单列表。</summary>
    Task<IReadOnlyList<InboundOrder>> ListAsync(
        InboundOrderStatus? status = null,
        CancellationToken ct = default);
}

/// <summary>入库单业务服务实现。</summary>
public sealed class InboundService(
    IInboundOrderRepository inboundOrders,
    IItemRepository items,
    ILayoutRepository layouts,
    ITransferTaskRepository tasks,
    ILocationService locationService,
    IReachabilityService reachability,
    IRelocationService relocation,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : IInboundService
{
    private const int DefaultInboundPriority = 50;

    public async Task<InboundOrder> CreateAsync(
        string? orderNo,
        IReadOnlyList<OrderLineInput> lines,
        string? sourceConveyorId = null,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            throw new DomainException("入库单明细不能为空");
        if (lines.Any(l => l is null))
            throw new DomainException("单据明细包含空条目");

        var resolvedOrderNo = string.IsNullOrWhiteSpace(orderNo)
            ? OrderNoGenerator.Next("IN")
            : orderNo.Trim();

        if (!string.IsNullOrWhiteSpace(orderNo)
            && await inboundOrders.GetByNoAsync(resolvedOrderNo, ct) is not null)
        {
            throw new InvalidOperationException($"入库单号 {resolvedOrderNo} 已存在");
        }

        var resolvedConveyorId = await ResolveSourceConveyorOnCreateAsync(sourceConveyorId, ct);

        var order = new InboundOrder(resolvedOrderNo, resolvedConveyorId);
        foreach (var line in lines)
            order.AddLine(line.ItemId, line.Quantity);

        await OrderServiceHelper.EnsureItemsExistAsync(items, lines, ct);

        await inboundOrders.AddAsync(order, ct);
        await operationLogs.AddAsync(
            new OperationLog("InboundOrder", $"创建入库单 {order.OrderNo}（入库口 {order.SourceConveyorId}），共 {lines.Count} 条明细", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return order;
    }

    public async Task<InboundOrder> ReceiveAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("入库单号不能为空");

        InboundOrder? resultOrder = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var order = await inboundOrders.GetByNoAsync(orderNo.Trim(), innerCt)
                ?? throw new KeyNotFoundException($"入库单 {orderNo} 不存在");

            if (order.Status != InboundOrderStatus.Created)
                throw new DomainException($"入库单 {order.OrderNo} 当前状态 {order.Status} 不能开始收货");
            if (order.Lines.Count == 0)
                throw new DomainException($"入库单 {order.OrderNo} 没有明细，不能开始收货");

            var conveyor = await ResolveConveyorForReceiveAsync(order, innerCt);
            var sourceConveyorCoord = new GridCoord(conveyor.Layer, conveyor.Row, conveyor.Column);

            // 先对全部明细完成互异库位分配，再批量预规划可达性与清障（共享缓冲位占用状态），避免部分成功后留下脏锁定状态
            var chosenLocationIds = new HashSet<long>();
            var lineAllocations = new List<(InboundOrderLine Line, Location TargetLocation)>(order.Lines.Count);

            foreach (var line in order.Lines)
            {
                var targetLoc = await locationService.AllocateForInboundAsync(
                        line.ItemId,
                        chosenLocationIds,
                        sourceConveyorCoord,
                        innerCt)
                    ?? throw new DomainException($"入库单 {order.OrderNo} 可用空闲库位不足");

                chosenLocationIds.Add(targetLoc.Id);
                lineAllocations.Add((line, targetLoc));
            }

            var targetLocations = lineAllocations.Select(x => x.TargetLocation).ToList();
            var conveyorCoords = Enumerable.Repeat<GridCoord?>(sourceConveyorCoord, targetLocations.Count).ToList();
            var plans = await reachability.PlanBatchForInboundOrOutboundAsync(
                targetLocations,
                chosenLocationIds,
                conveyorCoords,
                cancellationToken: innerCt);

            if (string.IsNullOrWhiteSpace(order.SourceConveyorId))
                order.BindConveyor(conveyor.DeviceId);

            order.StartReceiving();

            var tasksWithClearance = new List<(TransferTask Task, IReadOnlyList<ClearanceStepPlan> Steps)>();
            for (var i = 0; i < lineAllocations.Count; i++)
            {
                var (line, targetLoc) = lineAllocations[i];
                var plan = plans[i];

                targetLoc.Lock();
                line.AssignTarget(targetLoc.Id);

                var task = new TransferTask(
                    OrderNoGenerator.Next("TSK"),
                    TransferTaskType.Inbound,
                    DefaultInboundPriority,
                    conveyor.DeviceId,
                    targetLoc.Code,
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
                new OperationLog("InboundOrder", $"开始收货入库单 {order.OrderNo}（入库口 {conveyor.DeviceId}），生成 {lineAllocations.Count} 个入库任务", operatorName),
                innerCt);

            // 先保存主任务以获取自增 Id，再关联清障子任务
            await unitOfWork.SaveChangesAsync(innerCt);

            await OrderServiceHelper.ScheduleClearancesAsync(relocation, unitOfWork, tasksWithClearance, operatorName, innerCt);
            resultOrder = order;
        }, ct);

        return resultOrder!;
    }

    private async Task<IReadOnlyList<DeviceInstance>> LoadCurrentConveyorsAsync(CancellationToken ct)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        var version = warehouse is null ? null : await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (warehouse is null || version is null)
            return [];

        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        return devices.Where(d => d.Kind == DeviceKind.Conveyor).ToList();
    }

    private async Task<string> ResolveSourceConveyorOnCreateAsync(
        string? sourceConveyorId,
        CancellationToken ct)
    {
        var conveyors = await LoadCurrentConveyorsAsync(ct);
        if (conveyors.Count == 0)
            throw new DomainException("当前布局未配置输送线出入口");

        if (!string.IsNullOrWhiteSpace(sourceConveyorId))
        {
            var trimmed = sourceConveyorId.Trim();
            var matched = conveyors.FirstOrDefault(
                c => string.Equals(c.DeviceId, trimmed, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                throw new DomainException($"入库输送线 {trimmed} 不存在");
            return matched.DeviceId;
        }

        if (conveyors.Count == 1)
            return conveyors[0].DeviceId;

        throw new DomainException("当前布局存在多条输送线，请明确绑定入库输送线");
    }

    private async Task<DeviceInstance> ResolveConveyorForReceiveAsync(
        InboundOrder order,
        CancellationToken ct)
    {
        var conveyors = await LoadCurrentConveyorsAsync(ct);
        if (conveyors.Count == 0)
            throw new DomainException("当前布局未配置输送线出入口");

        if (!string.IsNullOrWhiteSpace(order.SourceConveyorId))
        {
            var matched = conveyors.FirstOrDefault(
                c => string.Equals(c.DeviceId, order.SourceConveyorId, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                throw new DomainException($"入库输送线 {order.SourceConveyorId} 不存在");
            return matched;
        }

        if (conveyors.Count == 1)
            return conveyors[0];

        throw new DomainException("当前布局存在多条输送线，请明确绑定入库输送线");
    }

    public async Task<InboundOrder> CancelAsync(
        string orderNo,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("入库单号不能为空");

        var order = await inboundOrders.GetByNoAsync(orderNo.Trim(), ct)
            ?? throw new KeyNotFoundException($"入库单 {orderNo} 不存在");

        if (order.Status == InboundOrderStatus.Receiving)
        {
            var orderTasks = await tasks.ListByOrderNoAsync(order.OrderNo, ct);

            // 若任一主任务已开始执行、已完成、处于清障等待或存在清障/恢复子任务，禁止直接取消以免破坏现场一致性
            if (orderTasks.Any(t =>
                    t.Status is TransferTaskStatus.Executing or TransferTaskStatus.Completed
                    || t.WaitingForClearance))
            {
                throw new InvalidOperationException($"入库单 {order.OrderNo} 存在已执行或清障中任务，不能直接取消");
            }

            foreach (var task in orderTasks)
            {
                var children = await tasks.ListChildrenAsync(task.Id, ct);
                if (children.Count > 0)
                    throw new InvalidOperationException("存在清障或恢复关联任务，不能直接取消入库单");
            }

            var lockedLocations = new List<Location>();
            foreach (var line in order.Lines)
            {
                if (!line.TargetLocationId.HasValue)
                    continue;

                var loc = await locationService.GetByIdAsync(line.TargetLocationId.Value, ct);
                if (loc is null)
                    continue;

                if (loc.Status == LocationStatus.Occupied)
                    throw new InvalidOperationException($"入库单 {order.OrderNo} 目标库位 {loc.Code} 已生成库存，不能直接取消");

                if (loc.Status == LocationStatus.Locked)
                    lockedLocations.Add(loc);
            }

            foreach (var loc in lockedLocations)
                loc.Release();

            foreach (var task in orderTasks.Where(t => t.Status == TransferTaskStatus.Queued))
                task.Fail("ORDER_CANCELLED");
        }

        order.Cancel();

        await operationLogs.AddAsync(
            new OperationLog("InboundOrder", $"取消入库单 {order.OrderNo}", operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return order;
    }

    public Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default) =>
        inboundOrders.GetByNoAsync(orderNo, ct);

    public Task<IReadOnlyList<InboundOrder>> ListAsync(
        InboundOrderStatus? status = null,
        CancellationToken ct = default) =>
        inboundOrders.ListAsync(status, ct);
}
