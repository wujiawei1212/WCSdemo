using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms;
using WcsDemo.Wms.Services;
using SimGridCellType = WcsDemo.DeviceSimulator.Layout.GridCellType;
using SimGridDirection = WcsDemo.DeviceSimulator.Layout.GridDirection;

namespace WcsDemo.Wcs.Tests;

/// <summary>
/// 基于真实 TCP 设备模拟器与 WCS 调度引擎的端到端闭环集成测试。
/// </summary>
public sealed class WcsSimulatorEndToEndTests
{
    private sealed class E2EHarness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _tickCts = new();
        private Task? _tickLoop;
        private DeviceTcpServer? _tcpServer;

        public required string DbName { get; init; }
        public required LayoutDraft Draft { get; init; }
        public double TravelSecondsPerCell { get; init; } = 0.04;
        public ServiceProvider Services { get; private set; } = null!;
        public required DeviceRegistry Registry { get; init; }
        public DeviceTcpServer? TcpServer => Volatile.Read(ref _tcpServer);
        public required FaultInjector FaultInjector { get; init; }
        public WcsEngine Engine { get; private set; } = null!;

        public static async Task<E2EHarness> StartAsync(
            LayoutDraft draft,
            double chargeRatePerSecond = 50,
            int failOnTaskNumber = 0,
            double travelSecondsPerCell = 0.04,
            bool autoConfirmOutboundPickup = true,
            double standbyBatteryDrainPerMinute = 1.0)
        {
            var dbName = $"wcs-e2e-{Guid.NewGuid():N}";
            var sp = BuildWcsServiceProvider(dbName);

            using (var scope = sp.CreateScope())
            {
                var layoutService = scope.ServiceProvider.GetRequiredService<ILayoutService>();
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                await layoutService.PublishAsync(draft, "e2e-seed");
                await settingsService.UpdateSimulationSettingAsync(
                    new SimulationSettingUpdate(
                        TravelSecondsPerCell: travelSecondsPerCell,
                        ForkSecondsPerOperation: 0.04,
                        ConveyorSecondsPerSegment: 0.04,
                        LiftSecondsPerLayer: 0.04,
                        BatteryDrainPerCell: 0.2,
                        ForkBatteryDrain: 0.5,
                        ChargeRatePerSecond: chargeRatePerSecond,
                        TargetChargeLevel: 90,
                        StatusReportIntervalSeconds: 1,
                        RandomFailureRate: 0,
                        FailOnTaskNumber: failOnTaskNumber,
                        WaitTimeoutSeconds: 60,
                        RerouteLimit: 1,
                        AutoConfirmOutboundPickup: autoConfirmOutboundPickup),
                    "e2e-seed");
            }

            var simLayout = ToSimulatorLayout(
                draft,
                chargeRatePerSecond,
                failOnTaskNumber,
                travelSecondsPerCell,
                standbyBatteryDrainPerMinute);
            var faultInjector = new FaultInjector(simLayout.Simulation.FaultInjection);
            var registry = new DeviceRegistry();
            registry.Replace(DeviceFactory.Create(simLayout, faultInjector));

            var tcpServer = new DeviceTcpServer(
                NullLogger<DeviceTcpServer>.Instance,
                registry,
                Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
            await tcpServer.StartAsync(registry.Ports.ToList());

            var harness = new E2EHarness
            {
                DbName = dbName,
                Draft = draft,
                TravelSecondsPerCell = travelSecondsPerCell,
                Services = sp,
                Registry = registry,
                FaultInjector = faultInjector,
                Engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>(),
            };
            Volatile.Write(ref harness._tcpServer, tcpServer);

            harness._tickLoop = Task.Run(() => harness.RunSimulatorTickLoopAsync());
            await harness.Engine.StartAsync(CancellationToken.None);
            await harness.WaitAllDevicesConnectedAsync();

            return harness;
        }

        private static ServiceProvider BuildWcsServiceProvider(string dbName)
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Wcs:Enabled"] = "true",
                    ["Wcs:SimulatorHost"] = "127.0.0.1",
                    ["Wcs:ScheduleIntervalMs"] = "20",
                    ["Wcs:HeartbeatIntervalSeconds"] = "2",
                    ["Wcs:HeartbeatTimeoutSeconds"] = "9",
                    ["Wcs:ReconnectDelaySeconds"] = "1",
                    ["Wcs:ConnectTimeoutSeconds"] = "3",
                    ["Wcs:StepTimeoutSeconds"] = "15",
                    ["Wcs:SnapshotFlushIntervalSeconds"] = "2",
                    ["Wcs:ReservationWindowAhead"] = "2",
                })
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddWcsInfrastructure("server=localhost;database=unused;user=u;password=p");
            services.RemoveAll<DbContextOptions<WcsDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<IDbContextOptionsConfiguration<WcsDbContext>>();
            services.RemoveAll<WcsDbContext>();
            services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(dbName));
            services.AddWcsWms();
            services.AddWcsEngine(config);

            return services.BuildServiceProvider();
        }

        private async Task WaitAllDevicesConnectedAsync()
        {
            // 等待全部设备 TCP 建连并上报初始状态
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                var health = Engine.GetHealthSnapshot();
                if (health.IsInitialized && health.ConnectedDeviceCount == health.TotalDeviceCount)
                {
                    using var checkScope = Services.CreateScope();
                    var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
                    var devs = await ctrl.ListDevicesAsync();
                    if (devs.All(d => d.IsConnected && d.State != DeviceRunState.Offline))
                        return;
                }
                await Task.Delay(25);
            }

            throw new TimeoutException("等待全部模拟设备 TCP 建连并上报初始状态超时");
        }

        public async Task StopSimulatorServerAsync()
        {
            var server = Interlocked.Exchange(ref _tcpServer, null);
            if (server is not null)
                await server.DisposeAsync();
        }

        public async Task RestartSimulatorServerAsync(double chargeRatePerSecond = 50, int failOnTaskNumber = 0)
        {
            var oldServer = Interlocked.Exchange(ref _tcpServer, null);
            if (oldServer is not null)
                await oldServer.DisposeAsync();

            var simLayout = ToSimulatorLayout(Draft, chargeRatePerSecond, failOnTaskNumber, TravelSecondsPerCell);
            FaultInjector.Update(simLayout.Simulation.FaultInjection);
            Registry.Replace(DeviceFactory.Create(simLayout, FaultInjector));

            var nextServer = new DeviceTcpServer(
                NullLogger<DeviceTcpServer>.Instance,
                Registry,
                Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
            await nextServer.StartAsync(Registry.Ports.ToList());
            Volatile.Write(ref _tcpServer, nextServer);
        }

        public async Task RestartWcsEngineAsync(Func<IServiceProvider, Task>? whileStoppedAsync = null)
        {
            await Engine.StopAsync(CancellationToken.None);
            if (whileStoppedAsync is not null)
            {
                using var scope = Services.CreateScope();
                await whileStoppedAsync(scope.ServiceProvider);
            }
            await Services.DisposeAsync();

            Services = BuildWcsServiceProvider(DbName);
            Engine = (WcsEngine)Services.GetRequiredService<IWcsEngineControl>();
            await Engine.StartAsync(CancellationToken.None);
            await WaitAllDevicesConnectedAsync();
        }

        private async Task RunSimulatorTickLoopAsync()
        {
            var tick = TimeSpan.FromMilliseconds(20);
            var sinceHeartbeat = TimeSpan.Zero;
            using var timer = new PeriodicTimer(tick);
            try
            {
                while (await timer.WaitForNextTickAsync(_tickCts.Token))
                {
                    var server = Volatile.Read(ref _tcpServer);
                    if (server is null)
                    {
                        sinceHeartbeat = TimeSpan.Zero;
                        continue;
                    }

                    foreach (var device in Registry.All)
                    {
                        foreach (var ev in device.Tick(tick))
                        {
                            var binding = Registry.FindBinding(ev.DeviceId);
                            if (binding is null) continue;

                            var envelope = ev switch
                            {
                                TaskCompletedEvent c => Envelope.Create(
                                    MessageType.TaskCompleted, c.DeviceId, new TaskCompletedPayload(c.StepId), c.StepId),
                                TaskFailedEvent f => Envelope.Create(
                                    MessageType.TaskFailed, f.DeviceId, new TaskFailedPayload(f.StepId, f.ErrorCode, f.Message), f.StepId),
                                WcsDemo.DeviceSimulator.Devices.DeviceStatusChangedEvent s => Envelope.Create(
                                    MessageType.StatusReport, s.Status.DeviceId, new StatusReportPayload(s.Status)),
                                _ => null,
                            };
                            if (envelope is not null)
                                server.SendToPort(binding.Port, envelope);
                        }
                    }

                    sinceHeartbeat += tick;
                    if (sinceHeartbeat >= TimeSpan.FromSeconds(1))
                    {
                        server.BroadcastHeartbeat();
                        sinceHeartbeat = TimeSpan.Zero;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async Task WaitUntilAsync(
            Func<IServiceProvider, Task<bool>> predicate,
            TimeSpan? timeout = null,
            Func<IServiceProvider, Task<string>>? describeOnTimeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
            while (DateTime.UtcNow < deadline)
            {
                using var scope = Services.CreateScope();
                if (await predicate(scope.ServiceProvider))
                    return;
                await Task.Delay(40);
            }
            var detail = string.Empty;
            if (describeOnTimeout is not null)
            {
                using var scope = Services.CreateScope();
                detail = ": " + await describeOnTimeout(scope.ServiceProvider);
            }
            throw new TimeoutException($"端到端等待条件超时{detail}");
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.StopAsync(CancellationToken.None);
            _tickCts.Cancel();
            if (_tickLoop is not null)
                await _tickLoop;
            _tickCts.Dispose();
            var server = Interlocked.Exchange(ref _tcpServer, null);
            if (server is not null)
                await server.DisposeAsync();
            await Services.DisposeAsync();
        }

        private static SimulatorLayout ToSimulatorLayout(
            LayoutDraft draft,
            double chargeRatePerSecond,
            int failOnTaskNumber,
            double travelSecondsPerCell = 0.04,
            double standbyBatteryDrainPerMinute = 1.0)
        {
            var cells = draft.Cells.Select(c => new GridCellSpec(
                c.Layer,
                c.Row,
                c.Column,
                c.Kind switch
                {
                    GridCellKind.Location => SimGridCellType.Location,
                    GridCellKind.Aisle => SimGridCellType.Aisle,
                    GridCellKind.ChargingStation => SimGridCellType.ChargingStation,
                    GridCellKind.Buffer => SimGridCellType.Buffer,
                    GridCellKind.HoistAccess => SimGridCellType.HoistAccess,
                    GridCellKind.Conveyor => SimGridCellType.Conveyor,
                    _ => SimGridCellType.Location,
                },
                ToSimDirections(c.Connectivity))).ToList();

            var devices = draft.Devices.Select(d => new DeviceSpec(
                d.DeviceId,
                d.Kind switch
                {
                    DeviceKind.Shuttle => DeviceType.Shuttle,
                    DeviceKind.Conveyor => DeviceType.Conveyor,
                    DeviceKind.Lift => DeviceType.Lift,
                    _ => DeviceType.Shuttle,
                },
                d.Port,
                d.Row,
                d.Column,
                d.Layer,
                d.InitialBattery ?? 100)).ToList();

            return new SimulatorLayout(
                1,
                new WarehouseSpec(draft.Rows, draft.Columns, draft.Layers),
                devices,
                [])
            {
                Grid = new GridSpec { Cells = cells },
                Simulation = new SimulationParameters
                {
                    TravelSecondsPerCell = travelSecondsPerCell,
                    ForkSecondsPerOperation = 0.04,
                    ConveyorSecondsPerSegment = 0.04,
                    LiftSecondsPerLayer = 0.04,
                    BatteryDrainPerCell = 0.2,
                    ForkBatteryDrain = 0.5,
                    StandbyBatteryDrainPerMinute = standbyBatteryDrainPerMinute,
                    ChargeRatePerSecond = chargeRatePerSecond,
                    TargetChargeLevel = 90,
                    StatusReportIntervalSeconds = 1,
                    FaultInjection = new FaultInjectionOptions
                    {
                        RandomFailureRate = 0,
                        FailOnTaskNumber = failOnTaskNumber,
                    },
                },
            };
        }

        private static IReadOnlyList<SimGridDirection> ToSimDirections(Domain.Layout.GridDirection dir)
        {
            var list = new List<SimGridDirection>();
            if (dir.HasFlag(Domain.Layout.GridDirection.North)) list.Add(SimGridDirection.North);
            if (dir.HasFlag(Domain.Layout.GridDirection.East)) list.Add(SimGridDirection.East);
            if (dir.HasFlag(Domain.Layout.GridDirection.South)) list.Add(SimGridDirection.South);
            if (dir.HasFlag(Domain.Layout.GridDirection.West)) list.Add(SimGridDirection.West);
            return list;
        }
    }

    private static int[] AllocateDistinctPorts(int count)
    {
        var listeners = new List<TcpListener>(count);
        var ports = new int[count];
        try
        {
            for (var i = 0; i < count; i++)
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                listeners.Add(l);
                ports[i] = ((IPEndPoint)l.LocalEndpoint).Port;
            }
        }
        finally
        {
            foreach (var l in listeners)
                l.Stop();
        }
        return ports;
    }

    private static LayoutDraft CreateStandardDraft(double shuttleBattery = 90)
    {
        var ports = AllocateDistinctPorts(4);
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new LayoutCellDraft(layer, 1, 1, GridCellKind.HoistAccess, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 3, GridCellKind.ChargingStation, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 4, GridCellKind.HoistAccess, Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 1, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 2, 2, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 3, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 4, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.West));
        }

        return new LayoutDraft(
            "E2E标准仓",
            3,
            4,
            2,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 2, 1, 1, shuttleBattery),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[1], 3, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, ports[2], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-02", DeviceKind.Lift, ports[3], 1, 4, 1, null),
            ]);
    }

    private static LayoutDraft CreateTwoShuttleDraft(double shuttleBattery = 90)
    {
        var baseDraft = CreateStandardDraft(shuttleBattery: shuttleBattery);
        int extraPort;
        do
        {
            extraPort = AllocateDistinctPorts(1)[0];
        } while (baseDraft.Devices.Any(d => d.Port == extraPort));

        return baseDraft with
        {
            Devices =
            [
                .. baseDraft.Devices,
                new LayoutDeviceDraft("SHUTTLE-02", DeviceKind.Shuttle, extraPort, 3, 4, 1, shuttleBattery),
            ],
        };
    }

    private static LayoutDraft CreateBlindAlleyDraft()
    {
        var ports = AllocateDistinctPorts(2);
        var cells = new List<LayoutCellDraft>
        {
            new(1, 1, 1, GridCellKind.Conveyor, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 1, 3, GridCellKind.ChargingStation, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 1, 4, GridCellKind.Buffer, Domain.Layout.GridDirection.West),
            new(1, 2, 1, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East),
            new(1, 2, 2, GridCellKind.Location, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 2, 3, GridCellKind.Location, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 2, 4, GridCellKind.Location, Domain.Layout.GridDirection.West),
        };

        return new LayoutDraft(
            "E2E盲巷仓",
            2,
            4,
            1,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 1, 2, 1, 90),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[1], 1, 1, 1, null),
            ]);
    }

    [Fact]
    public async Task InboundThenOutbound_CompletesFullLoopWithRealSimulator()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft());

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-E2E-1", "端到端物料", "标准箱");
            await inbound.CreateAsync("IN-E2E-1", [new OrderLineInput(item.Id, 10)]);
            await inbound.ReceiveAsync("IN-E2E-1", "e2e");
        }
        harness.Engine.NotifyWakeup("inbound");

        await harness.WaitUntilAsync(async sp =>
        {
            var inbound = sp.GetRequiredService<IInboundService>();
            var order = await inbound.GetByNoAsync("IN-E2E-1");
            return order?.Status == InboundOrderStatus.Completed;
        });

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var item = (await items.ListAsync()).Single();
            await outbound.CreateAsync("OUT-E2E-1", [new OrderLineInput(item.Id, 10)]);
            await outbound.AllocateAsync("OUT-E2E-1", "e2e");
            await outbound.StartPickingAsync("OUT-E2E-1", "e2e");
        }
        harness.Engine.NotifyWakeup("outbound");

        await harness.WaitUntilAsync(async sp =>
        {
            var outbound = sp.GetRequiredService<IOutboundService>();
            var containers = sp.GetRequiredService<IContainerRepository>();
            var order = await outbound.GetByNoAsync("OUT-E2E-1");
            var all = await containers.ListAllAsync();
            return order?.Status == OutboundOrderStatus.Completed
                && all.Single().Status == ContainerStatus.Outbound;
        });
    }

    [Fact]
    public async Task CrossLayerMove_RidesHoistAndUpdatesInventoryLocation()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft());

        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-MV", "跨层移库物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C04-L02"))!;
            src.Occupy();
            var ctn = new Container("CTN-CROSS-1", item.Id, 5, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
        }
        harness.Engine.NotifyWakeup("move");

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var order = await relocation.GetByNoAsync(orderNo);
            var dst = await locations.GetByCodeAsync("R2-C04-L02");
            return order?.Status == MoveOrderStatus.Completed && dst?.Status == LocationStatus.Occupied;
        });
    }

    [Fact]
    public async Task BlindAlleyClearance_AndLifoRestore_CompletesEndToEnd()
    {
        await using var harness = await E2EHarness.StartAsync(CreateBlindAlleyDraft());

        long c21Id;
        long c22Id;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-CLR", "清障物料", "标准箱");
            var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc22 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var loc23 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc21.Occupy();
            loc22.Occupy();
            var c21 = new Container("CTN-BLK-21", item.Id, 1, loc21.Id);
            var c22 = new Container("CTN-TGT-22", item.Id, 1, loc22.Id);
            await containers.AddAsync(c21);
            await containers.AddAsync(c22);
            await db.SaveChangesAsync();
            c21Id = c21.Id;
            c22Id = c22.Id;

            await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "e2e");
        }
        harness.Engine.NotifyWakeup("clearance");

        await harness.WaitUntilAsync(async sp =>
        {
            var containers = sp.GetRequiredService<IContainerRepository>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var c21 = await containers.GetByIdAsync(c21Id);
            var c22 = await containers.GetByIdAsync(c22Id);
            var loc21 = await locations.GetByCodeAsync("R2-C01-L01");
            var loc23 = await locations.GetByCodeAsync("R2-C03-L01");
            return c21?.Status == ContainerStatus.InStock && c21.LocationId == loc21!.Id
                && c22?.Status == ContainerStatus.InStock && c22.LocationId == loc23!.Id;
        }, TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task FaultInjection_ClearFaultAndRequeue_RecoversAndCompletes()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft(), failOnTaskNumber: 1);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-FLT", "故障测试物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-FLT-1", item.Id, 2, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("fault-test");

        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var t = await tasks.GetByIdAsync(taskId);
            return t?.Status == TransferTaskStatus.Failed;
        });

        // 清除故障注入并人工复位清故障、重发任务
        harness.FaultInjector.Update(new FaultInjectionOptions { FailOnTaskNumber = 0, RandomFailureRate = 0 });
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var dev = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return dev.State == DeviceRunState.Idle;
        });

        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var order = await relocation.GetByNoAsync(orderNo);
            return order?.Status == MoveOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task LowBattery_AutoChargesToTargetAndLeavesCharger()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(shuttleBattery: 15),
            chargeRatePerSecond: 60);

        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var allTasks = await tasks.ListAllAsync();
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");

            var chargeDone = allTasks.Any(t => t.Type == TransferTaskType.Charge && t.Status == TransferTaskStatus.Completed);
            var leaveDone = allTasks.Any(t => t.Type == TransferTaskType.LeaveCharger && t.Status == TransferTaskStatus.Completed);
            // 模拟器充至 TargetChargeLevel(90%) 后执行离桩移动到待命格会消耗少量行驶电量（2 格约 0.4%）
            return chargeDone
                && leaveDone
                && shuttle.State == DeviceRunState.Idle
                && shuttle.ChargingState == DeviceChargingState.NotCharging
                && !(shuttle.Row == 1 && shuttle.Column == 3)
                && shuttle.BatteryLevel >= 88;
        },
        TimeSpan.FromSeconds(20),
        async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var allTasks = await tasks.ListAllAsync();
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");
            var taskSummary = string.Join("; ", allTasks.Select(t => $"{t.TaskNo}:{t.Type}={t.Status}"));
            return $"Shuttle State={shuttle.State}, ChargingState={shuttle.ChargingState}, Battery={shuttle.BatteryLevel}, Pos=({shuttle.Row},{shuttle.Column},{shuttle.Layer}), Tasks=[{taskSummary}]";
        });
    }

    [Fact]
    public async Task TcpDisconnectAndSimulatorRestart_AutoReconnectsAndCompletesRequeuedTask()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            travelSecondsPerCell: 0.35);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-DISC", "断线重连物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-DISC-1", item.Id, 1, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("disconnect-test");

        // 等待穿梭车进入 MoveTo 在途执行阶段（单格 350ms），再主动停止模拟器 TCP 服务模拟网络断开/容器停机
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var steps = sp.GetRequiredService<ITaskStepRepository>();
            var t = await tasks.GetByIdAsync(taskId);
            if (t?.Status != TransferTaskStatus.Executing)
                return false;
            var taskSteps = await steps.ListByTaskAsync(taskId);
            return taskSteps.Any(s =>
                s.Command == DeviceCommands.MoveTo
                && s.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running);
        });

        await harness.StopSimulatorServerAsync();

        // 验证引擎感知掉线：将受影响任务标记为 Failed（DEVICE_OFFLINE）并清空预约
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var t = await tasks.GetByIdAsync(taskId);
            var health = harness.Engine.GetHealthSnapshot();
            return t?.Status == TransferTaskStatus.Failed
                && t.ErrorCode == "DEVICE_OFFLINE"
                && health.ConnectedDeviceCount == 0
                && ctrl.ListReservations().Count == 0;
        });

        // 在相同端口重启模拟器，验证 DeviceClientManager 自动重连全部设备
        await harness.RestartSimulatorServerAsync();
        await harness.WaitUntilAsync(async sp =>
        {
            var health = harness.Engine.GetHealthSnapshot();
            if (health.ConnectedDeviceCount != health.TotalDeviceCount)
                return false;
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var devs = await ctrl.ListDevicesAsync();
            return devs.All(d => d.IsConnected && d.State == DeviceRunState.Idle);
        });

        // 重发失败任务并验证最终顺利完成闭环
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }
        harness.Engine.NotifyWakeup("requeue-after-reconnect");

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var order = await relocation.GetByNoAsync(orderNo);
            return order?.Status == MoveOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task RequeuedTask_AcrossWcsEngineRestart_RecoversFromLoadedShuttleAndCompletes()
    {
        // 第 1 步（Fetch）成功使穿梭车载货，第 2 步（MoveTo）触发故障注入
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            failOnTaskNumber: 2);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-RSTRT", "跨重启恢复物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-RSTRT-1", item.Id, 3, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("restart-recovery-e2e");

        // 等待任务在第 2 步失败，确认穿梭车已载货并进入故障态
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var t = await tasks.GetByIdAsync(taskId);
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return t?.Status == TransferTaskStatus.Failed && shuttle.IsLoaded;
        });

        // 关闭故障注入并人工清故障，待穿梭车恢复空闲载货态
        harness.FaultInjector.Update(new FaultInjectionOptions { FailOnTaskNumber = 0, RandomFailureRate = 0 });
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }
        await harness.WaitUntilAsync(async sp =>
        {
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return shuttle.State == DeviceRunState.Idle && shuttle.IsLoaded;
        });

        // 停止旧引擎并刷出载货快照，在停机间隙将任务重发回 Queued（避免旧引擎抢先调度），随后启动全新引擎复用数据库
        await harness.RestartWcsEngineAsync(async sp =>
        {
            var snapRepo = sp.GetRequiredService<IDeviceStateSnapshotRepository>();
            var persisted = await snapRepo.GetAsync("SHUTTLE-01");
            Assert.NotNull(persisted);
            Assert.True(persisted.IsLoaded);

            var ctrl = sp.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        });
        harness.Engine.NotifyWakeup("after-wcs-restart");

        // 验证新引擎从已载货态继续移动放货，跳过重复 Fetch 并完成移库单
        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var order = await relocation.GetByNoAsync(orderNo);
            var dst = await locations.GetByCodeAsync("R2-C03-L01");
            return order?.Status == MoveOrderStatus.Completed && dst?.Status == LocationStatus.Occupied;
        });

        using (var verifyScope = harness.Services.CreateScope())
        {
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var allSteps = await steps.ListByTaskAsync(taskId);
            Assert.Single(allSteps, s => s.Command == DeviceCommands.Fetch);
            Assert.Contains(allSteps, s => s.Command == DeviceCommands.Store && s.Status == TaskStepStatus.Completed);
        }
    }

    [Fact]
    public async Task OutboundAutoConfirm_CrossLayer_CompletesAndReleasesConveyorPort()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            autoConfirmOutboundPickup: true);

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-OUT-AUTO", "跨层自动出库物料", "标准箱");
            var srcL2 = (await locations.GetByCodeAsync("R2-C03-L02"))!;
            srcL2.Occupy();
            await containers.AddAsync(new Container("CTN-OUT-AUTO-1", item.Id, 5, srcL2.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-AUTO-L2", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-AUTO-L2", "e2e");
            await outbound.StartPickingAsync("OUT-AUTO-L2", "e2e");
        }
        harness.Engine.NotifyWakeup("outbound-auto-l2");

        await harness.WaitUntilAsync(async sp =>
        {
            var outbound = sp.GetRequiredService<IOutboundService>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var order = await outbound.GetByNoAsync("OUT-AUTO-L2");
            var srcL2 = await locations.GetByCodeAsync("R2-C03-L02");
            var conveyorLocked = ctrl.ListReservations()
                .Any(r => r.ResourceKey == "ConveyorPort(CONVEYOR-01)");
            return order?.Status == OutboundOrderStatus.Completed
                && srcL2?.Status == LocationStatus.Free
                && !conveyorLocked;
        });
    }

    [Fact]
    public async Task OutboundManualConfirm_FreesShuttleImmediatelyBlocksSecondTaskUntilConfirmed()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            autoConfirmOutboundPickup: false);

        long outboundTaskId;
        long moveContainerId;
        long moveDstLocId;
        long itemId;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-OUT-MAN", "手动确认出库物料", "标准箱");
            itemId = item.Id;
            var srcOut = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var srcMv = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var dstMv = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            srcOut.Occupy();
            srcMv.Occupy();
            await containers.AddAsync(new Container("CTN-MAN-OUT", item.Id, 4, srcOut.Id));
            var ctnMv = new Container("CTN-MAN-MV", item.Id, 2, srcMv.Id);
            await containers.AddAsync(ctnMv);
            await db.SaveChangesAsync();
            moveContainerId = ctnMv.Id;
            moveDstLocId = dstMv.Id;

            await outbound.CreateAsync("OUT-MAN-1", [new OrderLineInput(item.Id, 4)]);
            await outbound.AllocateAsync("OUT-MAN-1", "e2e");
            await outbound.StartPickingAsync("OUT-MAN-1", "e2e");
            outboundTaskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("outbound-manual");

        // 1. 等待出库任务进入 WaitingPickup，且 CONVEYOR-01 保持独占锁、出库单尚未完成
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var outbound = sp.GetRequiredService<IOutboundService>();
            var t = await tasks.GetByIdAsync(outboundTaskId);
            var order = await outbound.GetByNoAsync("OUT-MAN-1");
            var hasLock = ctrl.ListReservations()
                .Any(r => r.ResourceKey == "ConveyorPort(CONVEYOR-01)" && r.TaskId == outboundTaskId);
            return t?.Status == TransferTaskStatus.WaitingPickup
                && order?.Status != OutboundOrderStatus.Completed
                && hasLock;
        });

        // 2. 穿梭车已立即释放空闲：创建移库任务应由同一台 SHUTTLE-01 立即接单并完成
        string moveOrderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var moveOrder = await relocation.CreateAndStartAsync(moveContainerId, moveDstLocId, "e2e");
            moveOrderNo = moveOrder.OrderNo;
        }
        harness.Engine.NotifyWakeup("move-while-waiting-pickup");

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var order = await relocation.GetByNoAsync(moveOrderNo);
            return order?.Status == MoveOrderStatus.Completed;
        });

        // 3. 在确认搬离前创建入库任务，必须被 ConveyorPort(CONVEYOR-01) 锁阻塞而不得完成
        using (var scope = harness.Services.CreateScope())
        {
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            await inbound.CreateAsync("IN-BLOCKED-1", [new OrderLineInput(itemId, 3)]);
            await inbound.ReceiveAsync("IN-BLOCKED-1", "e2e");
        }
        harness.Engine.NotifyWakeup("inbound-while-waiting-pickup");
        await Task.Delay(300);

        using (var scope = harness.Services.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var inboundTask = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            var inboundSteps = await steps.ListByTaskAsync(inboundTask.Id);
            Assert.Empty(inboundSteps);
        }

        // 4. 人工按出库口确认搬离：出库单闭环、锁释放、被阻塞的入库任务立即继续并完成
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var confirmed = await ctrl.ConfirmConveyorPickupAsync("CONVEYOR-01", "op-1");
            Assert.Equal(outboundTaskId, confirmed.Id);
            Assert.Equal(TransferTaskStatus.Completed, confirmed.Status);
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var outbound = sp.GetRequiredService<IOutboundService>();
            var inbound = sp.GetRequiredService<IInboundService>();
            var outOrder = await outbound.GetByNoAsync("OUT-MAN-1");
            var inOrder = await inbound.GetByNoAsync("IN-BLOCKED-1");
            return outOrder?.Status == OutboundOrderStatus.Completed
                && inOrder?.Status == InboundOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task WcsEngineRestart_RestoresWaitingPickupConveyorLockAndBlocksNewTaskUntilConfirmed()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            autoConfirmOutboundPickup: false);

        long outboundTaskId;
        long itemId;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-RESTART-WP", "重启恢复WaitingPickup物料", "标准箱");
            itemId = item.Id;
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            src.Occupy();
            await containers.AddAsync(new Container("CTN-WP-1", item.Id, 6, src.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-WP-RESTART", [new OrderLineInput(item.Id, 6)]);
            await outbound.AllocateAsync("OUT-WP-RESTART", "e2e");
            await outbound.StartPickingAsync("OUT-WP-RESTART", "e2e");
            outboundTaskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("outbound-wp-restart");

        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var t = await tasks.GetByIdAsync(outboundTaskId);
            return t?.Status == TransferTaskStatus.WaitingPickup;
        });

        // 停机重启 WCS 引擎，验证启动后立即恢复 ConveyorPort(CONVEYOR-01) 独占锁
        await harness.RestartWcsEngineAsync();

        await harness.WaitUntilAsync(sp =>
        {
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var restoredLock = ctrl.ListReservations()
                .Any(r => r.ResourceKey == "ConveyorPort(CONVEYOR-01)" && r.TaskId == outboundTaskId);
            return Task.FromResult(restoredLock);
        });

        // 在确认搬离前创建新入库任务，应被恢复后的锁阻塞
        using (var scope = harness.Services.CreateScope())
        {
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            await inbound.CreateAsync("IN-AFTER-RESTART", [new OrderLineInput(itemId, 2)]);
            await inbound.ReceiveAsync("IN-AFTER-RESTART", "e2e");
        }
        harness.Engine.NotifyWakeup("inbound-after-wp-restart");
        await Task.Delay(300);

        using (var scope = harness.Services.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var inboundTask = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            var inboundSteps = await steps.ListByTaskAsync(inboundTask.Id);
            Assert.Empty(inboundSteps);
        }

        // 人工按任务号确认搬离后，出库闭环且新入库任务立即放行完成
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var confirmed = await ctrl.ConfirmTaskPickupAsync(outboundTaskId, "admin");
            Assert.Equal(TransferTaskStatus.Completed, confirmed.Status);
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var outbound = sp.GetRequiredService<IOutboundService>();
            var inbound = sp.GetRequiredService<IInboundService>();
            var outOrder = await outbound.GetByNoAsync("OUT-WP-RESTART");
            var inOrder = await inbound.GetByNoAsync("IN-AFTER-RESTART");
            return outOrder?.Status == OutboundOrderStatus.Completed
                && inOrder?.Status == InboundOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task RealTcp_ChargingShuttleExceedsInterruptibleThreshold_StopsChargingAndCompletesOutboundTask()
    {
        var baseDraft = CreateStandardDraft(shuttleBattery: 42);
        var chargingDraft = baseDraft with
        {
            Devices = baseDraft.Devices
                .Select(d => d.DeviceId == "SHUTTLE-01"
                    ? d with { Row = 1, Column = 3, Layer = 1, InitialBattery = 42 }
                    : d)
                .ToList(),
        };

        await using var harness = await E2EHarness.StartAsync(
            chargingDraft,
            chargeRatePerSecond: 10.0,
            standbyBatteryDrainPerMinute: 60.0);

        var stateStore = harness.Services.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();

        // 1. 等待 SHUTTLE-01 在充电桩 (1,3,1) 充至严格大于 50%（且未充满 90%）
        await harness.WaitUntilAsync(
            _ =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                return Task.FromResult(
                    st is { State: DeviceRunState.Charging, BatteryLevel: > 50 and < 85 });
            },
            timeout: TimeSpan.FromSeconds(10),
            describeOnTimeout: _ =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                return Task.FromResult($"SHUTTLE-01 state={st?.State}, battery={st?.BatteryLevel}, pos={st?.Position}");
            });

        // 2. 下发出库任务：WCS 经真实 TCP 下发 StopCharging，穿梭车停止充电离开充电桩并完成出库闭环
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-INT-CHG", "中断充电出库物料", "标准箱");
            var srcLoc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            srcLoc.Occupy();
            await containers.AddAsync(new Container("CTN-INT-CHG-1", item.Id, 4, srcLoc.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-INT-CHG-1", [new OrderLineInput(item.Id, 4)]);
            await outbound.AllocateAsync("OUT-INT-CHG-1", "e2e");
            await outbound.StartPickingAsync("OUT-INT-CHG-1", "e2e");
        }
        harness.Engine.NotifyWakeup("outbound-interrupt-charging");

        await harness.WaitUntilAsync(
            async sp =>
            {
                var outbound = sp.GetRequiredService<IOutboundService>();
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var order = await outbound.GetByNoAsync("OUT-INT-CHG-1");
                if (order?.Status != OutboundOrderStatus.Completed)
                    return false;

                var leaveDone = (await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor))
                    .Any(t => t.Status == TransferTaskStatus.Completed);
                var st = stateStore.TryGet("SHUTTLE-01");
                return leaveDone
                    && st is { State: DeviceRunState.Idle, ChargingState: DeviceChargingState.NotCharging }
                    && st.Position is WcsDemo.Wcs.Topology.GridCoord pos
                    && pos != new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1);
            },
            timeout: TimeSpan.FromSeconds(15),
            describeOnTimeout: async sp =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var all = await tasks.ListAllAsync();
                return $"SHUTTLE-01 state={st?.State}, bat={st?.BatteryLevel}, pos={st?.Position}; tasks={string.Join(",", all.Select(t => $"{t.TaskNo}:{t.Type}={t.Status}"))}";
            });

        var afterOutbound = stateStore.TryGet("SHUTTLE-01");
        Assert.NotNull(afterOutbound);
        Assert.Equal(DeviceRunState.Idle, afterOutbound!.State);
        Assert.Equal(DeviceChargingState.NotCharging, afterOutbound.ChargingState);
        Assert.NotEqual(new WcsDemo.Wcs.Topology.GridCoord(1, 1, 3), afterOutbound.Position);
        Assert.NotEqual(new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1), afterOutbound.Position);
        Assert.True(afterOutbound.BatteryLevel < 90, $"期望中途打断充电而非充至 90%，实际电量 {afterOutbound.BatteryLevel}");

        // 3. 验证离桩空闲时周期性 StatusReport 刷新 DeviceStateStore.UpdatedAt 且待机耗电持续降低电量
        var updatedAtBefore = afterOutbound.UpdatedAt;
        var batteryBefore = afterOutbound.BatteryLevel!.Value;

        await harness.WaitUntilAsync(
            _ =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                return Task.FromResult(
                    st is { State: DeviceRunState.Idle, BatteryLevel: double bat }
                    && st.UpdatedAt > updatedAtBefore
                    && bat < batteryBefore);
            },
            timeout: TimeSpan.FromSeconds(6),
            describeOnTimeout: _ =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                return Task.FromResult($"before=({updatedAtBefore:O},{batteryBefore}), now=({st?.UpdatedAt:O},{st?.BatteryLevel})");
            });
    }

    [Fact]
    public async Task RealTcp_TwoShuttlesSequentialInboundOnSharedConveyor_WaitsForLoadedShuttleToLeaveWithoutCollision()
    {
        var twoShuttleDraft = CreateTwoShuttleDraft(shuttleBattery: 90);

        await using var harness = await E2EHarness.StartAsync(
            twoShuttleDraft,
            travelSecondsPerCell: 0.08);

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-E2E-COLL-1", "连续入库物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-E2E-COLL-2", "连续入库物料2", "1x1");
            var order = await inbound.CreateAsync("IN-E2E-COLL-2",
            [
                new OrderLineInput(item1.Id, 5),
                new OrderLineInput(item2.Id, 5),
            ]);
            await inbound.ReceiveAsync(order.OrderNo, "e2e");
        }

        harness.Engine.NotifyWakeup("two-inbound-collision-guard");

        await harness.WaitUntilAsync(async sp =>
        {
            var inbound = sp.GetRequiredService<IInboundService>();
            var order = await inbound.GetByNoAsync("IN-E2E-COLL-2");
            return order?.Status == InboundOrderStatus.Completed;
        }, timeout: TimeSpan.FromSeconds(20));

        using (var verifyScope = harness.Services.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var allTasks = await tasks.ListAllAsync(type: TransferTaskType.Inbound);
            Assert.Equal(2, allTasks.Count);
            Assert.All(allTasks, t => Assert.Equal(TransferTaskStatus.Completed, t.Status));

            foreach (var t in allTasks)
            {
                var taskSteps = await steps.ListByTaskAsync(t.Id);
                Assert.DoesNotContain(taskSteps, s => s.Status == TaskStepStatus.Failed);
            }
        }
    }

    [Fact]
    public async Task RealTcp_LoadedShuttleParkedOnConveyor_BlocksInboundUntilShuttleLeaves()
    {
        var twoShuttleDraft = CreateTwoShuttleDraft(shuttleBattery: 90);

        await using var harness = await E2EHarness.StartAsync(
            twoShuttleDraft,
            travelSecondsPerCell: 0.04);

        var shuttle1 = harness.Registry.Find("SHUTTLE-01")!;
        var stateStore = harness.Services.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();

        // 1. 让 SHUTTLE-01 在 (2,1,1) 模拟载货后停靠到输送线格 CONVEYOR-01 (3,1,1)，并等待真实 TCP StatusReport 同步至 WCS
        var fetchResult = shuttle1.HandleCommand(
            "e2e-parked-fetch",
            DeviceCommands.Fetch,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1, layer = 1 }));
        Assert.True(fetchResult.Accepted, fetchResult.Message);

        await harness.WaitUntilAsync(_ =>
        {
            var st = stateStore.TryGet("SHUTTLE-01");
            return Task.FromResult(st is { IsLoaded: true, State: DeviceRunState.Idle });
        }, timeout: TimeSpan.FromSeconds(10));

        var parkResult = shuttle1.HandleCommand(
            "e2e-parked-moveto",
            DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 3, column = 1, layer = 1 }));
        Assert.True(parkResult.Accepted, parkResult.Message);

        await harness.WaitUntilAsync(_ =>
        {
            var st = stateStore.TryGet("SHUTTLE-01");
            return Task.FromResult(
                st is { IsLoaded: true, State: DeviceRunState.Idle }
                && st.Position == new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1));
        }, timeout: TimeSpan.FromSeconds(10));

        // 2. 预占 R2-C01-L01 (2,1,1)（避免入库单分配到 SHUTTLE-01 即将返回停靠的格位），再下发入库单：
        // 即使 SHUTTLE-02 与 CONVEYOR-01 均空闲，仍必须因载货车停在输送线格而保持排队零步骤
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-E2E-PARKED-1", "载货占位阻塞物料", "1x1");
            var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc21.Occupy();
            await containers.AddAsync(new Container("CTN-E2E-PARKED-SRC", item.Id, 1, loc21.Id));
            await db.SaveChangesAsync();

            await inbound.CreateAsync("IN-E2E-PARKED-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync("IN-E2E-PARKED-1", "e2e");
        }

        harness.Engine.NotifyWakeup("parked-loaded-shuttle");
        await Task.Delay(300);

        using (var scope = harness.Services.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var inboundTask = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            Assert.Equal(TransferTaskStatus.Queued, inboundTask.Status);
            var taskSteps = await steps.ListByTaskAsync(inboundTask.Id);
            Assert.Empty(taskSteps);
        }

        // 3. 载货 SHUTTLE-01 驶离输送线格返回 (2,1,1)：入库任务应立即由 SHUTTLE-02 接管并零故障完成
        var leaveResult = shuttle1.HandleCommand(
            "e2e-parked-leave",
            DeviceCommands.MoveTo,
            JsonSerializer.SerializeToElement(new { row = 2, column = 1, layer = 1 }));
        Assert.True(leaveResult.Accepted, leaveResult.Message);

        await harness.WaitUntilAsync(async sp =>
        {
            var inbound = sp.GetRequiredService<IInboundService>();
            var order = await inbound.GetByNoAsync("IN-E2E-PARKED-1");
            return order?.Status == InboundOrderStatus.Completed;
        },
        timeout: TimeSpan.FromSeconds(20),
        describeOnTimeout: async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var steps = sp.GetRequiredService<ITaskStepRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var allTasks = await tasks.ListAllAsync();
            var s1 = stateStore.TryGet("SHUTTLE-01");
            var s2 = stateStore.TryGet("SHUTTLE-02");
            var c1 = stateStore.TryGet("CONVEYOR-01");
            var res = string.Join(",", ctrl.ListReservations().Select(r => $"{r.ResourceKey}(t{r.TaskId})"));
            var stepList = allTasks.Count > 0 ? await steps.ListByTaskAsync(allTasks[0].Id) : [];
            var stepDesc = string.Join(";", stepList.Select(s => $"{s.DeviceId}:{s.Command}={s.Status}({s.ErrorCode})"));
            return $"S1=({s1?.State},{s1?.Position},loaded={s1?.IsLoaded}), S2=({s2?.State},{s2?.Position},loaded={s2?.IsLoaded}), C1=({c1?.State},loaded={c1?.IsLoaded}), Tasks={string.Join(",", allTasks.Select(t => $"{t.TaskNo}:{t.Status}(err={t.ErrorCode})"))}, Steps=[{stepDesc}], Res=[{res}]";
        });

        using (var verifyScope = harness.Services.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var inboundTask = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            Assert.Equal(TransferTaskStatus.Completed, inboundTask.Status);
            var taskSteps = await steps.ListByTaskAsync(inboundTask.Id);
            Assert.DoesNotContain(taskSteps, s => s.Status == TaskStepStatus.Failed);
            Assert.Contains(taskSteps, s => s.DeviceId == "SHUTTLE-02");
        }
    }

    [Fact]
    public async Task RealTcp_OutboundCompleted_ShuttleLeavesConveyorAndKeepsConveyorReachable()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(shuttleBattery: 90),
            travelSecondsPerCell: 0.04);

        var stateStore = harness.Services.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        long itemId;

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-E2E-LCV", "出库离输送线物料", "标准箱");
            itemId = item.Id;
            var srcLoc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            srcLoc.Occupy();
            await containers.AddAsync(new Container("CTN-E2E-LCV-1", item.Id, 5, srcLoc.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-E2E-LCV-1", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-E2E-LCV-1", "e2e");
            await outbound.StartPickingAsync("OUT-E2E-LCV-1", "e2e");
        }
        harness.Engine.NotifyWakeup("e2e-outbound-leave-conveyor");

        // 1. 等待出库完成且 SHUTTLE-01 自动执行 LeaveConveyor 驶离 CONVEYOR-01 (1,3,1)
        await harness.WaitUntilAsync(
            async sp =>
            {
                var outbound = sp.GetRequiredService<IOutboundService>();
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var order = await outbound.GetByNoAsync("OUT-E2E-LCV-1");
                if (order?.Status != OutboundOrderStatus.Completed)
                    return false;

                var leaveDone = (await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor))
                    .Any(t => t.Status == TransferTaskStatus.Completed);
                var st = stateStore.TryGet("SHUTTLE-01");
                return leaveDone
                    && st is { State: DeviceRunState.Idle, IsLoaded: false }
                    && st.Position is WcsDemo.Wcs.Topology.GridCoord pos
                    && pos != new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1);
            },
            timeout: TimeSpan.FromSeconds(15),
            describeOnTimeout: async sp =>
            {
                var st = stateStore.TryGet("SHUTTLE-01");
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var all = await tasks.ListAllAsync();
                return $"SHUTTLE-01=({st?.State},{st?.Position},loaded={st?.IsLoaded}); Tasks=[{string.Join(",", all.Select(t => $"{t.TaskNo}:{t.Type}={t.Status}"))}]";
            });

        using (var midScope = harness.Services.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var leaveTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
            Assert.Equal(TransferTaskStatus.Completed, leaveTask.Status);
            Assert.StartsWith("LCV-", leaveTask.TaskNo);
            Assert.Equal(65, leaveTask.Priority);
            Assert.Equal("CONVEYOR-01", leaveTask.SourceCode);
            Assert.Equal("SHUTTLE-01", leaveTask.OrderNo);
        }

        var shuttleAfterLeave = stateStore.TryGet("SHUTTLE-01");
        Assert.NotNull(shuttleAfterLeave);
        Assert.NotEqual(new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1), shuttleAfterLeave!.Position);

        // 2. 紧接着发起第二笔入库任务，无需任何人工干预直接完成闭环
        using (var scope = harness.Services.CreateScope())
        {
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            await inbound.CreateAsync("IN-E2E-AFTER-LCV", [new OrderLineInput(itemId, 6)]);
            await inbound.ReceiveAsync("IN-E2E-AFTER-LCV", "e2e");
        }
        harness.Engine.NotifyWakeup("e2e-inbound-after-leave-conveyor");

        await harness.WaitUntilAsync(
            async sp =>
            {
                var inbound = sp.GetRequiredService<IInboundService>();
                var order = await inbound.GetByNoAsync("IN-E2E-AFTER-LCV");
                return order?.Status == InboundOrderStatus.Completed;
            },
            timeout: TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task RealTcp_TwoLevelBlindAlleyClearanceAndRestore_ExecutesStrictlySerialized()
    {
        var ports = AllocateDistinctPorts(3);
        var cells = new List<LayoutCellDraft>
        {
            // Row 1：上通道 + BUF-1(1,4)
            new(1, 1, 1, GridCellKind.Aisle, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 1, 3, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 1, 4, GridCellKind.Buffer, Domain.Layout.GridDirection.West),

            // Row 2：盲巷深库位行（入口 (2,1) -> 外层 (2,2) -> 里层 (2,3) -> 目标深层 (2,4)）
            new(1, 2, 1, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 2, 2, GridCellKind.Location, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 2, 3, GridCellKind.Location, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 2, 4, GridCellKind.Location, Domain.Layout.GridDirection.West),

            // Row 3：输送线 CONVEYOR-01(3,1) + 下通道 + BUF-2(3,4)
            new(1, 3, 1, GridCellKind.Conveyor, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 3, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 3, 3, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 3, 4, GridCellKind.Buffer, Domain.Layout.GridDirection.West),

            // Row 4：备用安全过道、双车初始停靠区与充电桩 (4,4)
            new(1, 4, 1, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East),
            new(1, 4, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 4, 3, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East),
            new(1, 4, 4, GridCellKind.ChargingStation, Domain.Layout.GridDirection.West),
        };

        var draft = new LayoutDraft(
            "E2E双层清障串行仓",
            4,
            4,
            1,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 4, 2, 1, 90),
                new LayoutDeviceDraft("SHUTTLE-02", DeviceKind.Shuttle, ports[1], 4, 3, 1, 90),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[2], 3, 1, 1, null),
            ]);

        await using var harness = await E2EHarness.StartAsync(draft, travelSecondsPerCell: 0.04);
        var stateStore = harness.Services.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var itemBlk = await items.CreateAsync("SKU-E2E-BLK", "深巷道阻挡物料", "标准箱");
            var itemTgt = await items.CreateAsync("SKU-E2E-TGT", "深巷道目标出库物料", "标准箱");

            var locOuter = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var locInner = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            var locTarget = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            locOuter.Occupy();
            locInner.Occupy();
            locTarget.Occupy();

            await containers.AddAsync(new Container("CTN-E2E-OUTER", itemBlk.Id, 5, locOuter.Id));
            await containers.AddAsync(new Container("CTN-E2E-INNER", itemBlk.Id, 5, locInner.Id));
            await containers.AddAsync(new Container("CTN-E2E-TARGET", itemTgt.Id, 5, locTarget.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-E2E-DEEP-2", [new OrderLineInput(itemTgt.Id, 5)]);
            await outbound.AllocateAsync("OUT-E2E-DEEP-2", "e2e");
            await outbound.StartPickingAsync("OUT-E2E-DEEP-2", "e2e");
        }
        harness.Engine.NotifyWakeup("e2e-two-level-clearance");

        // 等待两笔清障 + 出库 + 驶离输送线 + 两笔恢复全部完成
        await harness.WaitUntilAsync(
            async sp =>
            {
                var outbound = sp.GetRequiredService<IOutboundService>();
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var order = await outbound.GetByNoAsync("OUT-E2E-DEEP-2");
                if (order?.Status != OutboundOrderStatus.Completed)
                    return false;

                var restores = await tasks.ListAllAsync(type: TransferTaskType.Restore);
                var leaveDone = (await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor))
                    .Any(t => t.Status == TransferTaskStatus.Completed);
                var s1 = stateStore.TryGet("SHUTTLE-01");
                var s2 = stateStore.TryGet("SHUTTLE-02");
                var conveyorCoord = new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1);
                var noShuttleOnConveyor = s1?.Position != conveyorCoord && s2?.Position != conveyorCoord;
                return restores.Count == 2
                    && restores.All(r => r.Status == TransferTaskStatus.Completed)
                    && leaveDone
                    && noShuttleOnConveyor;
            },
            timeout: TimeSpan.FromSeconds(25),
            describeOnTimeout: async sp =>
            {
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var all = await tasks.ListAllAsync();
                var s1 = stateStore.TryGet("SHUTTLE-01");
                var s2 = stateStore.TryGet("SHUTTLE-02");
                return $"S1=({s1?.State},{s1?.Position},loaded={s1?.IsLoaded}), S2=({s2?.State},{s2?.Position},loaded={s2?.IsLoaded}), Tasks=[{string.Join(", ", all.Select(t => $"{t.Id}:{t.TaskNo}:{t.Type}={t.Status}(src={t.SourceCode},dst={t.TargetCode},err={t.ErrorCode})"))}]";
            });

        using (var verifyScope = harness.Services.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var locations = verifyScope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = verifyScope.ServiceProvider.GetRequiredService<IContainerRepository>();

            var clearances = (await tasks.ListAllAsync(type: TransferTaskType.Clearance))
                .OrderBy(t => t.Id)
                .ToList();
            Assert.Equal(2, clearances.Count);
            Assert.All(clearances, c => Assert.Equal(TransferTaskStatus.Completed, c.Status));
            // 严格由外到里串行：外层 R2-C02 先完成，里层 R2-C03 才开始
            Assert.Equal("R2-C02-L01", clearances[0].SourceCode);
            Assert.Equal("R2-C03-L01", clearances[1].SourceCode);
            Assert.NotNull(clearances[0].FinishedAt);
            Assert.NotNull(clearances[1].StartedAt);
            Assert.True(clearances[0].FinishedAt <= clearances[1].StartedAt,
                $"清障未严格串行：C1.FinishedAt={clearances[0].FinishedAt:O}, C2.StartedAt={clearances[1].StartedAt:O}");

            var outboundTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Outbound));
            Assert.Equal(TransferTaskStatus.Completed, outboundTask.Status);
            Assert.NotNull(clearances[1].FinishedAt);
            Assert.NotNull(outboundTask.StartedAt);
            Assert.True(clearances[1].FinishedAt <= outboundTask.StartedAt,
                $"出库未等待全部清障完成：C2.FinishedAt={clearances[1].FinishedAt:O}, Outbound.StartedAt={outboundTask.StartedAt:O}");

            var leaveTasks = await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor);
            Assert.NotEmpty(leaveTasks);
            Assert.All(leaveTasks, l => Assert.Equal(TransferTaskStatus.Completed, l.Status));

            var restores = (await tasks.ListAllAsync(type: TransferTaskType.Restore))
                .OrderBy(t => t.Id)
                .ToList();
            Assert.Equal(2, restores.Count);
            Assert.All(restores, r => Assert.Equal(TransferTaskStatus.Completed, r.Status));
            // 严格由里到外串行：里层 R2-C03 先恢复完成，外层 R2-C02 才开始恢复
            Assert.Equal("R2-C03-L01", restores[0].TargetCode);
            Assert.Equal("R2-C02-L01", restores[1].TargetCode);
            Assert.NotNull(restores[0].FinishedAt);
            Assert.NotNull(restores[1].StartedAt);
            Assert.True(restores[0].FinishedAt <= restores[1].StartedAt,
                $"恢复未严格串行：R1.FinishedAt={restores[0].FinishedAt:O}, R2.StartedAt={restores[1].StartedAt:O}");

            // 验证数据库库位与容器终态完全一致
            var locOuter = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var locInner = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            var locTarget = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            Assert.Equal(LocationStatus.Occupied, locOuter.Status);
            Assert.Equal(LocationStatus.Occupied, locInner.Status);
            Assert.Equal(LocationStatus.Free, locTarget.Status);

            var allContainers = await containers.ListAllAsync();
            var cOuter = Assert.Single(allContainers, c => c.Barcode == "CTN-E2E-OUTER");
            var cInner = Assert.Single(allContainers, c => c.Barcode == "CTN-E2E-INNER");
            Assert.Equal(ContainerStatus.InStock, cOuter.Status);
            Assert.Equal(locOuter.Id, cOuter.LocationId);
            Assert.Null(cOuter.StagingBufferId);
            Assert.Equal(ContainerStatus.InStock, cInner.Status);
            Assert.Equal(locInner.Id, cInner.LocationId);
            Assert.Null(cInner.StagingBufferId);
        }
    }

    [Fact]
    public async Task RealTcp_ConflictWait_IdleUnloadedShuttleImmediatelyYieldsAndUnblocksWorkingShuttle()
    {
        var ports = AllocateDistinctPorts(3);
        var cells = new List<LayoutCellDraft>
        {
            // 单层 3x5 完整联通窄通道布局：
            // Row 1: 输送线 (1,1) -- 入口割点 (1,2) | 充电桩入口割点 (1,3) -- 充电桩 (1,4) | (1,5) 空库位
            new(1, 1, 1, GridCellKind.Conveyor, Domain.Layout.GridDirection.East),
            new(1, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.South),
            new(1, 1, 3, GridCellKind.Aisle, Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.East),
            new(1, 1, 4, GridCellKind.ChargingStation, Domain.Layout.GridDirection.West),
            new(1, 1, 5, GridCellKind.Location, Domain.Layout.GridDirection.South),

            // Row 2: 窄通道主干（无并行绕行路）
            new(1, 2, 1, GridCellKind.Location, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 2, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 2, 3, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.East),
            new(1, 2, 4, GridCellKind.Aisle, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 2, 5, GridCellKind.Location, Domain.Layout.GridDirection.West | Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.South),

            // Row 3: 安全侧向缓冲格 (3,3) 与其余侧向叶库位
            new(1, 3, 1, GridCellKind.Location, Domain.Layout.GridDirection.North),
            new(1, 3, 2, GridCellKind.Location, Domain.Layout.GridDirection.North),
            new(1, 3, 3, GridCellKind.Buffer, Domain.Layout.GridDirection.North),
            new(1, 3, 4, GridCellKind.Location, Domain.Layout.GridDirection.North),
            new(1, 3, 5, GridCellKind.Location, Domain.Layout.GridDirection.North),
        };

        var draft = new LayoutDraft(
            "E2E窄通道即时让道仓",
            3,
            5,
            1,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 2, 1, 1, 90),
                new LayoutDeviceDraft("SHUTTLE-02", DeviceKind.Shuttle, ports[1], 2, 3, 1, 90),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[2], 1, 1, 1, null),
            ]);

        // 保持默认 WaitTimeoutSeconds = 60, RerouteLimit = 1
        await using var harness = await E2EHarness.StartAsync(draft, travelSecondsPerCell: 0.04);
        var stateStore = harness.Services.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        long moveTaskId;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-E2E-YLD", "即时让道移库物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C05-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-E2E-YLD", item.Id, 5, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            moveTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Move)).Single().Id;
        }
        harness.Engine.NotifyWakeup("e2e-immediate-yield");

        // 必须在远小于 60s（15s 内）自动完成让道并打通移库任务闭环
        await harness.WaitUntilAsync(
            async sp =>
            {
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var move = await tasks.GetByIdAsync(moveTaskId);
                return move?.Status == TransferTaskStatus.Completed;
            },
            timeout: TimeSpan.FromSeconds(15),
            describeOnTimeout: async sp =>
            {
                var tasks = sp.GetRequiredService<ITransferTaskRepository>();
                var all = await tasks.ListAllAsync();
                var s1 = stateStore.TryGet("SHUTTLE-01");
                var s2 = stateStore.TryGet("SHUTTLE-02");
                return $"S1=({s1?.State},{s1?.Position},loaded={s1?.IsLoaded}), S2=({s2?.State},{s2?.Position},loaded={s2?.IsLoaded}), Tasks=[{string.Join(", ", all.Select(t => $"{t.TaskNo}:{t.Type}={t.Status}(err={t.ErrorCode})"))}]";
            });
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"预期远小于 60s 内完成即时让道，实际耗时 {sw.Elapsed.TotalSeconds:F2}s");

        using (var verifyScope = harness.Services.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var moveTask = (await tasks.GetByIdAsync(moveTaskId))!;
            Assert.Equal(TransferTaskStatus.Completed, moveTask.Status);
            Assert.Equal(0, moveTask.RerouteCount);

            var yieldTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            Assert.Equal(TransferTaskStatus.Completed, yieldTask.Status);
            Assert.StartsWith("YLD-", yieldTask.TaskNo);
            Assert.Equal(100, yieldTask.Priority);
            Assert.Equal("SHUTTLE-02", yieldTask.OrderNo);
            Assert.Equal("R3-C03-L01", yieldTask.TargetCode);
        }

        var s2Final = stateStore.TryGet("SHUTTLE-02");
        Assert.NotNull(s2Final);
        Assert.Equal(new WcsDemo.Wcs.Topology.GridCoord(1, 3, 3), s2Final!.Position);
    }
}
