using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class DeviceResetAndConveyorOverrideTests
{
    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    private static (SimulationWorld World, ShuttleSimulator Shuttle, LiftSimulator Lift, ConveyorSimulator Conveyor) CreateWorld(
        FaultInjector? shuttleFaults = null,
        FaultInjector? liftFaults = null,
        FaultInjector? conveyorFaults = null,
        double initialBattery = 88)
    {
        var gridSpec = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [GridDirection.East, GridDirection.West],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(1, 2, 2, GridCellType.Conveyor, [GridDirection.North, GridDirection.West]),
                new GridCellSpec(2, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(2, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(2, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            ],
        };

        var liftSpec = new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1, Layer: 1);
        var shuttleSpec = new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1, Layer: 1, InitialBattery: initialBattery);
        var conveyorSpec = new DeviceSpec("CONV-IN-01", DeviceType.Conveyor, 5401, Row: 2, Column: 2, Layer: 1);

        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [liftSpec, shuttleSpec, conveyorSpec],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = gridSpec,
        };

        var grid = GridMapBuilder.Build(layout);
        var world = new SimulationWorld(grid);
        var parameters = new SimulationParameters();

        var lift = new LiftSimulator(liftSpec, parameters, liftFaults ?? NoFaults(), world);
        var shuttle = new ShuttleSimulator(shuttleSpec, grid, parameters, shuttleFaults ?? NoFaults(), world);
        var conveyor = new ConveyorSimulator(conveyorSpec, parameters, conveyorFaults ?? NoFaults(), world);

        world.Register(lift);
        world.Register(shuttle);
        world.Register(conveyor);

        return (world, shuttle, lift, conveyor);
    }

    [Fact]
    public void Shuttle_ResetToDefault_RestoresInitialPositionBatteryClearsLoadFaultAndHoistBinding()
    {
        var (world, shuttle, _, _) = CreateWorld(
            shuttleFaults: new FaultInjector(new FaultInjectionOptions { FailOnTaskNumber = 3 }, () => 1.0),
            initialBattery: 85);

        // 1. 移动并取货，改变坐标、电量与载货状态
        Assert.True(shuttle.HandleCommand("step-fetch", "Fetch", JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.True(shuttle.IsLoaded);
        Assert.True(shuttle.BatteryLevel < 85);

        // 2. 进入提升机，建立 SimulationWorld 绑定
        Assert.True(shuttle.HandleCommand("step-enter", "EnterHoist", JsonSerializer.SerializeToElement(new { hoistId = "LIFT-01" })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.True(shuttle.InHoist);
        Assert.Equal("LIFT-01", shuttle.HoistId);
        Assert.Same(shuttle, world.FindLoadedShuttle("LIFT-01"));

        // 3. 第 3 次任务触发故障进入 Fault
        Assert.True(shuttle.HandleCommand("step-exit-fail", "ExitHoist", JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(DeviceState.Fault, shuttle.State);

        // 执行默认复位
        shuttle.ResetToDefault();

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.False(shuttle.IsBusy);
        Assert.Equal(new Position(2, 1, 1), shuttle.CurrentPosition);
        Assert.Equal(85, shuttle.BatteryLevel);
        Assert.False(shuttle.IsLoaded);
        Assert.False(shuttle.InHoist);
        Assert.Null(shuttle.HoistId);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.False(world.IsReserved("LIFT-01"));

        var snapshot = shuttle.Snapshot();
        Assert.Equal(DeviceState.Idle, snapshot.State);
        Assert.Equal(new Position(2, 1, 1), snapshot.Position);
        Assert.Equal(85, snapshot.BatteryLevel);
        Assert.False(snapshot.IsLoaded);
        Assert.False(snapshot.InHoist);
        Assert.Null(snapshot.HoistId);
    }

    [Fact]
    public void Lift_ResetToDefault_RestoresInitialLayerClearsCargoAndDetachesBoundShuttle()
    {
        var (world, shuttle, lift, _) = CreateWorld(
            liftFaults: new FaultInjector(new FaultInjectionOptions { FailOnTaskNumber = 2 }, () => 1.0));

        // 穿梭车进梯并随提升机升至 L2
        Assert.True(shuttle.HandleCommand("step-enter", "EnterHoist", JsonSerializer.SerializeToElement(new { hoistId = "LIFT-01" })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.True(shuttle.InHoist);

        Assert.True(lift.HandleCommand("step-lift-l2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 })).Accepted);
        lift.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(2, lift.CurrentPosition.Layer);
        Assert.Equal(new Position(1, 1, 2), shuttle.CurrentPosition);

        // 提升机挂货并触发故障
        lift.SetCargo(true);
        Assert.True(lift.HandleCommand("step-lift-fail", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 1 })).Accepted);
        lift.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(DeviceState.Fault, lift.State);
        Assert.True(lift.HasCargo);

        // 复位提升机
        lift.ResetToDefault();

        Assert.Equal(DeviceState.Idle, lift.State);
        Assert.False(lift.IsBusy);
        Assert.Equal(new Position(1, 1, 1), lift.CurrentPosition);
        Assert.False(lift.HasCargo);
        Assert.False(lift.Snapshot().IsLoaded);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.False(world.IsReserved("LIFT-01"));

        // 原轿厢内穿梭车被安全解绑并脱离井道格
        Assert.False(shuttle.InHoist);
        Assert.Null(shuttle.HoistId);
        Assert.False(world.Grid.IsHoistAccess(
            shuttle.CurrentPosition.Layer,
            shuttle.CurrentPosition.Row,
            shuttle.CurrentPosition.Column));

        // 下次 Tick 经穿梭车自身事件流产生 DeviceStatusChangedEvent（严格一机一端口隔离）
        var events = shuttle.Tick(TimeSpan.FromMilliseconds(100));
        var statusChanged = Assert.Single(events.OfType<DeviceStatusChangedEvent>());
        Assert.Equal("SHUTTLE-01", statusChanged.Status.DeviceId);
        Assert.False(statusChanged.Status.InHoist);
        Assert.Null(statusChanged.Status.HoistId);
    }

    [Fact]
    public void Conveyor_ResetToDefault_AndSetPlatformState_UpdatesStateAndIsLoaded()
    {
        var (_, _, _, conveyor) = CreateWorld();

        // 入库输送使输送线载货
        Assert.True(conveyor.HandleCommand("step-in", "Transfer", JsonSerializer.SerializeToElement(new { from = 1, to = 2 })).Accepted);
        conveyor.Tick(TimeSpan.FromSeconds(5));
        Assert.True(conveyor.IsLoaded);

        // 启动一次进行中的出库输送使设备处于 Busy，再执行 ResetToDefault
        Assert.True(conveyor.HandleCommand("step-out", "Transfer", JsonSerializer.SerializeToElement(new { from = 2, to = 1 })).Accepted);
        Assert.Equal(DeviceState.Busy, conveyor.State);

        conveyor.ResetToDefault();
        Assert.Equal(DeviceState.Idle, conveyor.State);
        Assert.False(conveyor.IsBusy);
        Assert.False(conveyor.IsLoaded);

        // SetPlatformState(Fault, true) 生效
        conveyor.SetPlatformState(DeviceState.Fault, true);
        Assert.Equal(DeviceState.Fault, conveyor.State);
        Assert.True(conveyor.IsLoaded);
        var faultSnap = conveyor.Snapshot();
        Assert.Equal(DeviceState.Fault, faultSnap.State);
        Assert.True(faultSnap.IsLoaded);

        // SetPlatformState(Idle, false) 生效
        conveyor.SetPlatformState(DeviceState.Idle, false);
        Assert.Equal(DeviceState.Idle, conveyor.State);
        Assert.False(conveyor.IsLoaded);

        // 非法状态 Busy / Charging 抛出异常
        Assert.Throws<ArgumentOutOfRangeException>(() => conveyor.SetPlatformState(DeviceState.Busy, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => conveyor.SetPlatformState(DeviceState.Charging, false));
    }

    [Fact]
    public async Task TcpSession_HandlesResetDeviceAndSetConveyorState_AndPushesStatusReport()
    {
        var (_, shuttle, _, conveyor) = CreateWorld(initialBattery: 90);

        // 先让穿梭车移动耗电并载货
        Assert.True(shuttle.HandleCommand("step-fetch", "Fetch", JsonSerializer.SerializeToElement(new { row = 2, column = 1 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.True(shuttle.IsLoaded);

        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePort(shuttlePort);

        var registry = new DeviceRegistry();
        registry.Replace(new Dictionary<string, DeviceBinding>
        {
            [shuttle.DeviceId] = new(shuttle, shuttlePort),
            [conveyor.DeviceId] = new(conveyor, conveyorPort),
        });

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));

        await server.StartAsync([shuttlePort, conveyorPort]);

        using var shuttleClient = new TcpClient();
        await shuttleClient.ConnectAsync(IPAddress.Loopback, shuttlePort);
        await using var shuttleStream = shuttleClient.GetStream();
        await ReadUntilAsync(shuttleStream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        // 1. 通过 TCP 发送 ResetDevice，立即收到恢复初始状态的 StatusReport
        await SendAsync(shuttleStream, Envelope.Create(
            MessageType.ResetDevice, shuttle.DeviceId, new ResetDevicePayload(), correlationId: "reset-shuttle-1"));

        var shuttleResetReport = await ReadUntilAsync(
            shuttleStream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "reset-shuttle-1");
        var shuttleStatus = shuttleResetReport.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options)!.Status;
        Assert.Equal(DeviceState.Idle, shuttleStatus.State);
        Assert.Equal(90, shuttleStatus.BatteryLevel);
        Assert.False(shuttleStatus.IsLoaded);
        Assert.Equal(new Position(2, 1, 1), shuttleStatus.Position);

        // 2. 向非输送线发送 SetConveyorState 返回 TaskFailed
        await SendAsync(shuttleStream, Envelope.Create(
            MessageType.SetConveyorState, shuttle.DeviceId,
            new SetConveyorStatePayload(DeviceState.Fault, true),
            correlationId: "bad-device-1"));
        var unsupportedFail = await ReadUntilAsync(
            shuttleStream,
            MessageType.TaskFailed,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "bad-device-1");
        Assert.Equal("UNSUPPORTED_DEVICE", unsupportedFail.Payload.GetProperty("errorCode").GetString());

        // 3. 通过 TCP 向输送线发送 SetConveyorState，立即收到最新 StatusReport
        using var conveyorClient = new TcpClient();
        await conveyorClient.ConnectAsync(IPAddress.Loopback, conveyorPort);
        await using var conveyorStream = conveyorClient.GetStream();
        await ReadUntilAsync(conveyorStream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        await SendAsync(conveyorStream, Envelope.Create(
            MessageType.SetConveyorState, conveyor.DeviceId,
            new SetConveyorStatePayload(DeviceState.Fault, true),
            correlationId: "conv-set-1"));

        var conveyorSetReport = await ReadUntilAsync(
            conveyorStream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "conv-set-1");
        var conveyorStatus = conveyorSetReport.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options)!.Status;
        Assert.Equal(DeviceState.Fault, conveyorStatus.State);
        Assert.True(conveyorStatus.IsLoaded);

        // 4. 非法状态返回 TaskFailed
        await SendAsync(conveyorStream, Envelope.Create(
            MessageType.SetConveyorState, conveyor.DeviceId,
            new SetConveyorStatePayload(DeviceState.Busy, false),
            correlationId: "conv-bad-state-1"));
        var invalidStateFail = await ReadUntilAsync(
            conveyorStream,
            MessageType.TaskFailed,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "conv-bad-state-1");
        Assert.Equal("INVALID_STATE", invalidStateFail.Payload.GetProperty("errorCode").GetString());

        // 5. 对输送线发送 ResetDevice，立即恢复 Idle + IsLoaded=false
        await SendAsync(conveyorStream, Envelope.Create(
            MessageType.ResetDevice, conveyor.DeviceId,
            new ResetDevicePayload(),
            correlationId: "conv-reset-1"));
        var conveyorResetReport = await ReadUntilAsync(
            conveyorStream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "conv-reset-1");
        var resetStatus = conveyorResetReport.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options)!.Status;
        Assert.Equal(DeviceState.Idle, resetStatus.State);
        Assert.False(resetStatus.IsLoaded);

        await server.StopAsync();
    }

    [Fact]
    public async Task TcpSession_HandlesStopCharging_ForShuttleAndRejectsNonShuttle()
    {
        var (_, shuttle, _, conveyor) = CreateWorld(initialBattery: 50);

        // 先将穿梭车移动到充电桩 (1, 2) 并进入 Charging 态
        Assert.True(shuttle.HandleCommand("to-charger", "MoveTo", JsonSerializer.SerializeToElement(new { row = 1, column = 2 })).Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(new Position(1, 2, 1), shuttle.CurrentPosition);
        shuttle.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(DeviceState.Charging, shuttle.State);

        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePort(shuttlePort);

        var registry = new DeviceRegistry();
        registry.Replace(new Dictionary<string, DeviceBinding>
        {
            [shuttle.DeviceId] = new(shuttle, shuttlePort),
            [conveyor.DeviceId] = new(conveyor, conveyorPort),
        });

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));

        await server.StartAsync([shuttlePort, conveyorPort]);

        using var shuttleClient = new TcpClient();
        await shuttleClient.ConnectAsync(IPAddress.Loopback, shuttlePort);
        await using var shuttleStream = shuttleClient.GetStream();
        await ReadUntilAsync(shuttleStream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        // 1. 向穿梭车发送 StopCharging：立即收到 Idle + NotCharging 的 StatusReport
        await SendAsync(shuttleStream, Envelope.Create(
            MessageType.StopCharging, shuttle.DeviceId, new StopChargingPayload(), correlationId: "stop-charge-1"));

        var stopReport = await ReadUntilAsync(
            shuttleStream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "stop-charge-1");
        var stoppedStatus = stopReport.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options)!.Status;
        Assert.Equal(DeviceState.Idle, stoppedStatus.State);
        Assert.Equal(ChargingState.NotCharging, stoppedStatus.ChargingState);

        // 后续 Tick 不会恢复充电
        shuttle.Tick(TimeSpan.FromSeconds(5));
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);

        // 2. 向输送线发送 StopCharging：返回 TaskFailed(UNSUPPORTED_DEVICE)
        using var conveyorClient = new TcpClient();
        await conveyorClient.ConnectAsync(IPAddress.Loopback, conveyorPort);
        await using var conveyorStream = conveyorClient.GetStream();
        await ReadUntilAsync(conveyorStream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        await SendAsync(conveyorStream, Envelope.Create(
            MessageType.StopCharging, conveyor.DeviceId, new StopChargingPayload(), correlationId: "stop-charge-conv-1"));

        var failed = await ReadUntilAsync(
            conveyorStream,
            MessageType.TaskFailed,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "stop-charge-conv-1");
        Assert.Equal("UNSUPPORTED_DEVICE", failed.Payload.GetProperty("errorCode").GetString());

        await server.StopAsync();
    }

    private static int GetFreePort(int? excludePort = null)
    {
        while (true)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            if (port != excludePort)
                return port;
        }
    }

    private static async Task SendAsync(Stream stream, Envelope envelope)
    {
        await stream.WriteAsync(LengthPrefixCodec.Encode(envelope));
        await stream.FlushAsync();
    }

    private static async Task<Envelope> ReadAsync(Stream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await LengthPrefixCodec.ReadAsync(stream, cts.Token)
               ?? throw new IOException("连接已关闭");
    }

    private static async Task<Envelope> ReadUntilAsync(
        Stream stream,
        MessageType type,
        TimeSpan timeout,
        Func<Envelope, bool>? predicate = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var envelope = await ReadAsync(stream, deadline - DateTime.UtcNow);
            if (envelope.MessageType == type && (predicate is null || predicate(envelope)))
                return envelope;
        }
        throw new TimeoutException($"未收到 {type} 消息");
    }
}
