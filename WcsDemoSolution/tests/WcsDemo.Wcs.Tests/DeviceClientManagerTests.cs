using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Drivers;
using SimGridCellType = WcsDemo.DeviceSimulator.Layout.GridCellType;
using SimGridDirection = WcsDemo.DeviceSimulator.Layout.GridDirection;

namespace WcsDemo.Wcs.Tests;

public sealed class DeviceClientManagerTests
{
    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<T> WaitForEventAsync<T>(
        ChannelReader<DeviceChannelEvent> reader,
        TimeSpan timeout,
        Func<T, bool>? predicate = null)
        where T : DeviceChannelEvent
    {
        using var cts = new CancellationTokenSource(timeout);
        while (await reader.WaitToReadAsync(cts.Token))
        {
            while (reader.TryRead(out var ev))
            {
                if (ev is T typed && (predicate is null || predicate(typed)))
                    return typed;
            }
        }

        throw new TimeoutException($"等待事件 {typeof(T).Name} 超时");
    }

    [Fact]
    public async Task ConnectAndSendTaskRequest_CorrelatesAcceptedAndCompleted()
    {
        var port = GetFreePort();
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, port, Row: 1, Column: 2, Layer: 1, InitialBattery: 85),
                new DeviceSpec("LIFT-01", DeviceType.Lift, GetFreePort(), Row: 1, Column: 1, Layer: 1),
            ],
            [])
        {
            Grid = new GridSpec
            {
                Cells =
                [
                    new GridCellSpec(1, 1, 1, SimGridCellType.HoistAccess, [SimGridDirection.East, SimGridDirection.South]),
                    new GridCellSpec(1, 1, 2, SimGridCellType.ChargingStation, [SimGridDirection.West, SimGridDirection.South]),
                    new GridCellSpec(1, 2, 1, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.East]),
                    new GridCellSpec(1, 2, 2, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.West]),
                ],
            },
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = 0.05,
                FaultInjection = new FaultInjectionOptions { RandomFailureRate = 0 },
            },
        };

        var registry = new DeviceRegistry();
        var faultInjector = new FaultInjector(layout.Simulation.FaultInjection);
        registry.Replace(DeviceFactory.Create(layout, faultInjector));

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
        await server.StartAsync([port]);

        await using var clientManager = new DeviceClientManager(
            Options.Create(new WcsOptions
            {
                SimulatorHost = "127.0.0.1",
                HeartbeatIntervalSeconds = 1,
                HeartbeatTimeoutSeconds = 9,
                ReconnectDelaySeconds = 1,
                ConnectTimeoutSeconds = 3,
            }),
            TimeProvider.System,
            NullLoggerFactory.Instance);

        await clientManager.SyncDevicesAsync(
            [new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, port)],
            CancellationToken.None);

        await WaitForEventAsync<DeviceConnectedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));
        var initialReport = await WaitForEventAsync<DeviceStatusReportedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));
        Assert.Equal(85, initialReport.Status.BatteryLevel);
        Assert.True(clientManager.IsConnected("SHUTTLE-01"));

        // 收到建连初始快照后再启动仿真 Tick，避免充电站首帧与建连快照竞争导致电量微增
        using var tickCts = new CancellationTokenSource();
        var tickLoop = Task.Run(async () =>
        {
            while (!tickCts.IsCancellationRequested)
            {
                foreach (var device in registry.All)
                {
                    foreach (var ev in device.Tick(TimeSpan.FromMilliseconds(20)))
                    {
                        if (ev is TaskCompletedEvent completed)
                        {
                            server.SendToPort(port, Envelope.Create(
                                MessageType.TaskCompleted, completed.DeviceId,
                                new TaskCompletedPayload(completed.StepId), completed.StepId));
                        }
                        else if (ev is DeviceStatusChangedEvent statusChanged)
                        {
                            server.SendToPort(port, Envelope.Create(
                                MessageType.StatusReport, statusChanged.DeviceId,
                                new StatusReportPayload(statusChanged.Status)));
                        }
                    }
                }
                await Task.Delay(20, tickCts.Token);
            }
        });

        try
        {
            var sent = await clientManager.SendTaskRequestAsync(
                "SHUTTLE-01",
                "step-1001",
                DeviceCommands.MoveTo,
                new { row = 2, column = 2 },
                CancellationToken.None);
            Assert.True(sent);

            var accepted = await WaitForEventAsync<DeviceTaskAcceptedEvent>(
                clientManager.Events, TimeSpan.FromSeconds(5), e => e.CorrelationId == "step-1001");
            Assert.Equal("SHUTTLE-01", accepted.DeviceId);

            var completedEv = await WaitForEventAsync<DeviceTaskCompletedEvent>(
                clientManager.Events, TimeSpan.FromSeconds(5), e => e.CorrelationId == "step-1001");
            Assert.Equal("SHUTTLE-01", completedEv.DeviceId);

            // 主动查询状态验证 CorrelationId 透传
            Assert.True(await clientManager.SendStatusQueryAsync("SHUTTLE-01", "query-1", CancellationToken.None));
            var queried = await WaitForEventAsync<DeviceStatusReportedEvent>(
                clientManager.Events, TimeSpan.FromSeconds(5),
                e => e.Status.Position == new Position(2, 2, 1));
            Assert.Equal(DeviceState.Idle, queried.Status.State);
        }
        finally
        {
            tickCts.Cancel();
            try { await tickLoop; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task SilentServer_TriggersHeartbeatTimeoutAndDisconnectedEvent()
    {
        var port = GetFreePort();
        using var silentListener = new TcpListener(IPAddress.Loopback, port);
        silentListener.Start();
        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var acceptTask = silentListener.AcceptTcpClientAsync(acceptCts.Token).AsTask();

        var time = new TestTimeProvider();
        await using var clientManager = new DeviceClientManager(
            Options.Create(new WcsOptions
            {
                SimulatorHost = "127.0.0.1",
                HeartbeatIntervalSeconds = 3,
                HeartbeatTimeoutSeconds = 9,
                ReconnectDelaySeconds = 10,
                ConnectTimeoutSeconds = 3,
            }),
            time,
            NullLoggerFactory.Instance);

        await clientManager.SyncDevicesAsync(
            [new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, port)],
            CancellationToken.None);

        using var serverClient = await acceptTask;
        await WaitForEventAsync<DeviceConnectedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));

        // 推进 10 秒（超过 9 秒心跳超时），触发心跳定时器检查并断开
        time.Advance(TimeSpan.FromSeconds(10));

        var disconnected = await WaitForEventAsync<DeviceDisconnectedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5));
        Assert.Equal("SHUTTLE-01", disconnected.DeviceId);
        Assert.Contains("TIMEOUT", disconnected.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendStopChargingAsync_StopsChargingShuttleAndReturnsFalseForUnknownDevice()
    {
        var port = GetFreePort();
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, port, Row: 1, Column: 2, Layer: 1, InitialBattery: 60),
            ],
            [])
        {
            Grid = new GridSpec
            {
                Cells =
                [
                    new GridCellSpec(1, 1, 1, SimGridCellType.Aisle, [SimGridDirection.East, SimGridDirection.South]),
                    new GridCellSpec(1, 1, 2, SimGridCellType.ChargingStation, [SimGridDirection.West, SimGridDirection.South]),
                    new GridCellSpec(1, 2, 1, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.East]),
                    new GridCellSpec(1, 2, 2, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.West]),
                ],
            },
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = 0.05,
                FaultInjection = new FaultInjectionOptions { RandomFailureRate = 0 },
            },
        };

        var registry = new DeviceRegistry();
        var faultInjector = new FaultInjector(layout.Simulation.FaultInjection);
        registry.Replace(DeviceFactory.Create(layout, faultInjector));

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
        await server.StartAsync([port]);

        await using var clientManager = new DeviceClientManager(
            Options.Create(new WcsOptions
            {
                SimulatorHost = "127.0.0.1",
                HeartbeatIntervalSeconds = 1,
                HeartbeatTimeoutSeconds = 9,
                ReconnectDelaySeconds = 1,
                ConnectTimeoutSeconds = 3,
            }),
            TimeProvider.System,
            NullLoggerFactory.Instance);

        Assert.False(await clientManager.SendStopChargingAsync("UNKNOWN-01", CancellationToken.None));

        await clientManager.SyncDevicesAsync(
            [new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, port)],
            CancellationToken.None);

        await WaitForEventAsync<DeviceConnectedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));
        await WaitForEventAsync<DeviceStatusReportedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));

        // 触发一次 Tick 使停在充电桩上的 SHUTTLE-01 进入 Charging 状态
        var shuttle = registry.All.Single();
        foreach (var ev in shuttle.Tick(TimeSpan.FromMilliseconds(50)))
        {
            if (ev is DeviceStatusChangedEvent changed)
            {
                server.SendToPort(port, Envelope.Create(
                    MessageType.StatusReport, changed.DeviceId,
                    new StatusReportPayload(changed.Status)));
            }
        }

        await WaitForEventAsync<DeviceStatusReportedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5),
            e => e.Status.State == DeviceState.Charging);

        Assert.True(await clientManager.SendStopChargingAsync("SHUTTLE-01", CancellationToken.None));

        var stopped = await WaitForEventAsync<DeviceStatusReportedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5),
            e => e.Status.State == DeviceState.Idle && e.Status.ChargingState == ChargingState.NotCharging);
        Assert.Equal("SHUTTLE-01", stopped.DeviceId);
    }
}
