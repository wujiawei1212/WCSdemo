using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class OrchestratorAndBatteryTests
{
    private static (
        WcsGridTopology Topology,
        TestTimeProvider Time,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator,
        BatteryChargeScheduler Battery) CreateContext()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 2), 85));
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        var battery = new BatteryChargeScheduler(store, reservations, planner, hoistScheduler);
        return (topology, time, store, reservations, orchestrator, battery);
    }

    [Fact]
    public void BuildStagesForNewTask_InboundCrossLayer_BuildsConveyorLiftAndShuttleStages()
    {
        var (topology, _, _, _, orchestrator, _) = CreateContext();
        var task = new TransferTask("TSK-IN-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L02", "IN-001");

        var stages = orchestrator.BuildStagesForNewTask(
            topology, task, "SHUTTLE-02", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is ConveyorTransferStage { FromSegment: 1, ToSegment: 6, IsInbound: true });
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 2, TargetLayer: 1 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true, ConveyorId: "CONVEYOR-01" });
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 2, Row: 2, Column: 3 } });
    }

    [Fact]
    public void BuildStagesForNewTask_CrossLayerMove_IncludesHoistTransferStage()
    {
        var (topology, _, _, _, orchestrator, _) = CreateContext();
        var task = new TransferTask("TSK-MV-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C04-L02", "MOV-001");

        var stages = orchestrator.BuildStagesForNewTask(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true, Target: { Layer: 1, Row: 2, Column: 1 } });
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 2, Row: 2, Column: 4 } });
    }

    [Fact]
    public void BuildStagesForRecovery_ShuttleInsideHoistAndLoaded_StartsWithExitHoistThenStore()
    {
        var (topology, _, store, _, orchestrator, _) = CreateContext();
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 70, ChargingState.NotCharging,
            IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));

        var task = new TransferTask("TSK-MV-REC", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C04-L02", "MOV-002");

        var stages = orchestrator.BuildStagesForRecovery(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.IsType<ShuttleExitHoistStage>(stages[0]);
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.DoesNotContain(stages, s => s is ShuttleForkStage { IsFetch: true });
        Assert.IsType<ShuttleForkStage>(stages[^1]);
        var lastFork = (ShuttleForkStage)stages[^1];
        Assert.False(lastFork.IsFetch);
        Assert.Equal(new GridCoord(2, 2, 4), lastFork.Target);
    }

    [Fact]
    public void BatteryChargeScheduler_EnforcesThresholdsAndGeneratesChargeAndLeaveActions()
    {
        var (topology, _, store, _, _, battery) = CreateContext();
        var globalPolicy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> policies = new Dictionary<string, ChargingPolicy>();

        // 15% 低于 LowBatteryThreshold (20%)，不接普通搬运单但会生成自动充电任务
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        var shuttle1 = store.TryGet("SHUTTLE-01")!;
        Assert.False(battery.CanAcceptNewWork(shuttle1, globalPolicy));

        // SHUTTLE-02 停在充电桩且已充满
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 3, 2), 90, ChargingState.FullyCharged));

        var actions = battery.EvaluateShuttles(
            topology,
            globalPolicy,
            policies,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>());

        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-01", TargetStationCode: "CHG-L01" });
        Assert.Contains(actions, a => a is CreateLeaveChargerTaskAction { DeviceId: "SHUTTLE-02" });
    }

    [Fact]
    public void BuildStagesForRecovery_OutboundOnLayer2WhenEmptyShuttleOnLayer1_Succeeds()
    {
        var (topology, _, store, _, orchestrator, _) = CreateContext();
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(2, 1, 1), 85, ChargingState.NotCharging,
            IsLoaded: false, InHoist: false));

        var task = new TransferTask("TSK-OUT-REC", TransferTaskType.Outbound, 50, "R2-C01-L02", "CONVEYOR-01", "OUT-001");

        var stages = orchestrator.BuildStagesForRecovery(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true, Target: { Layer: 2, Row: 2, Column: 1 } });
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 2, TargetLayer: 1 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 1, Row: 3, Column: 1 }, ConveyorId: "CONVEYOR-01" });
        Assert.DoesNotContain(stages, s => s is LiftMoveStage);
        var lastStage = Assert.IsType<ConveyorTransferStage>(stages[^1]);
        Assert.False(lastStage.IsInbound);
    }

    [Fact]
    public void CanAcceptNewWork_ReturnsFalseWhenChargingEvenIfBatteryLevelIsNull()
    {
        var (_, _, store, _, _, battery) = CreateContext();
        var policy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), BatteryLevel: null, ChargingState: ChargingState.Charging));

        var shuttle = store.TryGet("SHUTTLE-01")!;

        Assert.Null(shuttle.BatteryLevel);
        Assert.False(battery.CanAcceptNewWork(shuttle, policy));
    }

    [Fact]
    public void BuildStagesForRecovery_OutboundUnloaded_SelectsHoistUsingLoadedPath()
    {
        var (topology, _, store, reservations, orchestrator, _) = CreateContext();
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(2, 3, 2), 85, ChargingState: ChargingState.NotCharging,
            IsLoaded: false, InHoist: false));

        // 占用 2 层充电桩 (2,1,3) 并堵塞 R2-C04-L02 (2,2,4)，使 2 层到 LIFT-02 (2,1,4) 仅空车能穿行、载货不可达
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-02", null, new GridCoord(2, 1, 3), out _));
        var blockedCargo = new HashSet<GridCoord> { new(2, 2, 4) };
        var task = new TransferTask("TSK-OUT-REC-LD", TransferTaskType.Outbound, 50, "R2-C03-L02", "CONVEYOR-01", "OUT-002");

        var stages = orchestrator.BuildStagesForRecovery(
            topology, task, "SHUTTLE-01", blockedCargo);

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is HoistTransferStage { HoistId: "LIFT-01", SourceLayer: 2, TargetLayer: 1 });
        Assert.DoesNotContain(stages, s => s is HoistTransferStage { HoistId: "LIFT-02" });
    }
}
