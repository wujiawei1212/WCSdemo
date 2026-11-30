using System.Net;
using System.Net.Sockets;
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

        public required ServiceProvider Services { get; init; }
        public required DeviceRegistry Registry { get; init; }
        public required DeviceTcpServer TcpServer { get; init; }
        public required FaultInjector FaultInjector { get; init; }
        public required WcsEngine Engine { get; init; }

        public static async Task<E2EHarness> StartAsync(
            LayoutDraft draft,
            double chargeRatePerSecond = 50,
            int failOnTaskNumber = 0)
        {
            var dbName = $"wcs-e2e-{Guid.NewGuid():N}";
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

            var sp = services.BuildServiceProvider();

            using (var scope = sp.CreateScope())
            {
                var layoutService = scope.ServiceProvider.GetRequiredService<ILayoutService>();
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                await layoutService.PublishAsync(draft, "e2e-seed");
                await settingsService.UpdateSimulationSettingAsync(
                    new SimulationSettingUpdate(
                        TravelSecondsPerCell: 0.04,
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
                        RerouteLimit: 1),
                    "e2e-seed");
            }

            var simLayout = ToSimulatorLayout(draft, chargeRatePerSecond, failOnTaskNumber);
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
                Services = sp,
                Registry = registry,
                TcpServer = tcpServer,
                FaultInjector = faultInjector,
                Engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>(),
            };

            harness._tickLoop = Task.Run(() => harness.RunSimulatorTickLoopAsync());
            await harness.Engine.StartAsync(CancellationToken.None);

            // 等待全部设备 TCP 建连并上报初始状态
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                var health = harness.Engine.GetHealthSnapshot();
                if (health.IsInitialized && health.ConnectedDeviceCount == health.TotalDeviceCount)
                {
                    using var checkScope = sp.CreateScope();
                    var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
                    var devs = await ctrl.ListDevicesAsync();
                    if (devs.All(d => d.IsConnected && d.State != DeviceRunState.Offline))
                        break;
                }
                await Task.Delay(25);
            }

            return harness;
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
                                TcpServer.SendToPort(binding.Port, envelope);
                        }
                    }

                    sinceHeartbeat += tick;
                    if (sinceHeartbeat >= TimeSpan.FromSeconds(1))
                    {
                        TcpServer.BroadcastHeartbeat();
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
            await TcpServer.DisposeAsync();
            await Services.DisposeAsync();
        }

        private static SimulatorLayout ToSimulatorLayout(
            LayoutDraft draft,
            double chargeRatePerSecond,
            int failOnTaskNumber)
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
                    TravelSecondsPerCell = 0.04,
                    ForkSecondsPerOperation = 0.04,
                    ConveyorSecondsPerSegment = 0.04,
                    LiftSecondsPerLayer = 0.04,
                    BatteryDrainPerCell = 0.2,
                    ForkBatteryDrain = 0.5,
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
            cells.Add(new LayoutCellDraft(layer, 3, 1, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East));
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
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[1], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, ports[2], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-02", DeviceKind.Lift, ports[3], 1, 4, 1, null),
            ]);
    }

    private static LayoutDraft CreateBlindAlleyDraft()
    {
        var ports = AllocateDistinctPorts(3);
        var cells = new List<LayoutCellDraft>
        {
            new(1, 1, 1, GridCellKind.HoistAccess, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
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
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, ports[2], 1, 1, 1, null),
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
}
