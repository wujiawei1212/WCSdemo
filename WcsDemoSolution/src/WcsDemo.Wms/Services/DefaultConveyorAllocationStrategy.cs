using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>
/// 默认出库输送线分配策略：
/// 过滤不可达候选后按 同层优先 → 活跃任务总负载（含批内已分配）→ 空车综合步数距离 → DeviceId 字典序择优。
/// </summary>
public sealed class DefaultConveyorAllocationStrategy(
    ILayoutRepository layouts,
    ITransferTaskRepository tasks) : IConveyorAllocationStrategy
{
    /// <summary>按同层优先、活跃负载最低、空车步数最短及设备编号字典序为出库库位择优分配输送线。</summary>
    public async Task<DeviceInstance> AllocateForOutboundAsync(
        Location sourceLocation,
        IReadOnlyDictionary<string, int>? batchAssignedCounts = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceLocation);

        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        var version = warehouse is null ? null : await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (warehouse is null || version is null)
            throw new DomainException("当前布局未配置输送线出入口");

        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        var conveyors = devices
            .Where(d => d.Kind == DeviceKind.Conveyor)
            .ToList();
        if (conveyors.Count == 0)
            throw new DomainException("当前布局未配置输送线出入口");

        var cells = await layouts.ListGridCellsAsync(version.Id, ct);
        var graph = WmsGridGraph.Build(warehouse, cells, locations: [], buffers: []);
        var lifts = devices
            .Where(d => d.Kind == DeviceKind.Lift)
            .ToList();

        var loadByConveyor = await ComputeActiveLoadsAsync(conveyors, batchAssignedCounts, ct);
        var sourceCoord = new GridCoord(sourceLocation.Layer, sourceLocation.Row, sourceLocation.Column);

        DeviceInstance? bestConveyor = null;
        var bestSameLayerRank = int.MaxValue;
        var bestLoad = int.MaxValue;
        var bestDistance = int.MaxValue;

        foreach (var conveyor in conveyors)
        {
            var conveyorCoord = new GridCoord(conveyor.Layer, conveyor.Row, conveyor.Column);
            var distance = ComputeDistance(graph, lifts, sourceCoord, conveyorCoord);
            if (distance is null)
                continue;

            var sameLayerRank = sourceLocation.Layer == conveyor.Layer ? 0 : 1;
            var load = loadByConveyor.GetValueOrDefault(conveyor.DeviceId);

            if (IsBetter(
                sameLayerRank, load, distance.Value, conveyor.DeviceId,
                bestConveyor, bestSameLayerRank, bestLoad, bestDistance))
            {
                bestConveyor = conveyor;
                bestSameLayerRank = sameLayerRank;
                bestLoad = load;
                bestDistance = distance.Value;
            }
        }

        if (bestConveyor is null)
            throw new DomainException($"出库源库位 {sourceLocation.Code} 无可达的输送线出入口");

        return bestConveyor;
    }

    private async Task<Dictionary<string, int>> ComputeActiveLoadsAsync(
        IReadOnlyList<DeviceInstance> conveyors,
        IReadOnlyDictionary<string, int>? batchAssignedCounts,
        CancellationToken ct)
    {
        var loadByConveyor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var conveyor in conveyors)
            loadByConveyor[conveyor.DeviceId] = 0;

        // 将待取货（WaitingPickup）也计入负载：货托尚未离开输送线取货位前仍会占用出入口节拍
        var queuedTasks = await tasks.ListQueuedAsync(ct);
        var executingTasks = await tasks.ListAllAsync(
            status: TransferTaskStatus.Executing,
            take: int.MaxValue,
            cancellationToken: ct);
        var waitingPickupTasks = await tasks.ListWaitingPickupAsync(ct);

        AccumulateTaskLoads(loadByConveyor, queuedTasks);
        AccumulateTaskLoads(loadByConveyor, executingTasks);
        AccumulateTaskLoads(loadByConveyor, waitingPickupTasks);

        // 叠加同一出库单批内前置明细已选中的计数，防止多托出库全挤向同一输送线
        if (batchAssignedCounts is not null)
        {
            foreach (var (deviceId, count) in batchAssignedCounts)
            {
                if (count > 0 && loadByConveyor.TryGetValue(deviceId, out var current))
                    loadByConveyor[deviceId] = current + count;
            }
        }

        return loadByConveyor;
    }

    private static void AccumulateTaskLoads(
        Dictionary<string, int> loadByConveyor,
        IReadOnlyList<TransferTask> activeTasks)
    {
        foreach (var task in activeTasks)
        {
            var conveyorCode = task.Type switch
            {
                TransferTaskType.Inbound => task.SourceCode,
                TransferTaskType.Outbound => task.TargetCode,
                _ => null,
            };

            if (!string.IsNullOrWhiteSpace(conveyorCode)
                && loadByConveyor.TryGetValue(conveyorCode, out var current))
            {
                loadByConveyor[conveyorCode] = current + 1;
            }
        }
    }

    private static int? ComputeDistance(
        WmsGridGraph graph,
        IReadOnlyList<DeviceInstance> lifts,
        GridCoord sourceCoord,
        GridCoord conveyorCoord)
    {
        if (sourceCoord.Layer == conveyorCoord.Layer)
            return graph.FindEmptyShuttleDistance(sourceCoord, conveyorCoord);

        if (lifts.Count == 0)
            return null;

        var sourceHoists = graph.GetHoistAccessCoords(sourceCoord.Layer).ToHashSet();
        var conveyorHoists = graph.GetHoistAccessCoords(conveyorCoord.Layer).ToHashSet();
        if (sourceHoists.Count == 0 || conveyorHoists.Count == 0)
            return null;

        int? bestDistance = null;
        foreach (var lift in lifts)
        {
            // 按同一井道 (Row, Column) 在源层与输送线层成对校验 HoistAccess
            var hoistOnSource = new GridCoord(sourceCoord.Layer, lift.Row, lift.Column);
            var hoistOnConveyor = new GridCoord(conveyorCoord.Layer, lift.Row, lift.Column);
            if (!sourceHoists.Contains(hoistOnSource) || !conveyorHoists.Contains(hoistOnConveyor))
                continue;

            var distToHoist = graph.FindEmptyShuttleDistance(sourceCoord, hoistOnSource, allowHoistAccessGoal: true);
            if (distToHoist is null)
                continue;

            var distFromHoist = graph.FindEmptyShuttleDistance(hoistOnConveyor, conveyorCoord);
            if (distFromHoist is null)
                continue;

            var total = distToHoist.Value + distFromHoist.Value;
            if (bestDistance is null || total < bestDistance.Value)
                bestDistance = total;
        }

        return bestDistance;
    }

    private static bool IsBetter(
        int sameLayerRank,
        int load,
        int distance,
        string deviceId,
        DeviceInstance? currentBest,
        int bestSameLayerRank,
        int bestLoad,
        int bestDistance)
    {
        if (currentBest is null)
            return true;
        if (sameLayerRank != bestSameLayerRank)
            return sameLayerRank < bestSameLayerRank;
        if (load != bestLoad)
            return load < bestLoad;
        if (distance != bestDistance)
            return distance < bestDistance;
        return string.Compare(deviceId, currentBest.DeviceId, StringComparison.Ordinal) < 0;
    }
}
