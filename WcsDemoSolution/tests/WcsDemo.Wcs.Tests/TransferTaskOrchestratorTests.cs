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
}
