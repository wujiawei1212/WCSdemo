using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class TransferTaskOrchestratorTests
{
    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator) CreateSingleLayerNoLiftContext()
    {
        var warehouse = new Warehouse("单层无提升机测试仓", 3, 4, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>
        {
            new(1, 1, 1, 1, GridCellKind.Aisle, GridDirection.East | GridDirection.South),
            new(1, 1, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 1, 4, GridCellKind.Buffer, GridDirection.South | GridDirection.West),

            new(1, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(1, 1, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West),
            new(1, 1, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West),

            new(1, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(1, 1, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 3, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West),
            new(1, 1, 3, 4, GridCellKind.Conveyor, GridDirection.North | GridDirection.West),
        };

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 90),
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new(1, "CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 4, 1),
        };
        var stations = new List<ChargingStation> { new(1, "CHG-L01", 1, 1, 3) };
        var buffers = new List<BufferPosition> { new(1, "BUF-R1C4-L01", 1, 1, 4, 1) };

        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 90));
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-02", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 4, 1)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        return (topology, store, reservations, orchestrator);
    }

    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator) CreateMultiLayerContext()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 2), 85));
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        return (topology, store, reservations, orchestrator);
    }

    [Fact]
    public void BuildStagesForNewTask_InboundSameLayerWithoutLift_UsesConveyorOnlyNoHoist()
    {
        var (topology, _, _, orchestrator) = CreateSingleLayerNoLiftContext();
        var task = new TransferTask("TSK-IN-L1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L01", "IN-L1");

        var stages = orchestrator.BuildStagesForNewTask(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);
        Assert.DoesNotContain(stages, s => s is HoistTransferStage);

        var convStage = Assert.IsType<ConveyorTransferStage>(stages[0]);
        Assert.Equal("CONVEYOR-01", convStage.ConveyorId);
        Assert.True(convStage.IsInbound);
        Assert.Equal(new GridCoord(1, 3, 1), convStage.VisualCoord);

        var toConv = Assert.IsType<ShuttleMoveStage>(stages[1]);
        Assert.False(toConv.IsLoaded);
        Assert.Equal(new GridCoord(1, 3, 1), toConv.Target);

        var fetch = Assert.IsType<ShuttleForkStage>(stages[2]);
        Assert.True(fetch.IsFetch);
        Assert.Equal(new GridCoord(1, 3, 1), fetch.Target);
        Assert.Equal("CONVEYOR-01", fetch.ConveyorId);

        var toTarget = Assert.IsType<ShuttleMoveStage>(stages[3]);
        Assert.True(toTarget.IsLoaded);
        Assert.Equal(new GridCoord(1, 2, 3), toTarget.Target);

        var storeStage = Assert.IsType<ShuttleForkStage>(stages[4]);
        Assert.False(storeStage.IsFetch);
        Assert.Equal(new GridCoord(1, 2, 3), storeStage.Target);
        Assert.Null(storeStage.ConveyorId);
    }

    [Fact]
    public void BuildStagesForNewTask_InboundCrossLayer_FetchesAtLayer1ConveyorThenRidesHoist()
    {
        var (topology, _, _, orchestrator) = CreateMultiLayerContext();
        var task = new TransferTask("TSK-IN-CL", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L02", "IN-CL");

        var stages = orchestrator.BuildStagesForNewTask(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);
        Assert.IsType<ConveyorTransferStage>(stages[0]);

        var fetchIndex = stages.ToList().FindIndex(s => s is ShuttleForkStage { IsFetch: true, ConveyorId: "CONVEYOR-01" });
        var hoistIndex = stages.ToList().FindIndex(s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        var storeIndex = stages.ToList().FindIndex(s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 2, Row: 2, Column: 3 } });

        Assert.True(fetchIndex > 0);
        Assert.True(hoistIndex > fetchIndex);
        Assert.True(storeIndex > hoistIndex);
    }

    [Fact]
    public void BuildStagesForNewTask_OutboundSameLayerWithoutLift_StoresAtConveyorThenTransfersOut()
    {
        var (topology, _, _, orchestrator) = CreateSingleLayerNoLiftContext();
        var task = new TransferTask("TSK-OUT-L1", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-02", "OUT-L1");

        var stages = orchestrator.BuildStagesForNewTask(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);
        Assert.DoesNotContain(stages, s => s is HoistTransferStage);

        var fetch = Assert.Single(stages.OfType<ShuttleForkStage>(), f => f.IsFetch);
        Assert.Equal(new GridCoord(1, 2, 2), fetch.Target);
        Assert.Null(fetch.ConveyorId);

        var store = Assert.Single(stages.OfType<ShuttleForkStage>(), f => !f.IsFetch);
        Assert.Equal(new GridCoord(1, 3, 4), store.Target);
        Assert.Equal("CONVEYOR-02", store.ConveyorId);

        var conv = Assert.IsType<ConveyorTransferStage>(stages[^1]);
        Assert.Equal("CONVEYOR-02", conv.ConveyorId);
        Assert.False(conv.IsInbound);
        Assert.Equal(new GridCoord(1, 3, 4), conv.VisualCoord);
    }

    [Fact]
    public void BuildStagesForNewTask_OutboundCrossLayer_RidesHoistToLayer1ConveyorThenStores()
    {
        var (topology, _, _, orchestrator) = CreateMultiLayerContext();
        var task = new TransferTask("TSK-OUT-CL", TransferTaskType.Outbound, 50, "R2-C03-L02", "CONVEYOR-01", "OUT-CL");

        var stages = orchestrator.BuildStagesForNewTask(topology, task, "SHUTTLE-02", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);

        var list = stages.ToList();
        var fetchIdx = list.FindIndex(s => s is ShuttleForkStage { IsFetch: true, Target: { Layer: 2, Row: 2, Column: 3 } });
        var hoistIdx = list.FindIndex(s => s is HoistTransferStage { SourceLayer: 2, TargetLayer: 1 });
        var storeIdx = list.FindIndex(s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 1, Row: 3, Column: 1 }, ConveyorId: "CONVEYOR-01" });
        var convIdx = list.FindIndex(s => s is ConveyorTransferStage { ConveyorId: "CONVEYOR-01", IsInbound: false });

        Assert.True(fetchIdx >= 0);
        Assert.True(hoistIdx > fetchIdx);
        Assert.True(storeIdx > hoistIdx);
        Assert.Equal(list.Count - 1, convIdx);
    }

    [Fact]
    public void SelectShuttleForTask_Inbound_PrefersLayer1ShuttleNearConveyorAndWorksWithoutLift()
    {
        var (topology, _, _, orchestrator) = CreateMultiLayerContext();
        var task = new TransferTask("TSK-SEL-IN", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L02", "IN-SEL");

        // SHUTTLE-01 在 1 层 (2,1) 紧邻 CONVEYOR-01 (3,1)；SHUTTLE-02 在 2 层 (2,3) 紧邻目标库位
        // 入库选车锚点必须为 1 层输送线，故优先选 SHUTTLE-01
        var selected = orchestrator.SelectShuttleForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string>(),
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: new ChargingPolicy(),
            perDevicePolicies: new Dictionary<string, ChargingPolicy>(),
            canAcceptWork: (_, _) => true);

        Assert.Equal("SHUTTLE-01", selected);

        // 单层无提升机拓扑也能正常选车
        var (singleTopology, _, _, singleOrchestrator) = CreateSingleLayerNoLiftContext();
        var singleTask = new TransferTask("TSK-SEL-L1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C02-L01", "IN-L1");
        var singleSelected = singleOrchestrator.SelectShuttleForTask(
            singleTopology,
            singleTask,
            busyShuttleIds: new HashSet<string>(),
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: new ChargingPolicy(),
            perDevicePolicies: new Dictionary<string, ChargingPolicy>(),
            canAcceptWork: (_, _) => true);

        Assert.Equal("SHUTTLE-01", singleSelected);
    }

    [Fact]
    public void BuildStagesForRecovery_InboundUnloadedWhenConveyorLoaded_SkipsConveyorTransfer()
    {
        var (topology, store, _, orchestrator) = CreateSingleLayerNoLiftContext();
        store.ApplyStatusReport(new DeviceStatus(
            "CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));

        var task = new TransferTask("TSK-REC-IN", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C02-L01", "IN-REC");
        var stages = orchestrator.BuildStagesForRecovery(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.DoesNotContain(stages, s => s is ConveyorTransferStage);
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true, ConveyorId: "CONVEYOR-01", Target: { Layer: 1, Row: 3, Column: 1 } });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 1, Row: 2, Column: 2 } });
    }

    [Fact]
    public void BuildStagesForRecovery_OutboundUnloadedWithCompletedStoreAndLoadedConveyor_RunsOnlyOutboundConveyor()
    {
        var (topology, store, _, orchestrator) = CreateSingleLayerNoLiftContext();
        store.ApplyStatusReport(new DeviceStatus(
            "CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));

        var task = new TransferTask("TSK-REC-OUT", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-REC");
        var storeStep = new TaskStep(1, "SHUTTLE-01", DeviceCommands.Store, "{}", 2, "Cell(1,3,1)", 3, 1, 1, 3, 1, 1);
        storeStep.Dispatch();
        storeStep.Accept();
        storeStep.Start();
        storeStep.Complete();

        var stages = orchestrator.BuildStagesForRecovery(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>(), [storeStep]);

        Assert.NotNull(stages);
        var only = Assert.Single(stages);
        var conv = Assert.IsType<ConveyorTransferStage>(only);
        Assert.Equal("CONVEYOR-01", conv.ConveyorId);
        Assert.False(conv.IsInbound);
    }

    [Fact]
    public void BuildStagesForRecovery_MultiInboundWithLoadedConveyor_OnlyTaskWithPriorTransferSkipsConveyorStage()
    {
        var (topology, store, reservations, orchestrator) = CreateSingleLayerNoLiftContext();
        store.ApplyStatusReport(new DeviceStatus(
            "CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));

        var t1 = new TransferTask("TSK-IN-T1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C01-L01", "IN-T1");
        var t2 = new TransferTask("TSK-IN-T2", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C02-L01", "IN-T2");

        // T2 无历史输送步骤：尽管 CONVEYOR-01 已有货（属于 T1），不得跳过 ConveyorTransferStage
        var t2Stages = orchestrator.BuildStagesForRecovery(topology, t2, "SHUTTLE-01", new HashSet<GridCoord>(), []);
        Assert.NotNull(t2Stages);
        Assert.IsType<ConveyorTransferStage>(t2Stages[0]);

        // T1 已有已完成的 Transfer 步骤：允许跳过 ConveyorTransferStage 直接去取货
        var completedTransfer = new TaskStep(1, "CONVEYOR-01", DeviceCommands.Transfer, "{}", 0, "ConveyorPort(CONVEYOR-01)", 3, 1, 1, 3, 1, 1);
        completedTransfer.Dispatch();
        completedTransfer.Accept();
        completedTransfer.Start();
        completedTransfer.Complete();
        var t1Stages = orchestrator.BuildStagesForRecovery(topology, t1, "SHUTTLE-01", new HashSet<GridCoord>(), [completedTransfer]);
        Assert.NotNull(t1Stages);
        Assert.DoesNotContain(t1Stages, s => s is ConveyorTransferStage);

        // T1 若因 WCS_RESTART 中断了 Transfer 步骤且输送线已实报有货：同样允许跳过
        var restartedTransfer = new TaskStep(1, "CONVEYOR-01", DeviceCommands.Transfer, "{}", 0, "ConveyorPort(CONVEYOR-01)", 3, 1, 1, 3, 1, 1);
        restartedTransfer.Dispatch();
        restartedTransfer.Fail("WCS_RESTART");
        var t1RestartedStages = orchestrator.BuildStagesForRecovery(topology, t1, "SHUTTLE-01", new HashSet<GridCoord>(), [restartedTransfer]);
        Assert.NotNull(t1RestartedStages);
        Assert.DoesNotContain(t1RestartedStages, s => s is ConveyorTransferStage);

        // 若 ConveyorPort 已被其他任务占用，即使有历史步骤也不得跳过
        Assert.True(reservations.TryAcquireConveyorPort("CONVEYOR-01", "CONVEYOR-01", taskId: 999, out _));
        var blockedStages = orchestrator.BuildStagesForRecovery(topology, t1, "SHUTTLE-01", new HashSet<GridCoord>(), [completedTransfer]);
        Assert.NotNull(blockedStages);
        Assert.IsType<ConveyorTransferStage>(blockedStages[0]);
    }

    [Fact]
    public void ResolveConveyorId_UnknownOrBlankCode_ReturnsNullWithoutFallbackToFirstConveyor()
    {
        var (topology, _, _, orchestrator) = CreateSingleLayerNoLiftContext();

        // 未知入库输送线编码不得静默回退到 CONVEYOR-01
        var unknownInbound = new TransferTask("TSK-IN-UNK", TransferTaskType.Inbound, 50, "CONVEYOR-UNKNOWN", "R2-C02-L01", "IN-UNK");
        Assert.Null(orchestrator.BuildStagesForNewTask(topology, unknownInbound, "SHUTTLE-01", new HashSet<GridCoord>()));
        Assert.Null(orchestrator.BuildStagesForRecovery(topology, unknownInbound, "SHUTTLE-01", new HashSet<GridCoord>()));
        Assert.Null(orchestrator.SelectShuttleForTask(
            topology,
            unknownInbound,
            busyShuttleIds: new HashSet<string>(),
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: new ChargingPolicy(),
            perDevicePolicies: new Dictionary<string, ChargingPolicy>(),
            canAcceptWork: (_, _) => true));

        // 未知出库输送线编码同样必须返回 null
        var unknownOutbound = new TransferTask("TSK-OUT-UNK", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-UNKNOWN", "OUT-UNK");
        Assert.Null(orchestrator.BuildStagesForNewTask(topology, unknownOutbound, "SHUTTLE-01", new HashSet<GridCoord>()));
        Assert.Null(orchestrator.BuildStagesForRecovery(topology, unknownOutbound, "SHUTTLE-01", new HashSet<GridCoord>()));

        // 带空白与大小写差异的合法编码应规范匹配到对应输送线（CONVEYOR-02）
        var trimmedInbound = new TransferTask("TSK-IN-TRIM", TransferTaskType.Inbound, 50, "  conveyor-02  ", "R2-C03-L01", "IN-TRIM");
        var stages = orchestrator.BuildStagesForNewTask(topology, trimmedInbound, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(stages);
        var convStage = Assert.IsType<ConveyorTransferStage>(stages[0]);
        Assert.Equal("CONVEYOR-02", convStage.ConveyorId);
    }

    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator,
        BatteryChargeScheduler BatteryScheduler) CreateThreeTierSelectionContext()
    {
        // 1 层 3 排 6 列，3 台穿梭车，2 个充电桩（CHG-L1-A 在 (1,1,2)，CHG-L1-B 在 (1,1,4)），1 个输送线（CONVEYOR-01 在 (1,3,1)）
        var warehouse = new Warehouse("三级选车测试仓", 3, 6, 1);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>();

        for (var col = 1; col <= 6; col++)
        {
            var conn1 = GridDirection.South;
            if (col > 1) conn1 |= GridDirection.West;
            if (col < 6) conn1 |= GridDirection.East;
            var kind1 = col switch
            {
                2 => GridCellKind.ChargingStation,
                4 => GridCellKind.ChargingStation,
                6 => GridCellKind.Buffer,
                _ => GridCellKind.Aisle,
            };
            cells.Add(new GridCell(1, 1, 1, col, kind1, conn1));

            var conn2 = GridDirection.North | GridDirection.South;
            if (col > 1) conn2 |= GridDirection.West;
            if (col < 6) conn2 |= GridDirection.East;
            cells.Add(new GridCell(1, 1, 2, col, GridCellKind.Location, conn2));

            var conn3 = GridDirection.North;
            if (col > 1) conn3 |= GridDirection.West;
            if (col < 6) conn3 |= GridDirection.East;
            var kind3 = col == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle;
            cells.Add(new GridCell(1, 1, 3, col, kind3, conn3));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 6, 1, 80),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 2, 1, 60),
            new(1, "SHUTTLE-03", DeviceKind.Shuttle, 5103, 1, 4, 1, 60),
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
        };
        var stations = new List<ChargingStation>
        {
            new(1, "CHG-L1-A", 1, 1, 2),
            new(1, "CHG-L1-B", 1, 1, 4),
        };
        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-R1C6-L01", 1, 1, 6, 1),
        };

        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        var batteryScheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);
        return (topology, store, reservations, orchestrator, batteryScheduler);
    }

    private static (
        WcsGridTopology Topology,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator,
        BatteryChargeScheduler BatteryScheduler) CreateSingleHoistTwoLayerContext()
    {
        // 2 层 3 排 4 列，仅 1 台提升机 LIFT-01 位于 (1,1)
        var warehouse = new Warehouse("单提升机双层测试仓", 3, 4, 2);
        var version = new LayoutVersion(1, 1, "{}");
        var cells = new List<GridCell>();
        var stations = new List<ChargingStation>();
        var buffers = new List<BufferPosition>();

        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(1, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 4, GridCellKind.Buffer, GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(1, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 3, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

            stations.Add(new ChargingStation(1, $"CHG-L0{layer}", layer, 1, 3));
            buffers.Add(new BufferPosition(1, $"BUF-L0{layer}", layer, 1, 4, 1));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 60),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 3, 4, 1, 60),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
        };

        var topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        var batteryScheduler = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);
        return (topology, store, reservations, orchestrator, batteryScheduler);
    }

    [Fact]
    public void SelectShuttleCandidateForTask_PrefersIdleOverIdleChargeEnRouteOverInterruptibleCharging()
    {
        var (topology, store, reservations, orchestrator, batteryScheduler) = CreateThreeTierSelectionContext();
        var policy = new ChargingPolicy(
            lowBatteryThreshold: 20,
            criticalBatteryThreshold: 10,
            targetChargeLevel: 90,
            chargeInterruptibleThreshold: 50,
            idleChargeTriggerThreshold: 70,
            idleChargeDelayMinutes: 10);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();
        var task = new TransferTask("TSK-TIER", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L01", "IN-TIER");

        // 场景 A：远处纯空闲 SHUTTLE-01 (2,6) vs 近处闲时赴桩 SHUTTLE-02 (3,3) vs 最近充电 60% SHUTTLE-03 (1,2)
        // -> 必须优先选纯空闲 SHUTTLE-01（Tier == Idle）
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 6, 1), 80));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(3, 3, 1), 60));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 2, 1), 60, ChargingState.Charging));
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 2), out _));

        var resultA = orchestrator.SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-02" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility,
            preemptableIdleChargeTasksByShuttle: new Dictionary<string, long> { ["SHUTTLE-02"] = 101 });

        Assert.NotNull(resultA);
        Assert.Equal("SHUTTLE-01", resultA.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.Idle, resultA.Tier);
        Assert.Null(resultA.PreemptTaskId);

        // 场景 B：SHUTTLE-01 忙碌 + SHUTTLE-02 闲时赴桩（60%，taskId=101）+ SHUTTLE-03 充电 60%
        // -> 优先选闲时赴桩 SHUTTLE-02（Tier == IdleChargeEnRoute, PreemptTaskId == 101）
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(2, 6, 1), 80));
        var resultB = orchestrator.SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01", "SHUTTLE-02" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility,
            preemptableIdleChargeTasksByShuttle: new Dictionary<string, long> { ["SHUTTLE-02"] = 101 });

        Assert.NotNull(resultB);
        Assert.Equal("SHUTTLE-02", resultB.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.IdleChargeEnRoute, resultB.Tier);
        Assert.Equal(101L, resultB.PreemptTaskId);

        // 场景 C：SHUTTLE-01 忙碌 + SHUTTLE-02 充电 45% + SHUTTLE-03 充电 55%（两者均持有各自充电桩锁）
        // -> 排除 <= 50% 的 SHUTTLE-02，选中 SHUTTLE-03（Tier == InterruptibleCharging）
        reservations.ClearAll();
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(2, 6, 1), 80));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 2, 1), 45, ChargingState.Charging));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 4, 1), 55, ChargingState.Charging));
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-02", null, new GridCoord(1, 1, 2), out _));
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-03", null, new GridCoord(1, 1, 4), out _));

        var resultC = orchestrator.SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility);

        Assert.NotNull(resultC);
        Assert.Equal("SHUTTLE-03", resultC.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.InterruptibleCharging, resultC.Tier);
        Assert.Null(resultC.PreemptTaskId);

        // 场景 D：仅剩充电 50.0% 的车（其余忙碌）-> 严格大于 50% 才可中断，故返回 null
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Charging, new Position(1, 4, 1), 50.0, ChargingState.Charging));
        var resultD = orchestrator.SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility);

        Assert.Null(resultD);
    }

    [Fact]
    public void SelectShuttleCandidateForTask_IdleChargeEnRouteShuttleDroppedBelowLowBattery_NotSelected()
    {
        var (topology, store, _, orchestrator, batteryScheduler) = CreateThreeTierSelectionContext();
        var policy = new ChargingPolicy(
            lowBatteryThreshold: 20,
            criticalBatteryThreshold: 10,
            targetChargeLevel: 90,
            chargeInterruptibleThreshold: 50,
            idleChargeTriggerThreshold: 70,
            idleChargeDelayMinutes: 10);
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();
        var task = new TransferTask("TSK-LOW-T1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L01", "IN-LOW");

        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(2, 6, 1), 80));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(3, 2, 1), 19.5));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-03", DeviceType.Shuttle, DeviceState.Fault, new Position(1, 4, 1), 80));

        var result = orchestrator.SelectShuttleCandidateForTask(
            topology,
            task,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01", "SHUTTLE-02" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility,
            preemptableIdleChargeTasksByShuttle: new Dictionary<string, long> { ["SHUTTLE-02"] = 202 });

        Assert.Null(result);
    }

    [Fact]
    public void SelectShuttleCandidateForTask_SingleHoistDeferredIdleChargeInHoist_StillSelectedAsTier1()
    {
        var (topology, store, _, orchestrator, batteryScheduler) = CreateSingleHoistTwoLayerContext();
        var policy = new ChargingPolicy();
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();
        var crossLayerTask = new TransferTask("TSK-HOIST-T1", TransferTaskType.Move, 50, "R2-C03-L02", "R2-C04-L02", "MV-HOIST");

        // 1. 同级内若存在未进入提升机的闲时赴桩车 SHUTTLE-02，即便更远也优先于已入梯且延后的 SHUTTLE-01
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Busy, new Position(1, 1, 1), IsLoaded: true));
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(1, 1, 1), 60,
            ChargingState.NotCharging, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(3, 4, 1), 60,
            ChargingState.NotCharging, IsLoaded: false, InHoist: false));

        var preferNonDeferred = orchestrator.SelectShuttleCandidateForTask(
            topology,
            crossLayerTask,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01", "SHUTTLE-02" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility,
            preemptableIdleChargeTasksByShuttle: new Dictionary<string, long>
            {
                ["SHUTTLE-01"] = 301,
                ["SHUTTLE-02"] = 302,
            },
            preferredDeferredIdleChargeShuttles: new HashSet<string> { "SHUTTLE-01" });

        Assert.NotNull(preferNonDeferred);
        Assert.Equal("SHUTTLE-02", preferNonDeferred.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.IdleChargeEnRoute, preferNonDeferred.Tier);
        Assert.Equal(302L, preferNonDeferred.PreemptTaskId);

        // 2. 仅剩单提升机正在载本车跨层（LIFT-01 暂不可被 SelectBestHoist 选出）且无其他可用车时，
        //    InHoist == true 仍回退为 10_000 + batteryBonus，命中 Tier 1 以触发抢占等待出梯
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Offline, new Position(1, 1, 1), IsLoaded: true));
        var fallbackInHoist = orchestrator.SelectShuttleCandidateForTask(
            topology,
            crossLayerTask,
            busyShuttleIds: new HashSet<string> { "SHUTTLE-01", "SHUTTLE-02" },
            blockedCargoCells: new HashSet<GridCoord>(),
            globalPolicy: policy,
            perDevicePolicies: perDevice,
            evaluateWorkEligibility: batteryScheduler.EvaluateWorkEligibility,
            preemptableIdleChargeTasksByShuttle: new Dictionary<string, long>
            {
                ["SHUTTLE-01"] = 301,
            },
            preferredDeferredIdleChargeShuttles: new HashSet<string> { "SHUTTLE-01" });

        Assert.NotNull(fallbackInHoist);
        Assert.Equal("SHUTTLE-01", fallbackInHoist.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.IdleChargeEnRoute, fallbackInHoist.Tier);
        Assert.Equal(301L, fallbackInHoist.PreemptTaskId);
    }

    [Fact]
    public void BuildStagesForNewTask_AndRecovery_SupportsIdleCharge()
    {
        var (topology, store, _, orchestrator) = CreateMultiLayerContext();
        var policy = new ChargingPolicy();
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        // 同层闲时充电任务：SHUTTLE-01 在 1 层 (2,1) -> 1 层充电桩 CHG-L01 (1,3)
        var sameLayerIdleCharge = new TransferTask(
            "TSK-ICHG-L1", TransferTaskType.IdleCharge, BatteryChargeScheduler.IdleChargeTaskPriority,
            "R2-C01-L01", "CHG-L01", orderNo: "SHUTTLE-01");

        var selected = orchestrator.SelectShuttleCandidateForTask(
            topology, sameLayerIdleCharge, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady);
        Assert.NotNull(selected);
        Assert.Equal("SHUTTLE-01", selected.ShuttleId);
        Assert.Equal(ShuttleSelectionTier.Idle, selected.Tier);

        var newStages = orchestrator.BuildStagesForNewTask(
            topology, sameLayerIdleCharge, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(newStages);
        var moveStage = Assert.IsType<ShuttleMoveStage>(Assert.Single(newStages));
        Assert.Equal("SHUTTLE-01", moveStage.ShuttleId);
        Assert.Equal(new GridCoord(1, 1, 3), moveStage.Target);
        Assert.False(moveStage.IsLoaded);

        // 重启恢复：SHUTTLE-01 正在轿厢内执行跨层闲时充电前往 2 层 CHG-L02
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 62, ChargingState.NotCharging,
            IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        var crossLayerIdleCharge = new TransferTask(
            "TSK-ICHG-CL", TransferTaskType.IdleCharge, BatteryChargeScheduler.IdleChargeTaskPriority,
            "R2-C01-L01", "CHG-L02", orderNo: "SHUTTLE-01");

        var recoveryStages = orchestrator.BuildStagesForRecovery(
            topology, crossLayerIdleCharge, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(recoveryStages);
        Assert.IsType<ShuttleExitHoistStage>(recoveryStages[0]);
        Assert.Contains(recoveryStages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2, IsLoaded: false });
        var finalMove = Assert.IsType<ShuttleMoveStage>(recoveryStages[^1]);
        Assert.Equal(new GridCoord(2, 1, 3), finalMove.Target);
        Assert.False(finalMove.IsLoaded);
    }

    [Fact]
    public void SelectShuttleCandidateForTask_LeaveConveyorAndYield_SelectsOnlyTargetIdleUnloadedShuttle()
    {
        var (topology, store, _, orchestrator) = CreateMultiLayerContext();
        var policy = new ChargingPolicy();
        IReadOnlyDictionary<string, ChargingPolicy> perDevice = new Dictionary<string, ChargingPolicy>();

        var leaveConveyorTask = new TransferTask(
            "TSK-LVC-01", TransferTaskType.LeaveConveyor, 88,
            "CONVEYOR-01", "R3-C02-L01", orderNo: "SHUTTLE-01");
        var yieldTask = new TransferTask(
            "TSK-YLD-01", TransferTaskType.Yield, 60,
            "R2-C01-L01", "R3-C02-L01", orderNo: "SHUTTLE-01");

        // 1. 目标车在线、已上报、空闲、空载、非轿厢内 -> 命中 SHUTTLE-01（不会选其他车）
        foreach (var task in new[] { leaveConveyorTask, yieldTask })
        {
            var selected = orchestrator.SelectShuttleCandidateForTask(
                topology, task, new HashSet<string>(), new HashSet<GridCoord>(),
                policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady);
            Assert.NotNull(selected);
            Assert.Equal("SHUTTLE-01", selected.ShuttleId);
            Assert.Equal(ShuttleSelectionTier.Idle, selected.Tier);
        }

        // 2. 目标车载货 -> 返回 null
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(2, 1, 1), 85, IsLoaded: true));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, leaveConveyorTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, yieldTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));

        // 3. 目标车充电中 -> 返回 null
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), 85, ChargingState.Charging, IsLoaded: false));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, leaveConveyorTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, yieldTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));

        // 4. 目标车处于繁忙或已在 busyShuttleIds -> 返回 null
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy,
            new Position(2, 1, 1), 85, IsLoaded: false));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, leaveConveyorTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));

        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(2, 1, 1), 85, IsLoaded: false));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, yieldTask, new HashSet<string> { "SHUTTLE-01" }, new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));

        // 5. 目标车在轿厢内 -> 返回 null
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 85, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, leaveConveyorTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));
        Assert.Null(orchestrator.SelectShuttleCandidateForTask(
            topology, yieldTask, new HashSet<string>(), new HashSet<GridCoord>(),
            policy, perDevice, (_, _) => ShuttleWorkEligibility.IdleReady));
    }

    [Fact]
    public void BuildStagesForNewTask_LeaveConveyor_BuildsSameLayerEmptyMoveStage()
    {
        var (topology, store, _, orchestrator) = CreateSingleLayerNoLiftContext();
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 90));

        var task = new TransferTask(
            "TSK-LVC-SAME", TransferTaskType.LeaveConveyor, 88,
            "CONVEYOR-01", "R3-C02-L01", orderNo: "SHUTTLE-01");

        var stages = orchestrator.BuildStagesForNewTask(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(stages);
        var moveStage = Assert.IsType<ShuttleMoveStage>(Assert.Single(stages));
        Assert.Equal("SHUTTLE-01", moveStage.ShuttleId);
        Assert.Equal(new GridCoord(1, 3, 2), moveStage.Target);
        Assert.False(moveStage.IsLoaded);

        var recoveryStages = orchestrator.BuildStagesForRecovery(topology, task, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(recoveryStages);
        var recoveryMove = Assert.IsType<ShuttleMoveStage>(Assert.Single(recoveryStages));
        Assert.Equal("SHUTTLE-01", recoveryMove.ShuttleId);
        Assert.Equal(new GridCoord(1, 3, 2), recoveryMove.Target);
        Assert.False(recoveryMove.IsLoaded);
    }

    [Fact]
    public void BuildStagesForNewTask_Yield_RejectsCrossLayerTargetAndBuildsSameLayerMoveStage()
    {
        var (topology, _, _, orchestrator) = CreateMultiLayerContext();

        // 同层非井道目标 -> 生成空载移动阶段
        var sameLayerYield = new TransferTask(
            "TSK-YLD-L1", TransferTaskType.Yield, 60,
            "R2-C01-L01", "R3-C02-L01", orderNo: "SHUTTLE-01");
        var stages = orchestrator.BuildStagesForNewTask(topology, sameLayerYield, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(stages);
        var moveStage = Assert.IsType<ShuttleMoveStage>(Assert.Single(stages));
        Assert.Equal("SHUTTLE-01", moveStage.ShuttleId);
        Assert.Equal(new GridCoord(1, 3, 2), moveStage.Target);
        Assert.False(moveStage.IsLoaded);

        var recoveryStages = orchestrator.BuildStagesForRecovery(topology, sameLayerYield, "SHUTTLE-01", new HashSet<GridCoord>());
        Assert.NotNull(recoveryStages);
        var recoveryMove = Assert.IsType<ShuttleMoveStage>(Assert.Single(recoveryStages));
        Assert.Equal(new GridCoord(1, 3, 2), recoveryMove.Target);
        Assert.False(recoveryMove.IsLoaded);

        // 跨层目标 -> 返回 null（严禁让道任务乘提升机）
        var crossLayerYield = new TransferTask(
            "TSK-YLD-CL", TransferTaskType.Yield, 60,
            "R2-C01-L01", "R2-C03-L02", orderNo: "SHUTTLE-01");
        Assert.Null(orchestrator.BuildStagesForNewTask(topology, crossLayerYield, "SHUTTLE-01", new HashSet<GridCoord>()));
        Assert.Null(orchestrator.BuildStagesForRecovery(topology, crossLayerYield, "SHUTTLE-01", new HashSet<GridCoord>()));

        // 同层井道接驳格目标 -> 返回 null（严禁让道停靠提升机井道格）
        var hoistAccessYield = new TransferTask(
            "TSK-YLD-HOIST", TransferTaskType.Yield, 60,
            "R2-C01-L01", "R1-C01-L01", orderNo: "SHUTTLE-01");
        Assert.Null(orchestrator.BuildStagesForNewTask(topology, hoistAccessYield, "SHUTTLE-01", new HashSet<GridCoord>()));
        Assert.Null(orchestrator.BuildStagesForRecovery(topology, hoistAccessYield, "SHUTTLE-01", new HashSet<GridCoord>()));
    }
}
