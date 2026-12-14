using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wcs.Tests;

public sealed class WcsEngineTests
{
    private sealed class FakeDeviceClientManager : IDeviceClientManager
    {
        private readonly TimeProvider _timeProvider;
        private readonly Channel<DeviceChannelEvent> _events = Channel.CreateUnbounded<DeviceChannelEvent>();
        private readonly ConcurrentDictionary<string, bool> _connected = new(StringComparer.OrdinalIgnoreCase);

        public FakeDeviceClientManager(TimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
        }

        public List<(string DeviceId, string CorrelationId, string Command, object Args)> SentTasks { get; } = [];
        public List<(string DeviceId, string CorrelationId)> SentClearFaults { get; } = [];
        public List<(string DeviceId, string CorrelationId)> SentStatusQueries { get; } = [];
        public List<string> SentResets { get; } = [];
        public List<(string DeviceId, DeviceState State, bool IsLoaded)> SentConveyorStates { get; } = [];
        public List<string> SentStopChargings { get; } = [];
        public Func<string, bool>? StopChargingResultOverride { get; set; }

        public ChannelReader<DeviceChannelEvent> Events => _events.Reader;

        public void PostWakeup(string reason) =>
            _events.Writer.TryWrite(new EngineWakeupEvent(reason, _timeProvider.GetUtcNow()));

        public Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken)
        {
            _connected.Clear();
            foreach (var ep in endpoints)
            {
                _connected[ep.DeviceId] = true;
                _events.Writer.TryWrite(new DeviceConnectedEvent(ep.DeviceId, _timeProvider.GetUtcNow()));
            }
            return Task.CompletedTask;
        }

        public Task<bool> SendTaskRequestAsync(
            string deviceId, string correlationId, string command, object args, CancellationToken cancellationToken)
        {
            SentTasks.Add((deviceId, correlationId, command, args));
            return Task.FromResult(true);
        }

        public Task<bool> SendClearFaultAsync(string deviceId, string correlationId, CancellationToken cancellationToken)
        {
            SentClearFaults.Add((deviceId, correlationId));
            return Task.FromResult(true);
        }

        public Task<bool> SendStatusQueryAsync(string deviceId, string correlationId, CancellationToken cancellationToken)
        {
            SentStatusQueries.Add((deviceId, correlationId));
            return Task.FromResult(true);
        }

        public Task<bool> SendResetDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            SentResets.Add(deviceId);
            return Task.FromResult(IsConnected(deviceId));
        }

        public Task<bool> SendSetConveyorStateAsync(
            string deviceId, DeviceState state, bool isLoaded, CancellationToken cancellationToken = default)
        {
            SentConveyorStates.Add((deviceId, state, isLoaded));
            return Task.FromResult(IsConnected(deviceId));
        }

        public Task<bool> SendStopChargingAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            SentStopChargings.Add(deviceId);
            if (StopChargingResultOverride is not null)
                return Task.FromResult(StopChargingResultOverride(deviceId));
            return Task.FromResult(IsConnected(deviceId));
        }

        public bool IsConnected(string deviceId) => _connected.TryGetValue(deviceId, out var ok) && ok;
        public int GetConnectedCount() => _connected.Values.Count(v => v);

        public void PushStatus(DeviceStatus status) =>
            _events.Writer.TryWrite(new DeviceStatusReportedEvent(status.DeviceId, status, _timeProvider.GetUtcNow()));

        public void PushAccepted(string deviceId, string correlationId) =>
            _events.Writer.TryWrite(new DeviceTaskAcceptedEvent(deviceId, correlationId, _timeProvider.GetUtcNow()));

        public void PushCompleted(string deviceId, string correlationId) =>
            _events.Writer.TryWrite(new DeviceTaskCompletedEvent(deviceId, correlationId, _timeProvider.GetUtcNow()));

        public void PushFailed(string deviceId, string correlationId, string errorCode, string message) =>
            _events.Writer.TryWrite(new DeviceTaskFailedEvent(deviceId, correlationId, errorCode, message, _timeProvider.GetUtcNow()));

        public void PushDisconnected(string deviceId, string reason)
        {
            _connected[deviceId] = false;
            _events.Writer.TryWrite(new DeviceDisconnectedEvent(deviceId, reason, _timeProvider.GetUtcNow()));
        }

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingNotifier : IWcsMonitorNotifier
    {
        public List<DeviceStatusChangedEvent> DeviceStatusChangedEvents { get; } = [];
        public List<TaskWaitingEvent> WaitingEvents { get; } = [];
        public List<TaskReroutedEvent> ReroutedEvents { get; } = [];
        public List<TaskTerminalEvent> CompletedEvents { get; } = [];
        public List<TaskTerminalEvent> FailedEvents { get; } = [];

        public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default)
        {
            DeviceStatusChangedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default)
        {
            CompletedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default)
        {
            FailedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default)
        {
            WaitingEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default)
        {
            ReroutedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static ServiceProvider BuildProvider(
        string dbName,
        TestTimeProvider time,
        FakeDeviceClientManager fakeClient,
        RecordingNotifier notifier,
        Action<Dictionary<string, string?>>? configure = null)
    {
        var dict = new Dictionary<string, string?>
        {
            ["Wcs:Enabled"] = "true",
            ["Wcs:ScheduleIntervalMs"] = "20",
            ["Wcs:StepTimeoutSeconds"] = "30",
            ["Wcs:SnapshotFlushIntervalSeconds"] = "5",
            ["Wcs:ReservationWindowAhead"] = "2",
        };
        configure?.Invoke(dict);

        var config = new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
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

        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(time));
        services.Replace(ServiceDescriptor.Singleton<IDeviceClientManager>(fakeClient));
        services.Replace(ServiceDescriptor.Singleton<IWcsMonitorNotifier>(notifier));

        return services.BuildServiceProvider();
    }

    private static async Task SeedLayoutAsync(IServiceProvider sp, bool twoShuttles = true)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("WCS单测仓", 3, 4, 2);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

            for (var col = 1; col <= 4; col++)
                await locations.AddRangeAsync([new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer)]);
        }

        await layouts.AddGridCellsAsync(cells);
        await layouts.AddChargingStationsAsync(
        [
            new ChargingStation(version.Id, "CHG-L01", 1, 1, 3),
            new ChargingStation(version.Id, "CHG-L02", 2, 1, 3),
        ]);
        await layouts.AddBufferPositionsAsync(
        [
            new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1),
            new BufferPosition(version.Id, "BUF-L2-R3-C3", 2, 3, 3, 1),
        ]);

        var devices = new List<DeviceInstance>
        {
            new(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        };
        if (twoShuttles)
            devices.Add(new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 2, 1, 80));

        await layouts.AddDeviceInstancesAsync(devices);
        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task InboundTask_DispatchesStepsAndCompletesCallback()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        // 先创建入库任务
        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-E1", "引擎测试物料", "1x1");
            var order = await inbound.CreateAsync("IN-ENG-1", [new OrderLineInput(item.Id, 10)]);
            await inbound.ReceiveAsync(order.OrderNo);
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        using var runCts = new CancellationTokenSource();
        var engineTask = engine.StartAsync(runCts.Token);

        // 上报全部设备上线初始状态
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85));
        fake.PostWakeup("seed");

        // 自动驱动 Fake 响应收到的每条命令直到任务完成
        var handledCount = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handledCount < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handledCount++];
                fake.PushAccepted(devId, corr);

                if (devId == "SHUTTLE-01")
                {
                    var loaded = cmd == DeviceCommands.Fetch ? true
                        : cmd == DeviceCommands.Store ? false
                        : (bool?)null;
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : 1;
                    var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(row, col, 1), 84,
                        IsLoaded: loaded ?? (cmd != DeviceCommands.MoveTo)));
                }

                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(25);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var inbound = verifyScope.ServiceProvider.GetRequiredService<IInboundService>();
            var finished = await tasks.GetByIdAsync(taskId);
            Assert.Equal(TransferTaskStatus.Completed, finished!.Status);
            var order = await inbound.GetByNoAsync("IN-ENG-1");
            Assert.Equal(InboundOrderStatus.Completed, order!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
        await engineTask;
    }

    [Fact]
    public async Task StepTimeoutAndRequeue_MarksFailedAndRestartsMoveOrder()
    {
        var dbName = $"wcs-timeout-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long moveTaskId;
        string moveOrderNo;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-M1", "移库测试物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-M1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            moveOrderNo = order.OrderNo;
            moveTaskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("dispatch");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(fake.SentTasks);

        // 不回报任何完成，直接推进时间 31 秒触发步骤超时
        time.Advance(TimeSpan.FromSeconds(31));
        fake.PostWakeup("timeout-check");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != moveTaskId))
            await Task.Delay(20);

        Assert.Contains(notifier.FailedEvents, e => e.TaskId == moveTaskId && e.ErrorCode == "STEP_TIMEOUT");

        // 通过 WcsControlService 重新下发失败任务，校验 MoveOrder 恢复 Executing
        using (var ctrlScope = sp.CreateScope())
        {
            var ctrl = ctrlScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var requeued = await ctrl.RequeueTaskAsync(moveTaskId, "admin");
            Assert.Equal(TransferTaskStatus.Queued, requeued.Status);

            var moveOrders = ctrlScope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var order = await moveOrders.GetByNoAsync(moveOrderNo);
            Assert.Equal(MoveOrderStatus.Executing, order!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WaitTimeout60s_ReleasesWindowAndReroutesAroundBlocker()
    {
        var dbName = $"wcs-reroute-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-RR-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R3-C04-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85));
        fake.PostWakeup("reroute-start");

        // 等待第 1 步 MoveTo(2,2) 下发（初始前瞻窗口占 (2,2),(2,3)，尚未占 (2,4)）
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.Single(fake.SentTasks);

        // SHUTTLE-02 此时停靠在 (2,4,1) 上，阻挡 SHUTTLE-01 后续第 2 排窗口
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 1), 85));

        var step1 = fake.SentTasks[0];
        fake.PushAccepted(step1.DeviceId, step1.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 84));
        fake.PushCompleted(step1.DeviceId, step1.CorrelationId);

        // 等待触发窗口冲突通知 TaskWaitingEvent
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61 秒触发改道，绕行第 2/3 排并成功推送 TaskReroutedEvent
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("reroute-tick");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);

        var reroute = Assert.Single(notifier.ReroutedEvents);
        Assert.True(reroute.Succeeded);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RestartRecovery_FailsInFlightStepAndResumesFromReportedLoadedPosition()
    {
        var dbName = $"wcs-recovery-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        long oldStepId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-R1", "恢复测试物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc3 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-R1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc3.Id, "op");
            var task = (await tasks.ListAllAsync()).Single();
            task.Start();
            await db.SaveChangesAsync();
            taskId = task.Id;

            var oldStep = new TaskStep(task.Id, "SHUTTLE-01", DeviceCommands.Fetch, "{}", 0, null, 2, 1, 1, 2, 1, 1);
            oldStep.Dispatch();
            await steps.AddAsync(oldStep);
            await db.SaveChangesAsync();
            oldStepId = oldStep.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 重启后实报已在 (2,1,1) 且已载货，应跳过 Fetch 直接移动放货
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        fake.PostWakeup("recovery");

        var handled = 0;
        var currentPos = new Position(2, 1, 1);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    currentPos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, currentPos, 84, IsLoaded: true));
                }
                else if (cmd == DeviceCommands.Store)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, currentPos, 84, IsLoaded: false));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.DoesNotContain(fake.SentTasks, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(fake.SentTasks, s => s.Command == DeviceCommands.Store);

        using (var verifyScope = sp.CreateScope())
        {
            var stepRepo = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var allSteps = await stepRepo.ListByTaskAsync(taskId);
            var failedOld = Assert.Single(allSteps, s => s.Id == oldStepId);
            Assert.Equal(TaskStepStatus.Failed, failedOld.Status);
            Assert.Equal("WCS_RESTART", failedOld.ErrorCode);
            Assert.Contains(allSteps, s => s.SegmentIndex >= 1 && s.Status == TaskStepStatus.Completed);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerMove_CallsLiftToSourceAndExposesControlServiceViews()
    {
        var dbName = $"wcs-crosslayer-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-C1", "跨层测试物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L02"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-C1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engineControl = sp.GetRequiredService<IWcsEngineControl>();
        var engine = (WcsEngine)engineControl;
        await engine.StartAsync(CancellationToken.None);

        // LIFT-01 初始停在 2 层，LIFT-02 停在 1 层，SHUTTLE-01 在 1 层 (2,1,1) -> 需先呼叫 LIFT-01 到 1 层
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("crosslayer-start");

        var handled = 0;
        var shuttlePos = new Position(2, 1, 1);
        var shuttleLoaded = false;
        var shuttleInHoist = false;
        string? hoistId = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);

                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttleInHoist)
                    {
                        shuttlePos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus(
                            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                            shuttlePos, 84, IsLoaded: shuttleLoaded, InHoist: true, HoistId: hoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.Fetch)
                    {
                        shuttleLoaded = true;
                    }
                    else if (cmd == DeviceCommands.Store)
                    {
                        shuttleLoaded = false;
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttleInHoist = true;
                        hoistId = json.GetProperty("hoistId").GetString();
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttleInHoist = false;
                        hoistId = null;
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }

                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        shuttlePos, 84, IsLoaded: shuttleLoaded, InHoist: shuttleInHoist, HoistId: hoistId));
                }

                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.Contains(fake.SentTasks, s => s.DeviceId == "LIFT-01" && s.Command == DeviceCommands.MoveTo);
        Assert.Contains(fake.SentTasks, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.EnterHoist);
        Assert.Contains(fake.SentTasks, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.ExitHoist);

        using (var ctrlScope = sp.CreateScope())
        {
            var ctrl = ctrlScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var devices = await ctrl.ListDevicesAsync();
            Assert.Equal(4, devices.Count);

            var shuttleDto = await ctrl.GetDeviceAsync("SHUTTLE-01");
            Assert.Equal(2, shuttleDto.Layer);

            await ctrl.QueryStatusAsync("SHUTTLE-01");
            await ctrl.ClearFaultAsync("SHUTTLE-01", "tester");
            Assert.Single(fake.SentStatusQueries, q => q.DeviceId == "SHUTTLE-01");
            Assert.Single(fake.SentClearFaults, c => c.DeviceId == "SHUTTLE-01");

            var health = engineControl.GetHealthSnapshot();
            Assert.True(health.Enabled);
            Assert.True(health.IsInitialized);
            Assert.Equal(4, health.TotalDeviceCount);
            Assert.Equal(0, health.ActiveTaskCount);
        }

        await engine.StopAsync(CancellationToken.None);

        // 验证停机时强刷状态快照到数据库
        using (var snapScope = sp.CreateScope())
        {
            var snapRepo = snapScope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var snaps = await snapRepo.ListAsync();
            Assert.Equal(4, snaps.Count);
        }
    }

    [Fact]
    public async Task ControlService_RequeueGuardsAndDisabledEngine_BehaveAsExpected()
    {
        var dbName = $"wcs-ctrl-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier, dict => dict["Wcs:Enabled"] = "false");
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engineControl = sp.GetRequiredService<IWcsEngineControl>();
        var engine = (WcsEngine)engineControl;
        await engine.StartAsync(CancellationToken.None);
        var health = engineControl.GetHealthSnapshot();
        Assert.False(health.Enabled);
        Assert.False(health.IsInitialized);
        await engine.StopAsync(CancellationToken.None);

        long cancelledTaskId;
        long restoreBlockedTaskId;
        long targetLocId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var targetLoc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            targetLoc.Occupy();
            targetLocId = targetLoc.Id;

            var cancelled = new TransferTask("TSK-CANC-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C02-L01", "IN-CANC");
            cancelled.Fail("ORDER_CANCELLED");
            await tasks.AddAsync(cancelled);

            var blocked = new TransferTask("TSK-RST-1", TransferTaskType.Restore, 70, "BUF-L1-R3-C3", "R2-C01-L01", "RST-1");
            blocked.Fail("RESTORE_BLOCKED");
            await tasks.AddAsync(blocked);

            await db.SaveChangesAsync();
            cancelledTaskId = cancelled.Id;
            restoreBlockedTaskId = blocked.Id;
        }

        using (var ctrlScope = sp.CreateScope())
        {
            var ctrl = ctrlScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var locations = ctrlScope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var db = ctrlScope.ServiceProvider.GetRequiredService<WcsDbContext>();

            await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.RequeueTaskAsync(cancelledTaskId, "admin"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ctrl.RequeueTaskAsync(restoreBlockedTaskId, "admin"));

            var loc = (await locations.GetByIdAsync(targetLocId))!;
            loc.Release();
            await db.SaveChangesAsync();

            var requeued = await ctrl.RequeueTaskAsync(restoreBlockedTaskId, "admin");
            Assert.Equal(TransferTaskStatus.Queued, requeued.Status);

            var updatedLoc = (await locations.GetByIdAsync(targetLocId))!;
            Assert.Equal(LocationStatus.Locked, updatedLoc.Status);
            Assert.Empty(ctrl.ListReservations());
        }
    }

    [Fact]
    public async Task FaultDuringHoistTransfer_LeavesZeroReservationsForShuttle()
    {
        var dbName = $"wcs-hoist-fault-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-HF1", "提升机故障物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L02"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-HF1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("start");

        // 推进直到派发出 EnterHoist
        var handled = 0;
        var pos = new Position(2, 1, 1);
        var loaded = false;
        (string DeviceId, string CorrelationId, string Command, object Args)? enterCmd = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline && enterCmd is null)
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.Command == DeviceCommands.EnterHoist)
                {
                    enterCmd = sent;
                    break;
                }

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.Command == DeviceCommands.Fetch)
                    loaded = true;
                else if (sent.Command == DeviceCommands.MoveTo)
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);

                fake.PushStatus(new DeviceStatus(sent.DeviceId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded));
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }

        Assert.NotNull(enterCmd);

        // 在 HoistTransferStage 阶段发生设备故障，且未在轿厢内
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault, pos, 84, IsLoaded: true));
        fake.PushFailed("SHUTTLE-01", enterCmd.Value.CorrelationId, "MOTOR_FAULT", "驱动故障");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != taskId))
            await Task.Delay(20);

        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskId && e.ErrorCode == "MOTOR_FAULT");
        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            Assert.DoesNotContain(ctrl.ListReservations(), r => r.DeviceId == "SHUTTLE-01");
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StatusReportInHoistBeforeEnterHoistCompleted_PreservesTargetHoistAccessWindow()
    {
        var dbName = $"wcs-inhoist-race-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-IR1", "轿厢竞态物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L02"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-IR1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("start");

        var handled = 0;
        var pos = new Position(2, 1, 1);
        var loaded = false;
        (string DeviceId, string CorrelationId, string Command, object Args)? enterCmd = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline && enterCmd is null)
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.Command == DeviceCommands.EnterHoist)
                {
                    enterCmd = sent;
                    break;
                }

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.Command == DeviceCommands.Fetch)
                    loaded = true;
                else if (sent.Command == DeviceCommands.MoveTo)
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);

                fake.PushStatus(new DeviceStatus(sent.DeviceId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded));
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }

        Assert.NotNull(enterCmd);
        fake.PushAccepted(enterCmd.Value.DeviceId, enterCmd.Value.CorrelationId);

        // TaskCompleted(EnterHoist) 到达前，先上报 InHoist = true 状态
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy,
            new Position(1, 1, 1), 84, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PostWakeup("status-before-complete");

        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !(await ctrl.GetDeviceAsync("SHUTTLE-01")).InHoist)
                await Task.Delay(20);

            var res = ctrl.ListReservations();
            Assert.Contains(res, r => r.DeviceId == "SHUTTLE-01" && r.ResourceKey == "HoistCabin(LIFT-01)");
        }

        // 完成 EnterHoist，等待下发 LIFT-01 MoveTo(layer=2) 后再上报一次 InHoist=true，校验目标层外侧出梯格窗口与井道口不被误清
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 84, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted(enterCmd.Value.DeviceId, enterCmd.Value.CorrelationId);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);

        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 84, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PostWakeup("status-during-lift-move");
        await Task.Delay(50);

        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var res = ctrl.ListReservations();
            Assert.Contains(res, r => r.DeviceId == "SHUTTLE-01" && r.ResourceKey is "Cell(2,1,2)" or "Cell(2,2,1)");
            Assert.Contains(res, r => r.DeviceId == "SHUTTLE-01" && r.ResourceKey == "HoistAccess(LIFT-01,2)");
            Assert.Contains(res, r => r.DeviceId == "SHUTTLE-01" && r.ResourceKey == "HoistCabin(LIFT-01)");
        }

        var shuttleInHoist = true;
        string? hoistId = "LIFT-01";
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttleInHoist)
                    {
                        pos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded, InHoist: true, HoistId: hoistId));
                    }
                }
                else
                {
                    if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttleInHoist = false;
                        hoistId = null;
                        pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                    }
                    else if (cmd == DeviceCommands.MoveTo)
                    {
                        pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                    }
                    else if (cmd == DeviceCommands.Store)
                    {
                        loaded = false;
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded, InHoist: shuttleInHoist, HoistId: hoistId));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoQueuedInboundTasks_DoNotDoubleDispatchSharedConveyor()
    {
        var dbName = $"wcs-conveyor-guard-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();

            var item1 = await items.CreateAsync("SKU-C1", "物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-C2", "物料2", "1x1");
            var order = await inbound.CreateAsync("IN-CONV-2", [new OrderLineInput(item1.Id, 5), new OrderLineInput(item2.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PostWakeup("start-two");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        // 再触发一次调度周期（仍未完成首条输送线指令，且未上报 Busy），不应重复向 CONVEYOR-01 下发第二条
        time.Advance(TimeSpan.FromMilliseconds(50));
        fake.PostWakeup("tick-while-inflight");
        await Task.Delay(60);

        Assert.Single(fake.SentTasks);
        var first = fake.SentTasks[0];
        Assert.Equal("CONVEYOR-01", first.DeviceId);
        Assert.Equal(DeviceCommands.Transfer, first.Command);

        // 完成首条输送线指令后，首单尚未被穿梭车取走货物，仍持有 ConveyorPort 独占锁，第二单不得重复下发 CONVEYOR-01
        fake.PushAccepted(first.DeviceId, first.CorrelationId);
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));
        fake.PushCompleted(first.DeviceId, first.CorrelationId);

        // 驱动首单穿梭车前往输送线格 (3,1,1) 并完成 Fetch，释放 ConveyorPort(CONVEYOR-01) 后第二单才能派发
        var handled = 1;
        var fetchedFirst = false;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer) < 2)
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                if (devId == "CONVEYOR-01")
                    continue;

                if (!fetchedFirst)
                {
                    Assert.Equal(1, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));
                }

                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : 3;
                var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
                if (cmd == DeviceCommands.Fetch)
                {
                    fetchedFirst = true;
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
                }
                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, new Position(row, col, 1), 84, IsLoaded: fetchedFirst));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.True(fetchedFirst);
        Assert.Equal(2, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RestartRecovery_WaitsForShuttleReportBeforeClearingRecoveryPending()
    {
        var dbName = $"wcs-rec-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-RW-1", TransferTaskType.LeaveCharger, 90, "R1-C03-L01", "R3-C03-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 仅非穿梭车先上报，SHUTTLE-01 尚未上报且未超 2 秒，应保留恢复等待而不放行新任务
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PostWakeup("partial-report");
        await Task.Delay(60);

        Assert.Empty(fake.SentTasks);

        // SHUTTLE-01 上报后立即恢复完成并开始派发排队任务
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 3, 1), 95));
        fake.PostWakeup("shuttle-reported");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.NotEmpty(fake.SentTasks);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerInbound_WaitsWhenHoistCabinIsHeldByAnotherShuttle()
    {
        var dbName = $"wcs-cabin-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long moveTaskId;
        long inboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-CW1", "轿厢互斥物料", "1x1");
            // 禁用 1 层其余库位，确保入库单自动分配到 2 层库位从而触发跨层乘梯，同时保持 1 层通道可通行
            foreach (var col in new[] { 2, 3, 4 })
            {
                var l1 = (await locations.GetByCodeAsync($"R2-C{col:D2}-L01"))!;
                l1.Disable();
            }
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C01-L02"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-CW1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            moveTaskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 让 LIFT-02 处于故障态，确保跨层入库也选用 LIFT-01
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Fault, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("start-move");

        // 推进 SHUTTLE-01 进入 LIFT-01 轿厢并停在 Lift MoveTo 在途态（此时 Cell(1,1,1) 已释放而 HoistCabin(LIFT-01) 被 SHUTTLE-01 持有）
        var handled = 0;
        var pos1 = new Position(2, 1, 1);
        var loaded1 = false;
        var inHoist1 = false;
        string? hoist1 = null;
        (string DeviceId, string CorrelationId, string Command, object Args)? liftMoveCmd = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && liftMoveCmd is null)
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.DeviceId == "LIFT-01" && sent.Command == DeviceCommands.MoveTo)
                {
                    liftMoveCmd = sent;
                    break;
                }

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.Command == DeviceCommands.Fetch)
                    loaded1 = true;
                else if (sent.Command == DeviceCommands.MoveTo)
                    pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                else if (sent.Command == DeviceCommands.EnterHoist)
                {
                    inHoist1 = true;
                    hoist1 = "LIFT-01";
                }

                fake.PushStatus(new DeviceStatus(sent.DeviceId, DeviceType.Shuttle, DeviceState.Idle, pos1, 84, IsLoaded: loaded1, InHoist: inHoist1, HoistId: hoist1));
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }
        Assert.NotNull(liftMoveCmd);
        // 保持 LIFT-01 空闲上报，使其在 HoistTransferStage 命中的是 HoistCabin(LIFT-01) 互斥等待
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));

        // 创建 2 层跨层入库任务，驱动 SHUTTLE-02 在 1 层输送线取货并抵达 LIFT-01 井道口，验证其等待 HoistCabin(LIFT-01)
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var item = (await items.ListAsync()).Single();
            var order = await inbound.CreateAsync("IN-CW-1", [new OrderLineInput(item.Id, 2)]);
            await inbound.ReceiveAsync(order.OrderNo);
            inboundTaskId = (await tasks.ListAllAsync()).Single(t => t.Id != moveTaskId).Id;
        }
        fake.PostWakeup("start-inbound");

        var pos2 = new Position(3, 2, 1);
        var loaded2 = false;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(w => w.TaskId == inboundTaskId
                && (w.ResourceKey == "HoistCabin(LIFT-01)" || w.ResourceKey == "HoistOccupiedByShuttle(LIFT-01)")))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "CONVEYOR-01")
                {
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));
                }
                else if (devId == "SHUTTLE-02")
                {
                    if (cmd == DeviceCommands.MoveTo)
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    else if (cmd == DeviceCommands.Fetch)
                    {
                        loaded2 = true;
                        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos2, 84, IsLoaded: loaded2));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.WaitingEvents, w => w.TaskId == inboundTaskId
            && (w.ResourceKey == "HoistCabin(LIFT-01)" || w.ResourceKey == "HoistOccupiedByShuttle(LIFT-01)"));
        Assert.DoesNotContain(fake.SentTasks.Skip(handled), s => s.DeviceId == "LIFT-01");

        // 放行 LIFT-01 完成 SHUTTLE-01 跨层并释放 HoistCabin，之后入库任务应继续乘梯上 2 层并完成
        fake.PushAccepted(liftMoveCmd.Value.DeviceId, liftMoveCmd.Value.CorrelationId);
        pos1 = new Position(1, 1, 2);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 84, IsLoaded: loaded1, InHoist: true, HoistId: hoist1));
        fake.PushCompleted(liftMoveCmd.Value.DeviceId, liftMoveCmd.Value.CorrelationId);

        var inHoist2 = false;
        string? hoist2 = null;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && (notifier.CompletedEvents.All(e => e.TaskId != moveTaskId)
                || notifier.CompletedEvents.All(e => e.TaskId != inboundTaskId)))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (inHoist1)
                    {
                        pos1 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 84, IsLoaded: loaded1, InHoist: true, HoistId: hoist1));
                    }
                    if (inHoist2)
                    {
                        pos2 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, pos2, 84, IsLoaded: loaded2, InHoist: true, HoistId: hoist2));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.ExitHoist)
                    {
                        inHoist1 = false;
                        hoist1 = null;
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    }
                    else if (cmd == DeviceCommands.MoveTo)
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    else if (cmd == DeviceCommands.Store)
                        loaded1 = false;
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos1, 84, IsLoaded: loaded1, InHoist: inHoist1, HoistId: hoist1));
                }
                else if (devId == "SHUTTLE-02")
                {
                    if (cmd == DeviceCommands.EnterHoist)
                    {
                        inHoist2 = true;
                        hoist2 = "LIFT-01";
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        inHoist2 = false;
                        hoist2 = null;
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    }
                    else if (cmd == DeviceCommands.MoveTo)
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    else if (cmd == DeviceCommands.Fetch)
                        loaded2 = true;
                    else if (cmd == DeviceCommands.Store)
                        loaded2 = false;
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos2, 84, IsLoaded: loaded2, InHoist: inHoist2, HoistId: hoist2));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == moveTaskId);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == inboundTaskId);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PostFetchInHoistFault_ClearFaultAndRequeue_RetainsCabinResumesWithoutRefetchAndCompletes()
    {
        var dbName = $"wcs-postfetch-requeue-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-PF1", "载货轿厢重发物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L02"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-PF1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 近在 1 层取货后乘 LIFT-01 升至 2 层；SHUTTLE-02 在 1 层空闲备用
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("start");

        var handled = 0;
        var pos = new Position(2, 1, 1);
        var loaded = false;
        var inHoist = false;
        string? hoistId = null;
        (string DeviceId, string CorrelationId, string Command, object Args)? exitCmd = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (DateTime.UtcNow < deadline && exitCmd is null)
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.Command == DeviceCommands.ExitHoist)
                {
                    exitCmd = sent;
                    break;
                }

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.DeviceId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (inHoist)
                    {
                        pos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded, InHoist: true, HoistId: hoistId));
                    }
                }
                else
                {
                    if (sent.Command == DeviceCommands.Fetch)
                        loaded = true;
                    else if (sent.Command == DeviceCommands.MoveTo)
                        pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                    else if (sent.Command == DeviceCommands.EnterHoist)
                    {
                        inHoist = true;
                        hoistId = json.GetProperty("hoistId").GetString();
                    }

                    fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded, InHoist: inHoist, HoistId: hoistId));
                }

                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }
        Assert.NotNull(exitCmd);

        // SHUTTLE-01 在 2 层轿厢内发生故障并上报步骤失败
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault,
            new Position(1, 1, 2), 84, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PushFailed("SHUTTLE-01", exitCmd.Value.CorrelationId, "DOOR_FAULT", "轿厢门故障");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != taskId))
            await Task.Delay(20);

        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskId && e.ErrorCode == "DOOR_FAULT");

        int maxSegmentBeforeRequeue;
        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();

            // 故障仍留在轿厢内时，必须保留 HoistCabin(LIFT-01) 保护
            Assert.Contains(ctrl.ListReservations(), r =>
                r.DeviceId == "SHUTTLE-01" && r.ResourceKey == "HoistCabin(LIFT-01)");

            maxSegmentBeforeRequeue = (await stepRepo.ListByTaskAsync(taskId)).Max(s => s.SegmentIndex);

            // 先重发任务（此时 SHUTTLE-01 仍在故障且载货在轿厢），绝不能降级分配给 SHUTTLE-02
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }

        var sentCountWhileFaulted = fake.SentTasks.Count;
        fake.PostWakeup("requeue-while-faulted");
        await Task.Delay(80);
        Assert.Equal(sentCountWhileFaulted, fake.SentTasks.Count);

        // 人工清故障并上报 SHUTTLE-01 恢复 Idle（仍保持 IsLoaded=true, InHoist=true）
        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 2), 84, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PostWakeup("resume-after-clearfault");

        // 应直接从 ExitHoist -> Move -> Store 恢复并完成，不重复 Fetch
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (cmd == DeviceCommands.ExitHoist)
                {
                    inHoist = false;
                    hoistId = null;
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                }
                else if (cmd == DeviceCommands.MoveTo)
                {
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                }
                else if (cmd == DeviceCommands.Store)
                {
                    loaded = false;
                }
                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded, InHoist: inHoist, HoistId: hoistId));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        var resumedCommands = fake.SentTasks.Skip(sentCountWhileFaulted).ToList();
        Assert.DoesNotContain(resumedCommands, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(resumedCommands, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.ExitHoist);
        Assert.Contains(resumedCommands, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.Store);

        using (var verifyScope = sp.CreateScope())
        {
            var ctrl = verifyScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var stepRepo = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var steps = await stepRepo.ListByTaskAsync(taskId);
            Assert.Contains(steps, s => s.SegmentIndex == maxSegmentBeforeRequeue + 1 && s.Command == DeviceCommands.ExitHoist);
            Assert.Contains(steps, s => s.SegmentIndex > maxSegmentBeforeRequeue && s.Command == DeviceCommands.Store && s.Status == TaskStepStatus.Completed);
            Assert.DoesNotContain(ctrl.ListReservations(), r => r.ResourceKey == "HoistCabin(LIFT-01)");
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RestartRecovery_WaitsPastTwoSecondsUntilAssignedShuttleReportsLiveState()
    {
        var dbName = $"wcs-rec-late-shuttle-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-RL1", "延迟上报恢复物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc3 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-RL1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc3.Id, "op");
            var task = (await tasks.ListAllAsync()).Single();
            task.Start();
            await db.SaveChangesAsync();
            taskId = task.Id;

            var oldStep = new TaskStep(task.Id, "SHUTTLE-01", DeviceCommands.Fetch, "{}", 0, null, 2, 1, 1, 2, 1, 1);
            oldStep.Dispatch();
            await steps.AddAsync(oldStep);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // 模拟 SHUTTLE-01 尚未上线（断开），其余设备均已连接并上报，且时间已超过 2 秒恢复等待窗
        fake.PushDisconnected("SHUTTLE-01", "booting");
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PostWakeup("others-reported");

        using (var checkScope = sp.CreateScope())
        {
            var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var reportDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < reportDeadline)
            {
                var devs = await ctrl.ListDevicesAsync();
                if (devs.Where(d => d.DeviceId != "SHUTTLE-01").All(d => d.IsConnected && d.State == DeviceRunState.Idle)
                    && devs.Single(d => d.DeviceId == "SHUTTLE-01") is { IsConnected: false })
                {
                    break;
                }
                await Task.Delay(15);
            }
        }

        time.Advance(TimeSpan.FromSeconds(5));
        fake.PostWakeup("past-two-seconds");
        await Task.Delay(80);

        // 在 SHUTTLE-01 上报真实状态前不得按初始状态误规划（不能提前派发或标记失败）
        Assert.Empty(fake.SentTasks);
        Assert.Empty(notifier.FailedEvents);

        // SHUTTLE-01 上线并上报真实位置 (2,2,1) 且已载货，应从当前点直接移动放货（无 Fetch）
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85, IsLoaded: true));
        fake.PostWakeup("shuttle-live-report");

        var handled = 0;
        var currentPos = new Position(2, 2, 1);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    currentPos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, currentPos, 84, IsLoaded: true));
                }
                else if (cmd == DeviceCommands.Store)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, currentPos, 84, IsLoaded: false));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.DoesNotContain(fake.SentTasks, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(fake.SentTasks, s => s.Command == DeviceCommands.MoveTo);
        Assert.Contains(fake.SentTasks, s => s.Command == DeviceCommands.Store);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PostFetchOutOfHoistFault_ClearFaultAndRequeue_ResumesWithoutRefetchAndIncrementsSegmentIndex()
    {
        var dbName = $"wcs-postfetch-nohoist-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-PF2", "同层载货重发物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc3 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-PF2", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc3.Id, "op");
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("start");

        // 完成 Fetch 后，在 MoveTo(2,2,1) 阶段故障（IsLoaded=true, InHoist=false）
        var handled = 0;
        (string DeviceId, string CorrelationId, string Command, object Args)? moveCmd = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && moveCmd is null)
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.Command == DeviceCommands.MoveTo)
                {
                    moveCmd = sent;
                    break;
                }
                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }
        Assert.NotNull(moveCmd);

        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PushFailed("SHUTTLE-01", moveCmd.Value.CorrelationId, "DRIVE_FAULT", "行驶故障");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != taskId))
            await Task.Delay(20);

        int maxSegmentBeforeRequeue;
        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            maxSegmentBeforeRequeue = (await stepRepo.ListByTaskAsync(taskId)).Max(s => s.SegmentIndex);

            await ctrl.RequeueTaskAsync(taskId, "admin");
        }

        // SHUTTLE-01 仍故障且载货，不得把任务改派给空闲的 SHUTTLE-02
        var sentBeforeClear = fake.SentTasks.Count;
        fake.PostWakeup("requeue-before-clear");
        await Task.Delay(80);
        Assert.Equal(sentBeforeClear, fake.SentTasks.Count);

        using (var scope = sp.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PostWakeup("resume");

        var pos = new Position(2, 1, 1);
        var loaded = true;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                }
                else if (cmd == DeviceCommands.Store)
                {
                    loaded = false;
                }
                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: loaded));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        var resumedCommands = fake.SentTasks.Skip(sentBeforeClear).ToList();
        Assert.DoesNotContain(resumedCommands, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(resumedCommands, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.Store);

        using (var verifyScope = sp.CreateScope())
        {
            var stepRepo = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var steps = await stepRepo.ListByTaskAsync(taskId);
            Assert.Contains(steps, s => s.SegmentIndex == maxSegmentBeforeRequeue + 1);
            Assert.Contains(steps, s => s.SegmentIndex > maxSegmentBeforeRequeue && s.Command == DeviceCommands.Store && s.Status == TaskStepStatus.Completed);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RequeuedTask_AfterRestartBeforePriorShuttleReports_WaitsForPriorShuttleWhenSnapshotShowsLoaded()
    {
        var dbName = $"wcs-requeue-snap-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var snapshots = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-SNAP-1", "快照恢复物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc3 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-SNAP-1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc3.Id, "op");
            var task = (await tasks.ListAllAsync()).Single();
            taskId = task.Id;

            // 历史步骤表明 SHUTTLE-01 曾执行取货；任务已人工重发回 Queued
            var prevFetch = new TaskStep(task.Id, "SHUTTLE-01", DeviceCommands.Fetch, "{}", 0, null, 2, 1, 1, 2, 1, 1);
            prevFetch.Dispatch();
            prevFetch.Accept();
            prevFetch.Start();
            prevFetch.Complete();
            await steps.AddAsync(prevFetch);

            // WCS 重启前的持久化快照记录 SHUTTLE-01 处于载货态
            var snap = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
            snap.Update(DeviceRunState.Idle, 85, 2, 1, 1, isLoaded: true, inHoist: false, hoistId: null);
            await snapshots.UpsertAsync(snap);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // 先让其他设备与 SHUTTLE-02 上报，故意让 SHUTTLE-01 保持尚未实报状态，并推进超过 2 秒绕过初始恢复宽限期
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 88));
        fake.PushDisconnected("SHUTTLE-01", "SIM_NOT_READY");
        fake.PostWakeup("others-reported");

        using (var checkScope = sp.CreateScope())
        {
            var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var reportDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < reportDeadline)
            {
                var devs = await ctrl.ListDevicesAsync();
                if (devs.Where(d => d.DeviceId != "SHUTTLE-01").All(d => d.IsConnected && d.State == DeviceRunState.Idle)
                    && devs.Single(d => d.DeviceId == "SHUTTLE-01") is { IsConnected: false })
                {
                    break;
                }
                await Task.Delay(15);
            }
        }

        // 推进超过 SnapshotFlushIntervalSeconds (5s) 与 2s 初始恢复宽限期，验证定期刷库不会用未实报占位覆盖持久化载货快照
        time.Advance(TimeSpan.FromSeconds(6));
        fake.PostWakeup("tick-flush-before-prior-report");
        await Task.Delay(120);
        fake.PostWakeup("tick-dispatch-after-flush");
        await Task.Delay(120);

        using (var snapCheckScope = sp.CreateScope())
        {
            var snapRepo = snapCheckScope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var persisted = await snapRepo.GetAsync("SHUTTLE-01");
            Assert.NotNull(persisted);
            Assert.True(persisted.IsLoaded);
        }

        // 严禁在 SHUTTLE-01 未实报且持久化快照显示已载货时误派给 SHUTTLE-02
        Assert.DoesNotContain(fake.SentTasks, s => s.DeviceId == "SHUTTLE-02");

        // 现在让 SHUTTLE-01 重连并实报其已载货状态，应由 SHUTTLE-01 跳过 Fetch 直接移动并放货完成
        await fake.SyncDevicesAsync(
        [
            new DeviceEndpoint("CONVEYOR-01", DeviceKind.Conveyor, 5201),
            new DeviceEndpoint("LIFT-01", DeviceKind.Lift, 5301),
            new DeviceEndpoint("LIFT-02", DeviceKind.Lift, 5302),
            new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, 5101),
            new DeviceEndpoint("SHUTTLE-02", DeviceKind.Shuttle, 5102),
        ], CancellationToken.None);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        fake.PostWakeup("prior-reconnected");

        var handled = 0;
        var pos = new Position(2, 1, 1);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: true));
                }
                else if (cmd == DeviceCommands.Store)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: false));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.DoesNotContain(fake.SentTasks, s => s.DeviceId == "SHUTTLE-02");
        Assert.DoesNotContain(fake.SentTasks, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(fake.SentTasks, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.Store);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StopAsync_BeforeUnreportedShuttleReports_PreservesPersistedLoadedSnapshot()
    {
        var dbName = $"wcs-stop-preserve-snap-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var snapshots = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var snap = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
            snap.Update(DeviceRunState.Idle, 85, 2, 1, 1, isLoaded: true, inHoist: false, hoistId: null);
            await snapshots.UpsertAsync(snap);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 88));
        fake.PushDisconnected("SHUTTLE-01", "SIM_NOT_READY");
        fake.PostWakeup("others-reported");

        using (var checkScope = sp.CreateScope())
        {
            var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var reportDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < reportDeadline)
            {
                var devs = await ctrl.ListDevicesAsync();
                if (devs.Where(d => d.DeviceId != "SHUTTLE-01").All(d => d.IsConnected && d.State == DeviceRunState.Idle)
                    && devs.Single(d => d.DeviceId == "SHUTTLE-01") is { IsConnected: false })
                {
                    break;
                }
                await Task.Delay(15);
            }
        }

        // 在 SHUTTLE-01 从未实报状态前停机触发全量刷库，严禁覆盖其持久化载货快照
        await engine.StopAsync(CancellationToken.None);

        using (var verifyScope = sp.CreateScope())
        {
            var snapRepo = verifyScope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var shuttle1Snap = await snapRepo.GetAsync("SHUTTLE-01");
            Assert.NotNull(shuttle1Snap);
            Assert.True(shuttle1Snap.IsLoaded);
            Assert.Equal(2, shuttle1Snap.Row);
            Assert.Equal(1, shuttle1Snap.Column);
            Assert.Equal(1, shuttle1Snap.Layer);

            var shuttle2Snap = await snapRepo.GetAsync("SHUTTLE-02");
            Assert.NotNull(shuttle2Snap);
            Assert.Equal(DeviceRunState.Idle, shuttle2Snap.State);
        }
    }

    [Fact]
    public async Task WaitingPickup_ConveyorLockSurvivesTransientConveyorDisconnect_AndConfirmPickupPropagatesErrorsAndReturnsFalseWhenStopped()
    {
        var dbName = $"wcs-wp-disc-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long waitingTaskId;
        long queuedTaskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(
                    TravelSecondsPerCell: 0.04,
                    ForkSecondsPerOperation: 0.04,
                    ConveyorSecondsPerSegment: 0.04,
                    LiftSecondsPerLayer: 0.04,
                    BatteryDrainPerCell: 0.2,
                    ForkBatteryDrain: 0.5,
                    ChargeRatePerSecond: 50,
                    TargetChargeLevel: 90,
                    StatusReportIntervalSeconds: 1,
                    RandomFailureRate: 0,
                    FailOnTaskNumber: 0,
                    WaitTimeoutSeconds: 60,
                    RerouteLimit: 1,
                    AutoConfirmOutboundPickup: false),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var waiting = new TransferTask("TSK-WP-DISC", TransferTaskType.Outbound, 50, "R2-C01-L01", "CONVEYOR-01", "OUT-WP");
            waiting.Start();
            waiting.MarkWaitingPickup();
            var queued = new TransferTask("TSK-WP-Q", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-Q");
            queued.MarkWaitingForClearance();
            await tasks.AddAsync(waiting);
            await tasks.AddAsync(queued);
            await db.SaveChangesAsync();
            waitingTaskId = waiting.Id;
            queuedTaskId = queued.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("init");

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !reservations.IsConveyorPortOccupied("CONVEYOR-01"))
            await Task.Delay(20);
        Assert.True(reservations.IsConveyorPortOccupied("CONVEYOR-01"));

        // 模拟 CONVEYOR-01 瞬断并重连，WaitingPickup 的 ConveyorPort 独占锁必须保持不丢失
        fake.PushDisconnected("CONVEYOR-01", "TRANSIENT_RESET");
        fake.PostWakeup("after-disconnect");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using var checkScope = sp.CreateScope();
            var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var dev = await ctrl.GetDeviceAsync("CONVEYOR-01");
            if (!dev.IsConnected)
                break;
            await Task.Delay(20);
        }
        Assert.True(reservations.IsConveyorPortOccupied("CONVEYOR-01"));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PostWakeup("reconnected");
        await Task.Delay(50);
        Assert.True(reservations.IsConveyorPortOccupied("CONVEYOR-01"));

        // 引擎运行中调用 ConfirmConveyorPickupAsync：不存在任务抛 KeyNotFoundException，非 WaitingPickup 抛 DomainException
        await Assert.ThrowsAsync<KeyNotFoundException>(() => engine.ConfirmConveyorPickupAsync(999999, "op"));
        await Assert.ThrowsAsync<WcsDemo.Domain.Common.DomainException>(() => engine.ConfirmConveyorPickupAsync(queuedTaskId, "op"));

        // 引擎停机后调用 ConfirmConveyorPickupAsync 应立即返回 false 而不会阻塞
        await engine.StopAsync(CancellationToken.None);
        var handledAfterStop = await engine.ConfirmConveyorPickupAsync(waitingTaskId, "op");
        Assert.False(handledAfterStop);
    }

    [Fact]
    public async Task HeadOnShuttlesWaiting_ReleaseUnusedWindowsAndRerouteSuccessfully()
    {
        var dbName = $"wcs-headon-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long task1Id;
        long task2Id;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (2,1) 经第二排前往 (3,4)，SHUTTLE-02 停在 (2,4) 准备前往 (2,1)
            var t1 = new TransferTask("TSK-HO-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R3-C04-L01", "SHUTTLE-01");
            var t2 = new TransferTask("TSK-HO-2", TransferTaskType.LeaveCharger, 90, "R2-C04-L01", "R2-C01-L01", "SHUTTLE-02");
            await tasks.AddAsync(t1);
            await tasks.AddAsync(t2);
            await db.SaveChangesAsync();
            task1Id = t1.Id;
            task2Id = t2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        // 先让 SHUTTLE-02 在 (3,4,1) 忙碌，确保 SHUTTLE-01 建立沿第二排 (2,1)->(2,2)->(2,3)->(2,4)->(3,4) 的路径
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(3, 4, 1), 85));
        fake.PostWakeup("headon-start");

        // 等待 SHUTTLE-01 首步 MoveTo(2,2) 下发（占 (2,2),(2,3)，尚未占 (2,4)）
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.Single(fake.SentTasks);

        // SHUTTLE-02 停靠在 (2,4,1) 且暂时忙碌，SHUTTLE-01 完成第一步抵达 (2,2,1) 后与 (2,4,1) 发生窗口冲突进入等待
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(2, 4, 1), 85));
        var step1 = fake.SentTasks[0];
        fake.PushAccepted(step1.DeviceId, step1.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 84));
        fake.PushCompleted(step1.DeviceId, step1.CorrelationId);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(e => e.DeviceId == "SHUTTLE-01"))
        {
            await Task.Delay(20);
        }
        Assert.Contains(notifier.WaitingEvents, e => e.DeviceId == "SHUTTLE-01");

        // 核心断言：等待期间 SHUTTLE-01 必须释放未用前瞻 Window，两车均仅保留自身 Physical 格
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var snap = reservations.GetSnapshot();
        Assert.DoesNotContain(snap, e =>
            (e.DeviceId == "SHUTTLE-01" || e.DeviceId == "SHUTTLE-02")
            && e.Kind == WcsDemo.Wcs.Routing.ReservationKind.Window);
        Assert.Single(snap, e => e.DeviceId == "SHUTTLE-01" && e.Kind == WcsDemo.Wcs.Routing.ReservationKind.Physical);
        Assert.Single(snap, e => e.DeviceId == "SHUTTLE-02" && e.Kind == WcsDemo.Wcs.Routing.ReservationKind.Physical);

        // 推进 61s 触发 SHUTTLE-01 改道绕行，并让 SHUTTLE-02 恢复空闲相向行驶，驱动两车均完成任务
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("headon-reroute");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.ReroutedEvents, e => e.Succeeded);

        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 1), 85));
        fake.PostWakeup("headon-shuttle2-go");

        var handled = 1;
        deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline
            && !(notifier.CompletedEvents.Any(e => e.TaskId == task1Id)
                && notifier.CompletedEvents.Any(e => e.TaskId == task2Id)))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    var pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 83));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task1Id);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task2Id);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LateStatusReportAfterStepTimeout_DoesNotLeavePhantomPhysicalCellBlockingOtherShuttle()
    {
        var dbName = $"wcs-phantom-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskAId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var taskA = new TransferTask("TSK-PH-A", TransferTaskType.LeaveCharger, 90, "R2-C02-L01", "R2-C03-L01", "SHUTTLE-01");
            await tasks.AddAsync(taskA);
            await db.SaveChangesAsync();
            taskAId = taskA.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        // 车 A 在 X=(2,2,1)，向 Y=(2,3,1) 移动
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("phantom-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.Single(fake.SentTasks);

        // 不回传完成，推进 31s 触发 STEP_TIMEOUT
        time.Advance(TimeSpan.FromSeconds(31));
        fake.PostWakeup("phantom-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != taskAId))
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskAId && e.ErrorCode == "STEP_TIMEOUT");

        // 随后车 A 迟到上报已实际抵达 Y=(2,3,1)
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 84));
        fake.PostWakeup("phantom-late-report");

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var xCoord = new WcsDemo.Wcs.Topology.GridCoord(1, 2, 2);
        var yCoord = new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && (!reservations.GetPhysicalCellsByOthers("SHUTTLE-02").Contains(yCoord)
                || reservations.GetOccupiedCellsByOthers("SHUTTLE-02").Contains(xCoord)))
        {
            await Task.Delay(20);
        }

        // X=(2,2,1) 绝不残留幽灵物理格；车 B 从 (2,1,1) 前往 X=(2,2,1) 完全畅通
        Assert.DoesNotContain(xCoord, reservations.GetOccupiedCellsByOthers("SHUTTLE-02"));
        Assert.Contains(yCoord, reservations.GetPhysicalCellsByOthers("SHUTTLE-02"));

        long taskBId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var taskB = new TransferTask("TSK-PH-B", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L01", "SHUTTLE-02");
            await tasks.AddAsync(taskB);
            await db.SaveChangesAsync();
            taskBId = taskB.Id;
        }
        fake.PostWakeup("phantom-b-start");

        var handled = 1;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskBId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    var pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskBId);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WaitingResourceKeyChanges_DoesNotReset60sRerouteTimer()
    {
        var dbName = $"wcs-timer-no-reset-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (2,1,1) 去 (2,4,1)，原始路径 (2,1)->(2,2)->(2,3)->(2,4)
            var task = new TransferTask("TSK-TMR-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C04-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // 先用 SHUTTLE-02 临时封锁第 2 列三格，确保 SHUTTLE-01 初始回退到直线路径 (2,1)->(2,2)->(2,3)->(2,4) 并在 Cell(1,2,2) 等待
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.True(reservations.TryAcquireMoveWindow(
            "SHUTTLE-02",
            991,
            [new WcsDemo.Wcs.Topology.GridCoord(1, 2, 2), new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2)],
            windowAhead: 1,
            out _));
        Assert.True(reservations.TryAcquireMoveWindow(
            "SHUTTLE-02",
            991,
            [new WcsDemo.Wcs.Topology.GridCoord(1, 2, 2), new WcsDemo.Wcs.Topology.GridCoord(1, 3, 2)],
            windowAhead: 1,
            out _));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        // t=0s: SHUTTLE-02 占据 Cell(1,2,2)
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PostWakeup("timer-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(e => e.DeviceId == "SHUTTLE-01" && e.ResourceKey == "Cell(1,2,2)"))
        {
            await Task.Delay(20);
        }
        Assert.Contains(notifier.WaitingEvents, e => e.DeviceId == "SHUTTLE-01" && e.ResourceKey == "Cell(1,2,2)");

        // t=35s: 释放 SHUTTLE-02 临时窗口并移动到 (2,3,1)，使 SHUTTLE-01 冲突键从 Cell(1,2,2) 变为 Cell(1,2,3)
        time.Advance(TimeSpan.FromSeconds(35));
        reservations.ReleaseUnusedWindow("SHUTTLE-02", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 2));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("timer-key-change");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(e => e.DeviceId == "SHUTTLE-01" && e.ResourceKey == "Cell(1,2,3)"))
        {
            await Task.Delay(20);
        }
        Assert.Contains(notifier.WaitingEvents, e => e.DeviceId == "SHUTTLE-01" && e.ResourceKey == "Cell(1,2,3)");
        Assert.Empty(notifier.ReroutedEvents);

        // 再推进 26s（总计 61s），应立即触发改道，绝不因 35s 换键重置计时器
        time.Advance(TimeSpan.FromSeconds(26));
        fake.PostWakeup("timer-total-61s");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);

        var reroute = Assert.Single(notifier.ReroutedEvents);
        Assert.True(reroute.Succeeded);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Reroute_SucceedsViaTier2WhenOtherShuttleTransientWindowCoversDetour()
    {
        var dbName = $"wcs-tier2-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (1,1,1) 逃逸前往非井道目标 (2,4,1)，原始路径经 (1,2) 受阻
            var task = new TransferTask("TSK-T2-1", TransferTaskType.LeaveCharger, 90, "R1-C01-L01", "R2-C04-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // 车 B 物理位于 B0=(1,2,1)，并持有纵贯第 2 列的瞬时前瞻窗口 B1=(2,2,1), B2=(3,2,1)
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var windowOk = reservations.TryAcquireMoveWindow(
            "SHUTTLE-02",
            999,
            [
                new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2),
                new WcsDemo.Wcs.Topology.GridCoord(1, 2, 2),
                new WcsDemo.Wcs.Topology.GridCoord(1, 3, 2),
            ],
            windowAhead: 2,
            out _);
        Assert.True(windowOk);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PostWakeup("tier2-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61s 触发改道：Tier 1 避让全列 (1,2)+(2,2)+(3,2) 无解，Tier 2 基于真实 Physical=(1,2,1) 绕行成功且首步 (2,1,1) 无物理冲突
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("tier2-reroute");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);

        var reroute = Assert.Single(notifier.ReroutedEvents);
        Assert.True(reroute.Succeeded);
        Assert.Contains("二级避障改道成功", reroute.Detail);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HoistNeedAcquireShaftConflict_RollsBackHoistTransferAndTargetCell()
    {
        var dbName = $"wcs-hoist-rollback-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // 车 A 在 Layer 1 外侧等候格 (2,1,1)，执行跨层移动到 Layer 2 (2,2,2)
            var task = new TransferTask("TSK-HR-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L02", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // 预设 LIFT-01 的 Layer 1 井道口 HoistAccess(LIFT-01, L1) 被 SHUTTLE-02 持有，而 HoistCabin 与 Layer 2 均空闲
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.True(reservations.TryAcquireHoistTransfer("SHUTTLE-02", 900, "LIFT-01", 1, new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1), out _));
        reservations.ReleaseHoistTransfer("SHUTTLE-02", "LIFT-01", 2);
        reservations.ReleasePhysicalCell("SHUTTLE-02");

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        // LIFT-01 位于 Layer 2，迫使 SHUTTLE-01 在 ApproachingAndCallingLift 申请 TryAcquireHoistShaft 呼叫空轿厢到 Layer 1
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Offline, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 2), 85));
        fake.PostWakeup("hoist-rollback-start");

        // 等待 NeedAcquire 因 TryAcquireHoistShaft 冲突进入等待
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(e => e.DeviceId == "LIFT-01"))
        {
            await Task.Delay(20);
        }
        Assert.Contains(notifier.WaitingEvents, e => e.DeviceId == "LIFT-01");

        // 验证 SHUTTLE-01 保持已占用的 HoistCabin(LIFT-01)，但未占用 HoistAccess(L2) / Cell(2,1,1)，目标层 SHUTTLE-02 可自由预约经过 (1,1,2)
        var snap = reservations.GetSnapshot();
        var targetAccess = new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1);
        Assert.Contains(snap, e =>
            e.DeviceId == "SHUTTLE-01" && e.Resource.Type == WcsDemo.Wcs.Routing.ReservationResourceType.HoistCabin);
        Assert.DoesNotContain(snap, e =>
            e.DeviceId == "SHUTTLE-01" && e.Resource.Type == WcsDemo.Wcs.Routing.ReservationResourceType.HoistAccess);
        Assert.DoesNotContain(targetAccess, reservations.GetOccupiedCellsByOthers("SHUTTLE-02"));

        // 推进 6s 并触发多次 tick：验证井道冲突等待计时器不被 ClearWaiting 重置，且不重复刷库写入 TaskEvent
        time.Advance(TimeSpan.FromSeconds(6));
        fake.PostWakeup("hoist-rollback-tick-1");
        await Task.Delay(50);
        fake.PostWakeup("hoist-rollback-tick-2");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !notifier.WaitingEvents.Any(e => e.DeviceId == "LIFT-01" && e.WaitedSeconds >= 6))
        {
            await Task.Delay(20);
        }
        Assert.Contains(notifier.WaitingEvents, e => e.DeviceId == "LIFT-01" && e.WaitedSeconds >= 6);

        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var waitEventCount = await db.TaskEvents.CountAsync(
                e => e.TransferTaskId == taskId && e.Type == TaskEventType.ReservationWait);
            Assert.Equal(1, waitEventCount);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerMove_DispatchesShuttleApproachAndLiftEmptyMoveAsynchronously()
    {
        var dbName = $"wcs-async-hoist-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-ASYNC-1", TransferTaskType.LeaveCharger, 90, "R3-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 在 L1 (3,2,1)，离 LIFT-01 外侧等候格 (2,1,1) / (1,2,1) 有多步距离；LIFT-01 在 L2 (1,1,2)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Offline, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("async-start");

        // 在穿梭车尚未完成第一步移动前，应同时收到 SHUTTLE-01.MoveTo 与 LIFT-01.MoveTo(layer=1)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !(fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo)
                && fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo)))
        {
            await Task.Delay(20);
        }

        var shuttleMove = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);
        var liftMove = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        var liftArgs = System.Text.Json.JsonSerializer.SerializeToElement(liftMove.Args);
        Assert.Equal(1, liftArgs.GetProperty("layer").GetInt32());

        // 穿梭车绝不收到 MoveTo(1,1)（防坠机）
        var shuttleArgs = System.Text.Json.JsonSerializer.SerializeToElement(shuttleMove.Args);
        Assert.False(shuttleArgs.GetProperty("row").GetInt32() == 1 && shuttleArgs.GetProperty("column").GetInt32() == 1);
        Assert.DoesNotContain(fake.SentTasks, t => t.Command == DeviceCommands.EnterHoist);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerMove_WaitsOutsideHoistUntilLiftArrivesAtSourceLayer()
    {
        var dbName = $"wcs-outside-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-WAIT-OUT", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L02", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 已在外侧等候格 (2,1,1)，LIFT-01 仍在 L2 (1,1,2)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Offline, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("wait-outside-start");

        // 等待下发 LIFT-01 MoveTo(layer=1)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);

        var liftCall = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        await Task.Delay(80);

        // 提升机尚未到达 L1 前，穿梭车停在外侧等候格，绝不提前发 EnterHoist 或 MoveTo(1,1)
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);

        // 提升机到达 L1 并上报 Idle
        fake.PushAccepted("LIFT-01", liftCall.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushCompleted("LIFT-01", liftCall.CorrelationId);

        // 现在应下发 SHUTTLE-01 EnterHoist("LIFT-01")
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist))
            await Task.Delay(20);

        var enterCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist);
        fake.PushAccepted("SHUTTLE-01", enterCmd.CorrelationId);

        // 穿梭车尚在 Busy 状态且完成前，不得提前发 LIFT-01 MoveTo(2)
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(1, 1, 1), 84, InHoist: true, HoistId: "LIFT-01"));
        await Task.Delay(80);
        Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 穿梭车上报 InHoist=true & Idle 并完成 EnterHoist
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 84, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted("SHUTTLE-01", enterCmd.CorrelationId);

        // 等待下发 LIFT-01 MoveTo(layer=2)
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo) < 2)
            await Task.Delay(20);

        var liftUp = fake.SentTasks.Last(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        Assert.Equal(2, System.Text.Json.JsonSerializer.SerializeToElement(liftUp.Args).GetProperty("layer").GetInt32());

        // 提升机到达 L2 并上报 Idle
        fake.PushAccepted("LIFT-01", liftUp.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 2), 84, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted("LIFT-01", liftUp.CorrelationId);

        // 等待下发 ExitHoist，目标必须为 L2 外侧非 HoistAccess 格（(1,2) 或 (2,1)），绝不为 (1,1)
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.ExitHoist))
            await Task.Delay(20);

        var exitCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.ExitHoist);
        var exitArgs = System.Text.Json.JsonSerializer.SerializeToElement(exitCmd.Args);
        var exitRow = exitArgs.GetProperty("row").GetInt32();
        var exitCol = exitArgs.GetProperty("column").GetInt32();
        Assert.False(exitRow == 1 && exitCol == 1);

        // 完成 ExitHoist 及后续移动到 (2,2,2)
        fake.PushAccepted("SHUTTLE-01", exitCmd.CorrelationId);
        var pos = new Position(exitRow, exitCol, 2);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos, 83, InHoist: false));
        fake.PushCompleted("SHUTTLE-01", exitCmd.CorrelationId);

        var handled = fake.SentTasks.Count;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var j = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    pos = new Position(j.GetProperty("row").GetInt32(), j.GetProperty("column").GetInt32(), 2);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 82));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LiftMoveStage_CarryCargo_DispatchesOnlyWhenLiftHasCargoAndNoShuttle()
    {
        var dbName = $"wcs-carry-cargo-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-CARGO-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C01-L02", "CARGO-1");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // 先注入一个 CarryCargo 类型的 LiftMoveStage 任务上下文
        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-CARGO-1",
            TransferTaskType.Move,
            "LIFT-01",
            [new LiftMoveStage("LIFT-01", 2, new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1), null, WcsDemo.Wcs.Routing.LiftTaskKind.CarryCargo)]);
        engine.RegisterActiveTaskForTest(ctx);

        // 1. 提升机无货 -> 不应下发 MoveTo
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, InHoist: false));
        fake.PostWakeup("cargo-check-1");
        await Task.Delay(80);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 2. 提升机有货但箱内有车 -> 仍不应下发 MoveTo
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1), IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85, InHoist: true, HoistId: "LIFT-01"));
        fake.PostWakeup("cargo-check-2");
        await Task.Delay(80);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 3. 穿梭车离梯、提升机有货且 Idle -> 允许下发 LIFT.MoveTo(layer=2)
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, InHoist: false));
        fake.PostWakeup("cargo-check-3");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);

        var moveCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        Assert.Equal(2, System.Text.Json.JsonSerializer.SerializeToElement(moveCmd.Args).GetProperty("layer").GetInt32());

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_WaitTimeout_ReselectsIdleAlternativeHoist()
    {
        var dbName = $"wcs-hoist-reselect-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 在 (2,1,1) 靠近 LIFT-01，目标 L2 (2,2,2)
            var task = new TransferTask("TSK-RESEL-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L02", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // 先让 SHUTTLE-01 在 LIFT-01 空闲时被编排到 LIFT-01（LIFT-02 也在 L1 空闲但距离更远）
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));

        // 预设 LIFT-01 被他车长占（HoistCabin(LIFT-01) 被 SHUTTLE-02 持有且 LIFT-01 为 Busy）
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        reservations.ReserveHoistCabin("SHUTTLE-02", "LIFT-01", taskId: 999);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Busy, new Position(1, 1, 2)));
        // 但为了测试先选 LIFT-01 再重选 LIFT-02，先让 LIFT-02 初始也处于 Busy，再让 LIFT-02 变 Idle
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Busy, new Position(1, 4, 2)));
        reservations.ReserveHoistCabin("SHUTTLE-02", "LIFT-02", taskId: 998);
        fake.PostWakeup("reselect-start");

        // 等待进入资源等待：两台提升机均被占用，SHUTTLE-01 在 WaitingHoistAcquire 原地等待且不得移动
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);

        // 释放 LIFT-02 使其变为 L1 空闲：新语义下无需空等 60s，SHUTTLE-01 应立即占用 LIFT-02 并完成跨层任务
        reservations.ReleaseHoistAll("LIFT-02");
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PostWakeup("reselect-lift2-free");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo))
        {
            await Task.Delay(20);
        }
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));

        var handled = 0;
        var shuttlePos = new Position(2, 1, 1);
        var shuttleInHoist = false;
        string? hoistId = null;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "LIFT-02")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 4, layer)));
                    if (shuttleInHoist)
                    {
                        shuttlePos = new Position(1, 4, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 84, InHoist: true, HoistId: hoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttleInHoist = true;
                        hoistId = json.GetProperty("hoistId").GetString();
                        shuttlePos = new Position(1, 4, shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttleInHoist = false;
                        hoistId = null;
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 83, InHoist: shuttleInHoist, HoistId: hoistId));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist
            && System.Text.Json.JsonSerializer.SerializeToElement(t.Args).GetProperty("hoistId").GetString() == "LIFT-02");

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_SourceWaitingCellPhysicallyBlocked_WaitTimeoutSwitchesToAltWaitingCell()
    {
        var dbName = $"wcs-hoist-alt-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-ALT-WAIT-1", TransferTaskType.LeaveCharger, 90, "R2-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 在 (2,2,1)，面向 LIFT-01 的源层外侧等候格 (2,1,1)；
        // SHUTTLE-02 物理占用 (2,1,1)，而同梯另一外侧等候格 (1,2,1) 空闲可达
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.True(reservations.TryAcquireHoistCabin("SHUTTLE-01", taskId, "LIFT-01", out _));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-ALT-WAIT-1",
            TransferTaskType.LeaveCharger,
            "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 2), IsLoaded: false)])
        {
            CurrentStage = new HoistTransferStage(
                "SHUTTLE-01",
                "LIFT-01",
                SourceLayer: 1,
                TargetLayer: 2,
                SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                IsLoaded: false),
            HoistSubState = HoistTransferSubState.ApproachingAndCallingLift,
        };
        engine.RegisterActiveTaskForTest(ctx);
        fake.PostWakeup("alt-wait-start");

        // 等待进入资源等待（(2,1,1) 被 SHUTTLE-02 物理占用）
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61s 触发超时：应切换至 LIFT-01 同层另一空闲外侧等候格 (1,2,1) 并移动过去
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("alt-wait-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.ReroutedEvents, e => e.Succeeded);

        // 驱动穿梭车经 (1,2,1) 进入 LIFT-01 并完成跨层任务
        var handled = 0;
        var shuttlePos = new Position(2, 2, 1);
        var shuttleInHoist = false;
        string? hoistId = null;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttleInHoist)
                    {
                        shuttlePos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 84, InHoist: true, HoistId: hoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttleInHoist = true;
                        hoistId = json.GetProperty("hoistId").GetString();
                        shuttlePos = new Position(1, 1, shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttleInHoist = false;
                        hoistId = null;
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 83, InHoist: shuttleInHoist, HoistId: hoistId));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        // 确认仍在原 LIFT-01 完成进梯，且先移动到了同梯备选外侧格 (1,2,1)
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo
            && System.Text.Json.JsonSerializer.SerializeToElement(t.Args).GetProperty("row").GetInt32() == 1
            && System.Text.Json.JsonSerializer.SerializeToElement(t.Args).GetProperty("column").GetInt32() == 2);
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist
            && System.Text.Json.JsonSerializer.SerializeToElement(t.Args).GetProperty("hoistId").GetString() == "LIFT-01");

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_AllSourceWaitingCellsPhysicallyBlocked_WaitTimeoutReselectsAlternativeHoist()
    {
        var dbName = $"wcs-hoist-all-wait-blocked-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-ALL-WAIT-1", TransferTaskType.LeaveCharger, 90, "R2-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // LIFT-01 的全部源层外侧等候格 (2,1,1) 与 (1,2,1) 均被他车物理占用；LIFT-02 在 L1 空闲且外侧格可用
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        reservations.RegisterPhysicalCell("SHUTTLE-BLOCKER", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        Assert.True(reservations.TryAcquireHoistCabin("SHUTTLE-01", taskId, "LIFT-01", out _));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-ALL-WAIT-1",
            TransferTaskType.LeaveCharger,
            "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 2), IsLoaded: false)])
        {
            CurrentStage = new HoistTransferStage(
                "SHUTTLE-01",
                "LIFT-01",
                SourceLayer: 1,
                TargetLayer: 2,
                SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                IsLoaded: false),
            HoistSubState = HoistTransferSubState.ApproachingAndCallingLift,
        };
        engine.RegisterActiveTaskForTest(ctx);
        fake.PostWakeup("all-wait-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61s：LIFT-01 全部外侧格均被物理占用，应重选空闲备用提升机 LIFT-02 并释放旧梯 LIFT-01
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("all-wait-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.ReroutedEvents, e => e.Succeeded);
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));

        var handled = 0;
        var shuttlePos = new Position(2, 2, 1);
        var shuttleInHoist = false;
        string? hoistId = null;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (devId == "LIFT-02")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 4, layer)));
                    if (shuttleInHoist)
                    {
                        shuttlePos = new Position(1, 4, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 84, InHoist: true, HoistId: hoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttleInHoist = true;
                        hoistId = json.GetProperty("hoistId").GetString();
                        shuttlePos = new Position(1, 4, shuttlePos.Layer);
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttleInHoist = false;
                        hoistId = null;
                        shuttlePos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), shuttlePos.Layer);
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, shuttlePos, 83, InHoist: shuttleInHoist, HoistId: hoistId));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.EnterHoist
            && System.Text.Json.JsonSerializer.SerializeToElement(t.Args).GetProperty("hoistId").GetString() == "LIFT-02");

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ResetDeviceAsync_AbortsActiveStuckTask_ReleasesReservations_SendsResetAndRestoresDefault()
    {
        var dbName = $"wcs-reset-device-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-STUCK-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C03-L01", "MV-STUCK");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // 穿梭车当前处于故障态并偏离初始格 (1,2,1)，且持有充电桩与格预约
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault, new Position(2, 3, 1), 40, IsLoaded: true));

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        reservations.RegisterPhysicalCell("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3), taskId);
        reservations.TryAcquireChargingStation("SHUTTLE-01", taskId, new WcsDemo.Wcs.Topology.GridCoord(1, 1, 3), out _);

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-STUCK-1",
            TransferTaskType.Move,
            "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3), IsLoaded: true)]);
        engine.RegisterActiveTaskForTest(ctx);

        var handled = await engine.ResetDeviceAsync("SHUTTLE-01");
        Assert.True(handled);

        // 1. 活跃任务被中止并标记 Failed(DEVICE_RESET)
        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskId && e.ErrorCode == "DEVICE_RESET");
        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var failedTask = await tasks.GetByIdAsync(taskId);
            Assert.NotNull(failedTask);
            Assert.Equal(TransferTaskStatus.Failed, failedTask!.Status);
            Assert.Equal("DEVICE_RESET", failedTask.ErrorCode);

            // 2. 快照已刷库（SHUTTLE-01 初始坐标为 Row=2, Col=1, Layer=1）
            var snapshots = verifyScope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var snap = await snapshots.GetAsync("SHUTTLE-01");
            Assert.NotNull(snap);
            Assert.Equal(DeviceRunState.Idle, snap!.State);
            Assert.Equal(2, snap.Row);
            Assert.Equal(1, snap.Column);
            Assert.Equal(1, snap.Layer);
            Assert.False(snap.IsLoaded);
        }

        // 3. 发送 ResetDevice 指令
        Assert.Contains("SHUTTLE-01", fake.SentResets);

        // 4. 内存状态已恢复默认且 SignalR 已广播
        var restored = stateStore.TryGet("SHUTTLE-01");
        Assert.NotNull(restored);
        Assert.Equal(DeviceRunState.Idle, restored!.State);
        Assert.Equal(new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1), restored.Position);
        Assert.False(restored.IsLoaded);
        Assert.Contains(notifier.DeviceStatusChangedEvents, e =>
            e.DeviceId == "SHUTTLE-01" && e.State == DeviceRunState.Idle && e.Row == 2 && e.Column == 1 && e.Layer == 1);

        // 5. 预约清空并仅重新登记初始物理格 (Layer=1, Row=2, Col=1)
        var shuttleRes = reservations.GetSnapshot()
            .Where(r => string.Equals(r.DeviceId, "SHUTTLE-01", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(shuttleRes);
        Assert.Equal(WcsDemo.Wcs.Routing.ReservationResourceType.Cell, shuttleRes[0].Resource.Type);
        Assert.Equal(2, shuttleRes[0].Resource.Row);
        Assert.Equal(1, shuttleRes[0].Resource.Column);
        Assert.Equal(1, shuttleRes[0].Resource.Layer);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ResetDeviceAsync_ConveyorWithWaitingPickup_IsRejectedWithConflict()
    {
        var dbName = $"wcs-reset-conv-waiting-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var waiting = new TransferTask("TSK-WP-RESET", TransferTaskType.Outbound, 50, "R2-C01-L01", "CONVEYOR-01", "OUT-WP");
            waiting.Start();
            waiting.MarkWaitingPickup();
            await tasks.AddAsync(waiting);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ResetDeviceAsync("CONVEYOR-01"));
        Assert.DoesNotContain("CONVEYOR-01", fake.SentResets);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task UpdateConveyorStateAsync_UpdatesSimulatorAndStateStore_AndRejectsNonConveyor()
    {
        var dbName = $"wcs-conv-override-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        await Task.Delay(50);

        // 1. 非输送线设备被拒绝
        await Assert.ThrowsAsync<WcsDemo.Domain.Common.DomainException>(() =>
            engine.UpdateConveyorStateAsync("SHUTTLE-01", DeviceRunState.Idle, true));

        // 2. 非法状态（如 Busy）被拒绝
        await Assert.ThrowsAsync<WcsDemo.Domain.Common.DomainException>(() =>
            engine.UpdateConveyorStateAsync("CONVEYOR-01", DeviceRunState.Busy, true));

        // 3. 合法更新输送线为 Fault + IsLoaded=true
        var ok = await engine.UpdateConveyorStateAsync("CONVEYOR-01", DeviceRunState.Fault, isLoaded: true);
        Assert.True(ok);
        Assert.Contains(fake.SentConveyorStates, s =>
            s.DeviceId == "CONVEYOR-01" && s.State == DeviceState.Fault && s.IsLoaded);

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var convState = stateStore.TryGet("CONVEYOR-01");
        Assert.NotNull(convState);
        Assert.Equal(DeviceRunState.Fault, convState!.State);
        Assert.True(convState.IsLoaded);
        Assert.Contains(notifier.DeviceStatusChangedEvents, e =>
            e.DeviceId == "CONVEYOR-01" && e.State == DeviceRunState.Fault && e.IsLoaded);

        // 4. 存在 WaitingPickup 任务时企图置 IsLoaded=false 抛 InvalidOperationException (409)
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var waiting = new TransferTask("TSK-WP-OVR", TransferTaskType.Outbound, 50, "R2-C01-L01", "CONVEYOR-01", "OUT-OVR");
            waiting.Start();
            waiting.MarkWaitingPickup();
            await tasks.AddAsync(waiting);
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.UpdateConveyorStateAsync("CONVEYOR-01", DeviceRunState.Idle, isLoaded: false));

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_ShuttleAndLiftBothBlocked_DoesNotFlipFlopWaitEvents()
    {
        var dbName = $"wcs-wait-no-flipflop-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-NO-FLIP-1", TransferTaskType.LeaveCharger, 90, "R2-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 在 (2,2,1)，源层外侧等候格 (2,1,1) 被 SHUTTLE-02 占据；同时 LIFT-01 处于 Fault 不可用状态
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Fault, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Fault, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-NO-FLIP-1",
            TransferTaskType.LeaveCharger,
            "SHUTTLE-01",
            [
                new HoistTransferStage(
                    "SHUTTLE-01",
                    "LIFT-01",
                    SourceLayer: 1,
                    TargetLayer: 2,
                    SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                    SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                    TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                    TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                    IsLoaded: false),
                new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 2), IsLoaded: false),
            ]);
        engine.RegisterActiveTaskForTest(ctx);

        // 连续触发多个 tick（每次推进 1s，处于 5s 节流窗内），验证不会在穿梭车格键与提升机键间来回翻转
        for (var i = 0; i < 4; i++)
        {
            fake.PostWakeup($"flipflop-tick-{i}");
            await Task.Delay(40);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);

        Assert.NotEmpty(notifier.WaitingEvents);
        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var waitEventCount = await db.TaskEvents.CountAsync(
                e => e.TransferTaskId == taskId && e.Type == TaskEventType.ReservationWait);
            Assert.Equal(1, waitEventCount);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ResetDeviceAsync_LiftWithConnectedShuttleInHoist_ClearsHasReportedAndDefersDispatchUntilStatusReport()
    {
        var dbName = $"wcs-reset-lift-detach-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 已连接且在 LIFT-01 轿厢内 (1,1,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85, InHoist: true, HoistId: "LIFT-01"));

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && stateStore.TryGet("SHUTTLE-01")?.InHoist != true)
            await Task.Delay(20);
        Assert.True(stateStore.TryGet("SHUTTLE-01")?.InHoist);

        // 预先写入一条排队中的任务
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-DETACH-WAIT", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        // 人工复位 LIFT-01
        var handled = await engine.ResetDeviceAsync("LIFT-01");
        Assert.True(handled);
        Assert.Contains("LIFT-01", fake.SentResets);

        // 已连接穿梭车解绑后应置 HasReported=false，且不在 HoistAccess(1,1,1) 上登记物理占位
        var unbound = stateStore.TryGet("SHUTTLE-01");
        Assert.NotNull(unbound);
        Assert.True(unbound!.IsConnected);
        Assert.False(unbound.InHoist);
        Assert.Null(unbound.HoistId);
        Assert.False(unbound.HasReported);
        Assert.DoesNotContain(reservations.GetSnapshot(), r =>
            r.DeviceId == "SHUTTLE-01" && r.Resource.Type == WcsDemo.Wcs.Routing.ReservationResourceType.Cell);

        // 在模拟器异步推回脱离轿厢的 StatusReport 之前，不会提前派发新任务给 SHUTTLE-01
        fake.PostWakeup("after-lift-reset-before-report");
        await Task.Delay(80);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01");

        // 模拟器推送 ForceDetachFromHoist 后的梯外真实 StatusReport (2,1,1)
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, InHoist: false, HoistId: null));
        fake.PostWakeup("after-detach-report");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);

        Assert.True(stateStore.TryGet("SHUTTLE-01")?.HasReported);
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TryAcquireTargetExit_SkipsUnreachableDeadEndAltExit_AndPicksOnceReachable()
    {
        var dbName = $"wcs-target-exit-reach-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // 标记 Layer 2 的 (2,2) 库位为 Occupied（载货不可穿越）
            var loc22 = await db.Locations.SingleAsync(l => l.Layer == 2 && l.Row == 2 && l.Column == 2);
            loc22.Occupy();

            var task = new TransferTask("TSK-EXIT-REACH", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C04-L02", "MV-EXIT");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 封锁原出梯格 (2,2,1)（SHUTTLE-02 物理占用），并封锁 (2,1,3) 充电桩使备选出梯格 (2,1,2) 对载货穿梭车成死胡同
        // （(2,1,2) 西侧为 HoistAccess(2,1,1) 禁行、南侧为载货库位 (2,2,2) 禁穿、东侧为被占充电桩 (2,1,3)）
        reservations.ReserveHoistCabin("SHUTTLE-01", "LIFT-01", taskId);
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-CHARGER", 999, new WcsDemo.Wcs.Topology.GridCoord(2, 1, 3), out _));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85, IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 2), 85));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-EXIT-REACH",
            TransferTaskType.Move,
            "SHUTTLE-01",
            [
                new HoistTransferStage(
                    "SHUTTLE-01",
                    "LIFT-01",
                    SourceLayer: 1,
                    TargetLayer: 2,
                    SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                    SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                    TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                    TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                    IsLoaded: true),
                new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 4), IsLoaded: true),
            ]);
        ctx.CurrentStage = ctx.StageQueue.Dequeue();
        ctx.HoistSubState = HoistTransferSubState.WaitingLiftAcquire;
        engine.RegisterActiveTaskForTest(ctx);
        fake.PostWakeup("exit-reach-deadend");

        // 等待进入资源等待，且绝不切换到死胡同备选出梯格 (2,1,2) 并下发 LIFT-01 MoveTo(layer=2)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        await Task.Delay(60);

        Assert.NotEmpty(notifier.WaitingEvents);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 释放 (2,1,3) 充电桩后，备选出梯格 (2,1,2) 可达目标 (2,2,4)，应切换出梯格并立即下发 LIFT-01 MoveTo(layer=2)
        reservations.ReleaseChargingStationsForDevice("SHUTTLE-CHARGER");
        fake.PostWakeup("exit-reach-unblocked");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);

        var liftMove = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        Assert.Equal(2, System.Text.Json.JsonSerializer.SerializeToElement(liftMove.Args).GetProperty("layer").GetInt32());
        var resolvedStage = Assert.IsType<HoistTransferStage>(ctx.CurrentStage);
        Assert.Equal(new WcsDemo.Wcs.Topology.GridCoord(2, 1, 2), resolvedStage.TargetExitCoord);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoCrossLayerTasks_SingleAvailableHoist_SecondShuttleWaitsWithoutMovingUntilFirstExitsHoist()
    {
        var dbName = $"wcs-hoist-exclusive-1-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long task1Id;
        long task2Id;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var t1 = new TransferTask("TSK-HOIST-EX-1", TransferTaskType.LeaveCharger, 90, "R3-C02-L01", "R2-C02-L02", "SHUTTLE-01");
            var t2 = new TransferTask("TSK-HOIST-EX-2", TransferTaskType.LeaveCharger, 80, "R3-C03-L02", "R2-C03-L01", "SHUTTLE-02");
            await tasks.AddAsync(t1);
            await tasks.AddAsync(t2);
            await db.SaveChangesAsync();
            task1Id = t1.Id;
            task2Id = t2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 仅 LIFT-01 可用（位于 L2），LIFT-02 离线；SHUTTLE-01 在 L1 (3,2,1)，SHUTTLE-02 在 L2 (3,3,2)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Offline, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 3, 2), 85));
        fake.PostWakeup("two-cross-start");

        // 等待 SHUTTLE-01 抢占 LIFT-01 并同时下发 SHUTTLE-01.MoveTo 与 LIFT-01.MoveTo(layer=1)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !(fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo)
                && fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo)))
        {
            await Task.Delay(20);
        }

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.False(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));

        // 关键断言 1：LIFT-01 已被任务 1 占用，任务 2 的 SHUTTLE-02 在未占到提升机前严禁移动，也不得反向呼梯
        await Task.Delay(80);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);
        Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        // 让 LIFT-01 先抵达 L1 完成空箱呼梯，此时 SHUTTLE-01 仍在路上尚未进梯；验证 LIFT-01 不会被 SHUTTLE-02 叫回 L2（根治来回升降）
        var liftCall1 = fake.SentTasks.Single(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        fake.PushAccepted("LIFT-01", liftCall1.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushCompleted("LIFT-01", liftCall1.CorrelationId);
        await Task.Delay(80);
        Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);

        // 驱动双任务完整跑完，验证在 SHUTTLE-01 完成 ExitHoist 之前 SHUTTLE-02 绝未收到 MoveTo
        var handled = 0;
        var pos1 = new Position(3, 2, 1);
        var pos2 = new Position(3, 3, 2);
        var inHoist1 = false;
        var inHoist2 = false;
        string? hoist1 = null;
        string? hoist2 = null;
        var shuttle1ExitedHoist = false;

        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline
            && (notifier.CompletedEvents.All(e => e.TaskId != task1Id)
                || notifier.CompletedEvents.All(e => e.TaskId != task2Id)))
        {
            while (handled < fake.SentTasks.Count)
            {
                var sent = fake.SentTasks[handled++];
                if (sent.CorrelationId == liftCall1.CorrelationId)
                    continue;

                if (!shuttle1ExitedHoist)
                    Assert.False(sent.DeviceId == "SHUTTLE-02" && sent.Command == DeviceCommands.MoveTo,
                        "SHUTTLE-01 尚未出提升机，SHUTTLE-02 不得提前移动");

                fake.PushAccepted(sent.DeviceId, sent.CorrelationId);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(sent.Args);
                if (sent.DeviceId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (inHoist1)
                    {
                        pos1 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 84, InHoist: true, HoistId: hoist1));
                    }
                    if (inHoist2)
                    {
                        pos2 = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, pos2, 84, InHoist: true, HoistId: hoist2));
                    }
                }
                else if (sent.DeviceId == "SHUTTLE-01")
                {
                    if (sent.Command == DeviceCommands.MoveTo)
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    else if (sent.Command == DeviceCommands.EnterHoist)
                    {
                        inHoist1 = true;
                        hoist1 = json.GetProperty("hoistId").GetString();
                        pos1 = new Position(1, 1, pos1.Layer);
                    }
                    else if (sent.Command == DeviceCommands.ExitHoist)
                    {
                        inHoist1 = false;
                        hoist1 = null;
                        shuttle1ExitedHoist = true;
                        pos1 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos1.Layer);
                    }
                    fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, pos1, 83, InHoist: inHoist1, HoistId: hoist1));
                }
                else if (sent.DeviceId == "SHUTTLE-02")
                {
                    if (sent.Command == DeviceCommands.MoveTo)
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    else if (sent.Command == DeviceCommands.EnterHoist)
                    {
                        inHoist2 = true;
                        hoist2 = json.GetProperty("hoistId").GetString();
                        pos2 = new Position(1, 1, pos2.Layer);
                    }
                    else if (sent.Command == DeviceCommands.ExitHoist)
                    {
                        inHoist2 = false;
                        hoist2 = null;
                        pos2 = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos2.Layer);
                    }
                    fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, pos2, 83, InHoist: inHoist2, HoistId: hoist2));
                }
                fake.PushCompleted(sent.DeviceId, sent.CorrelationId);
            }
            await Task.Delay(20);
        }

        Assert.True(shuttle1ExitedHoist);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task1Id);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == task2Id);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoCrossLayerTasks_TwoFreeHoists_AcquireDistinctHoistsInParallel()
    {
        var dbName = $"wcs-hoist-parallel-2-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // 两台车都靠近 LIFT-01，但 LIFT-02 也空闲：第一台占 LIFT-01，第二台必须立刻占用 LIFT-02 并行推进
            await tasks.AddAsync(new TransferTask("TSK-PAR-1", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R2-C02-L02", "SHUTTLE-01"));
            await tasks.AddAsync(new TransferTask("TSK-PAR-2", TransferTaskType.LeaveCharger, 80, "R3-C02-L01", "R2-C03-L02", "SHUTTLE-02"));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("two-hoists-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && !(fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo)
                && fake.SentTasks.Any(t => t.DeviceId == "LIFT-02" && t.Command == DeviceCommands.MoveTo)))
        {
            await Task.Delay(20);
        }

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TwoQueuedInboundTasks_SharedConveyor_SecondTaskRemainsQueuedWithoutSelectingShuttle()
    {
        var dbName = $"wcs-queued-no-shuttle-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-Q1", "排队物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-Q2", "排队物料2", "1x1");
            var order = await inbound.CreateAsync("IN-QUEUE-2", [new OrderLineInput(item1.Id, 1), new OrderLineInput(item2.Id, 1)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("queued-inbound-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        await Task.Delay(80);

        // 仅 1 个任务进入 Executing 并选车，第 2 个任务仍为 Queued，不提前占用第 2 台穿梭车
        Assert.Equal(1, engine.GetHealthSnapshot().ActiveTaskCount);
        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var statuses = await db.TransferTasks.Select(t => t.Status).ToListAsync();
            Assert.Equal(1, statuses.Count(s => s == TransferTaskStatus.Executing));
            Assert.Equal(1, statuses.Count(s => s == TransferTaskStatus.Queued));
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerApproach_CorridorPathConflictTimeout_SwitchesToFreeAlternativeHoistAndReleasesOldHoist()
    {
        var dbName = $"wcs-corridor-switch-hoist-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-CORR-SW", TransferTaskType.LeaveCharger, 90, "R2-C03-L01", "R2-C02-L02", "SHUTTLE-01");
            task.Start();
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 在 (2,3,1)，已占用 LIFT-01 准备前往 (2,1,1)；
        // 中间通道 (2,2,1) 与 (1,2,1) 与 (3,2,1) 全部被他车物理堵死，导致无法到达 LIFT-01，而右侧 LIFT-02 在 L1 空闲未占用且可达
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 3, 2));
        Assert.True(reservations.TryAcquireHoistCabin("SHUTTLE-01", taskId, "LIFT-01", out _));

        var ctx = new TaskExecutionContext(
            taskId,
            "TSK-CORR-SW",
            TransferTaskType.LeaveCharger,
            "SHUTTLE-01",
            [new ShuttleMoveStage("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(2, 2, 2), IsLoaded: false)])
        {
            CurrentStage = new HoistTransferStage(
                "SHUTTLE-01",
                "LIFT-01",
                SourceLayer: 1,
                TargetLayer: 2,
                SourceAccess: new WcsDemo.Wcs.Topology.GridCoord(1, 1, 1),
                SourceWaitingCoord: new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1),
                TargetAccess: new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1),
                TargetExitCoord: new WcsDemo.Wcs.Topology.GridCoord(2, 2, 1),
                IsLoaded: false),
            HoistSubState = HoistTransferSubState.ApproachingAndCallingLift,
        };
        engine.RegisterActiveTaskForTest(ctx);
        fake.PostWakeup("corridor-wait-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61s 触发路径冲突超时重算：应占用 LIFT-02 并释放 LIFT-01
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("corridor-wait-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.ReroutedEvents, e => e.Succeeded);

        // 关键锁校验：旧提升机 LIFT-01 已释放，新提升机 LIFT-02 已被 SHUTTLE-01 独占占用
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "SHUTTLE-02"));
        Assert.True(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-01"));
        Assert.False(reservations.IsHoistCabinFree("LIFT-02", "SHUTTLE-02"));

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RerouteFailureLimit_FailsTaskExactlyOnConfiguredLimit()
    {
        var dbName = $"wcs-rr-limit-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 2, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (2,1,1) 去 (1,3,1) 充电桩，将 (1,2,1) 与 (2,3,1) 两个进入口全部用其他车物理堵死，确保改道必失败
            var task = new TransferTask("TSK-RRL-2", TransferTaskType.Charge, 95, "R2-C01-L01", "CHG-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 堵死通往 (1,3,1) 的唯一两条非井道入口：(1,2,1) 与 (2,3,1)
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("rr-limit-start");

        // 等待首次冲突进入等待
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);
        Assert.Contains(notifier.WaitingEvents, e => e.TaskId == taskId);

        // 第 1 次等待超时 -> 改道失败第 1 次（1 < 2，不得判任务失败）
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-limit-fail-1");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < 1)
            await Task.Delay(20);

        Assert.Single(notifier.ReroutedEvents);
        Assert.False(notifier.ReroutedEvents[0].Succeeded);
        Assert.Empty(notifier.FailedEvents);

        // 第 2 次等待超时 -> 改道失败第 2 次（2 >= 2，立刻标记任务失败 REROUTE_LIMIT_EXCEEDED，不再继续重试）
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-limit-fail-2");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        Assert.Equal(2, notifier.ReroutedEvents.Count);
        var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == taskId);
        Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);

        // 即使再推进一个周期，也不会产生第 3 次改道，也不会自动刷出新的 CHG 任务
        time.Advance(TimeSpan.FromSeconds(65));
        fake.PostWakeup("rr-limit-after-fail");
        await Task.Delay(80);
        Assert.Equal(2, notifier.ReroutedEvents.Count);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var allChargeTasks = (await tasks.ListAllAsync()).Where(t => t.Type == TransferTaskType.Charge).ToList();
            var onlyTask = Assert.Single(allChargeTasks);
            Assert.Equal(TransferTaskStatus.Failed, onlyTask.Status);
            Assert.Equal("REROUTE_LIMIT_EXCEEDED", onlyTask.ErrorCode);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RerouteFailureLimitZero_MeansUnlimitedAndDoesNotFailTask()
    {
        var dbName = $"wcs-rr-zero-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 0, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var task = new TransferTask("TSK-RRL-0", TransferTaskType.LeaveCharger, 90, "R2-C01-L01", "R1-C03-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("rr-zero-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        // 连续 3 次改道失败，因 RerouteLimit = 0（不限），任务不得自动失败
        for (var i = 1; i <= 3; i++)
        {
            time.Advance(TimeSpan.FromSeconds(61));
            fake.PostWakeup($"rr-zero-fail-{i}");
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < i)
                await Task.Delay(20);
        }

        Assert.Equal(3, notifier.ReroutedEvents.Count);
        Assert.All(notifier.ReroutedEvents, e => Assert.False(e.Succeeded));
        Assert.Empty(notifier.FailedEvents);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RerouteFailureLimit_CountsOnlyFailedReroutesNotSuccessfulOnes()
    {
        var dbName = $"wcs-rr-failonly-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 2, AutoConfirmOutboundPickup: true),
                "test");

            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (3,1,1) 前往 (3,4,1)
            var task = new TransferTask("TSK-RRL-MIX", TransferTaskType.LeaveCharger, 90, "R3-C01-L01", "R3-C04-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            taskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 初始先堵住 (3,2,1)，迫使 SHUTTLE-01 走第 2 排主路径 (3,1,1)->(2,1,1)->(2,2,1)->(2,3,1)->(2,4,1)->(3,4,1)
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 3, 2));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(1, 2, 1), 85));
        fake.PostWakeup("rr-mix-start");

        // 等待首步 MoveTo(2,1) 下发
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo))
            await Task.Delay(20);
        var step1 = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);

        // 让 SHUTTLE-02 占住 (2,3,1)（不在当前 (2,1)-(2,2) 前瞻窗口内），SHUTTLE-01 抵达 (2,1,1) 后进入等待
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Busy, new Position(2, 3, 1), 85));
        fake.PushAccepted("SHUTTLE-01", step1.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84));
        fake.PushCompleted("SHUTTLE-01", step1.CorrelationId);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);

        // 释放 (3,2,1)，推进超时后触发第 1 次真实成功改道：经第 3 排 (2,1,1)->(3,1,1)->(3,2,1)->(3,3,1)->(3,4,1)
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-1");
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-mix-reroute-ok");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < 1)
            await Task.Delay(20);
        Assert.True(notifier.ReroutedEvents[0].Succeeded);
        Assert.Empty(notifier.FailedEvents);

        // 改道成功后引擎应下发 MoveTo(3,1)（仅占用 (3,1)-(3,2) 窗口，尚未占用 (3,3)）
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo) < 2)
            await Task.Delay(20);
        var step2 = fake.SentTasks.Last(t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);

        // 在完成 step2 前堵死 (3,3,1)，与 (2,3,1) 的 SHUTTLE-02 共同封死剩余通路
        var waitCountBeforeStep2 = notifier.WaitingEvents.Count(e => e.TaskId == taskId);
        var step2Json = System.Text.Json.JsonSerializer.SerializeToElement(step2.Args);
        var step2Pos = new Position(step2Json.GetProperty("row").GetInt32(), step2Json.GetProperty("column").GetInt32(), 1);
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 3, 3));
        fake.PushAccepted("SHUTTLE-01", step2.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, step2Pos, 83));
        fake.PushCompleted("SHUTTLE-01", step2.CorrelationId);

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count(e => e.TaskId == taskId) <= waitCountBeforeStep2)
            await Task.Delay(20);
        Assert.True(notifier.WaitingEvents.Count(e => e.TaskId == taskId) > waitCountBeforeStep2);

        // 第 1 次改道失败：虽然总改道次数 RerouteCount 已达 2（1 次成功 + 1 次失败），但 RerouteFailureCount = 1 < 2，绝不误判超限失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-mix-fail-1");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count < 2)
            await Task.Delay(20);
        Assert.False(notifier.ReroutedEvents[1].Succeeded);
        Assert.Empty(notifier.FailedEvents);

        // 第 2 次改道失败：RerouteFailureCount = 2 >= 2，此时才判失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("rr-mix-fail-2");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
            await Task.Delay(20);
        Assert.Equal(3, notifier.ReroutedEvents.Count);
        Assert.False(notifier.ReroutedEvents[2].Succeeded);
        Assert.Contains(notifier.FailedEvents, e => e.TaskId == taskId && e.ErrorCode == "REROUTE_LIMIT_EXCEEDED");

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargeTaskFailedByRerouteLimit_ResumesAutoChargeAfterResetDevice()
    {
        var dbName = $"wcs-chg-suppress-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 1, AutoConfirmOutboundPickup: true),
                "test");
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 2 层充电桩已被他车占用，1 层充电桩门口 (1,2,1) 与 (2,3,1) 被物理堵死，SHUTTLE-01 低电量自动建 1 层充电任务
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-L2", null, new WcsDemo.Wcs.Topology.GridCoord(2, 1, 3), out _));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("chg-suppress-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);

        // 第 1 次超时即达 RerouteLimit = 1 -> 充电任务失败
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("chg-suppress-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.ErrorCode == "REROUTE_LIMIT_EXCEEDED");

        // 推进时钟并触发多个调度 tick，确认不会重复刷出第 2 个自动充电任务
        for (var i = 0; i < 3; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            fake.PostWakeup($"chg-suppress-tick-{i}");
            await Task.Delay(40);
        }
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Single(await tasks.ListAllAsync(), t => t.Type == TransferTaskType.Charge);
        }

        // 清障并复位 SHUTTLE-02 后解除抑制，SHUTTLE-01 重新低电量时恢复自动生成新充电任务
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-1");
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-2");
        Assert.True(await engine.ResetDeviceAsync("SHUTTLE-02"));
        fake.PostWakeup("chg-suppress-after-reset");

        deadline = DateTime.UtcNow.AddSeconds(5);
        var chargeTaskCount = 0;
        while (DateTime.UtcNow < deadline)
        {
            using var checkScope = sp.CreateScope();
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            chargeTaskCount = (await tasks.ListAllAsync()).Count(t => t.Type == TransferTaskType.Charge);
            if (chargeTaskCount >= 2)
                break;
            await Task.Delay(20);
        }
        Assert.Equal(2, chargeTaskCount);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SuppressedChargeShuttle_DoesNotStarveOtherLowBatteryShuttleCompetingForSingleCharger()
    {
        var dbName = $"wcs-chg-no-starve-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1, 2, 1.5, 4, 0.2, 0.5, 0.5, 90, 5, 0, 0,
                    WaitTimeoutSeconds: 60, RerouteLimit: 1, AutoConfirmOutboundPickup: true),
                "test");
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 2 层充电桩被占用，全图仅剩 1 层 CHG-L01 一座空闲充电桩；先堵死其门口使 SHUTTLE-01 充电失败进入抑制
        Assert.True(reservations.TryAcquireChargingStation("SHUTTLE-L2", null, new WcsDemo.Wcs.Topology.GridCoord(2, 1, 3), out _));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-1", new WcsDemo.Wcs.Topology.GridCoord(1, 1, 2));
        reservations.RegisterPhysicalCell("SHUTTLE-BLK-2", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3));

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("starve-shuttle1-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);

        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("starve-shuttle1-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.Count == 0)
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.ErrorCode == "REROUTE_LIMIT_EXCEEDED");

        // 清障后 SHUTTLE-01 仍为低电量且处于抑制状态；此时 SHUTTLE-02 也进入低电量，不应被 SHUTTLE-01 抢占唯一空闲桩而饿死
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-1");
        reservations.ReleasePhysicalCell("SHUTTLE-BLK-2");
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 15));
        fake.PostWakeup("starve-shuttle2-low");

        TransferTask? shuttle2Charge = null;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using var checkScope = sp.CreateScope();
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var allCharge = (await tasks.ListAllAsync()).Where(t => t.Type == TransferTaskType.Charge).ToList();
            shuttle2Charge = allCharge.FirstOrDefault(t => string.Equals(t.OrderNo, "SHUTTLE-02", StringComparison.OrdinalIgnoreCase));
            if (shuttle2Charge is not null)
                break;
            await Task.Delay(20);
        }

        Assert.NotNull(shuttle2Charge);
        Assert.Equal("CHG-L01", shuttle2Charge!.TargetCode);

        // SHUTTLE-01 仍仅保留原本失败的那 1 条充电任务，未被重复刷单
        using (var finalScope = sp.CreateScope())
        {
            var tasks = finalScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var shuttle1Charges = (await tasks.ListAllAsync())
                .Where(t => t.Type == TransferTaskType.Charge && string.Equals(t.OrderNo, "SHUTTLE-01", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var failedOnly = Assert.Single(shuttle1Charges);
            Assert.Equal(TransferTaskStatus.Failed, failedOnly.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task CrossLayerChargingAndSafeLeaveCharger_FullCycleKeepsChargerReachable()
    {
        var dbName = $"wcs-xlayer-chg-leave-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);

        // 构建 2 层 3×4 瓶颈充电桩仓库：每层充电桩在 (3,4) 仅北通 (2,4)（门口设为 Buffer 作为陷阱），安全缓冲位在 (3,2)
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
            var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

            var warehouse = new Warehouse("跨层充电与安全离桩仓", 3, 4, 2);
            await layouts.AddWarehouseAsync(warehouse);
            await db.SaveChangesAsync();
            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await layouts.AddVersionAsync(version);
            await db.SaveChangesAsync();
            warehouse.SetCurrentVersion(1);

            var cells = new List<GridCell>();
            var stations = new List<ChargingStation>();
            var buffers = new List<BufferPosition>();
            for (var layer = 1; layer <= 2; layer++)
            {
                cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.South));

                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.West | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.None));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.South));

                cells.Add(new GridCell(version.Id, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Location, GridDirection.None));
                cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.ChargingStation, GridDirection.North));

                stations.Add(new ChargingStation(version.Id, $"CHG-L0{layer}", layer, 3, 4));
                buffers.Add(new BufferPosition(version.Id, $"BUF-DOOR-L0{layer}", layer, 2, 4, 1));
                buffers.Add(new BufferPosition(version.Id, $"BUF-SAFE-L0{layer}", layer, 3, 2, 1));

                await locations.AddRangeAsync(
                [
                    new Location($"R2-C01-L0{layer}", 2, 1, layer),
                    new Location($"R2-C02-L0{layer}", 2, 2, layer),
                ]);
            }

            await layouts.AddGridCellsAsync(cells);
            await layouts.AddChargingStationsAsync(stations);
            await layouts.AddBufferPositionsAsync(buffers);
            await layouts.AddDeviceInstancesAsync(
            [
                new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 15),
                new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 3, 4, 1, 45),
                new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
                new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            ]);
            await policies.AddAsync(new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90));
            await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 2));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-02 正在 1 层充电桩充电，SHUTTLE-01 在 1 层低电量 -> 应跨层去 2 层 CHG-L02 充电
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Charging, new Position(3, 4, 1), 45, ChargingState.Charging));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        fake.PostWakeup("xlayer-charge-start");

        // 自动驱动 LIFT-01 与 SHUTTLE-01 完成跨层充电，再上报充满并驱动完成安全离桩
        var handled = 0;
        var shuttle1Pos = new Position(2, 1, 1);
        var shuttle1Battery = 15.0;
        var shuttle1InHoist = false;
        string? shuttle1HoistId = null;
        var reportedFull = false;

        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline
            && notifier.CompletedEvents.All(e => e.TaskType != TransferTaskType.LeaveCharger))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);

                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttle1InHoist)
                    {
                        shuttle1Pos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus(
                            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                            shuttle1Pos, shuttle1Battery, IsLoaded: false, InHoist: true, HoistId: shuttle1HoistId));
                    }
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }
                    else if (cmd == DeviceCommands.EnterHoist)
                    {
                        shuttle1InHoist = true;
                        shuttle1HoistId = json.GetProperty("hoistId").GetString();
                    }
                    else if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttle1InHoist = false;
                        shuttle1HoistId = null;
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }

                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        shuttle1Pos, shuttle1Battery, ChargingState.NotCharging,
                        IsLoaded: false, InHoist: shuttle1InHoist, HoistId: shuttle1HoistId));
                }

                fake.PushCompleted(devId, corr);
            }

            if (!reportedFull
                && notifier.CompletedEvents.Any(e => e.TaskType == TransferTaskType.Charge)
                && shuttle1Pos == new Position(3, 4, 2))
            {
                reportedFull = true;
                shuttle1Battery = 95.0;
                fake.PushStatus(new DeviceStatus(
                    "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                    shuttle1Pos, shuttle1Battery, ChargingState.FullyCharged));
                fake.PostWakeup("xlayer-full-charged");
            }

            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.Charge);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.LeaveCharger);

        // 验证充电目标是 2 层 CHG-L02，且充满离桩最终停靠在安全待命格 (3,2,2)，绝未堵在门口 (2,4,2) 或瓶颈 (1,4,2)
        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var all = await tasks.ListAllAsync();
            var chargeTask = Assert.Single(all, t => t.Type == TransferTaskType.Charge);
            Assert.Equal("CHG-L02", chargeTask.TargetCode);

            var leaveTask = Assert.Single(all, t => t.Type == TransferTaskType.LeaveCharger);
            Assert.Equal("R3-C02-L02", leaveTask.TargetCode);

            // 验证 SHUTTLE-01 停靠在 (3,2,2) 后，从 2 层提升机等候格避开 (2,3,2) 仍可连通到达 CHG-L02 (2,3,4)
            var layouts = verifyScope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var warehouse = (await layouts.GetDefaultWarehouseAsync())!;
            var version = (await layouts.GetCurrentVersionAsync(warehouse.Id))!;
            var topology = WcsDemo.Wcs.Topology.WcsGridTopology.Build(
                warehouse,
                version,
                await layouts.ListGridCellsAsync(version.Id),
                await layouts.ListDeviceInstancesAsync(version.Id),
                await layouts.ListChargingStationsAsync(version.Id),
                await layouts.ListBufferPositionsAsync(version.Id));

            var planner = sp.GetRequiredService<WcsDemo.Wcs.Routing.RoutePlanner>();
            var parkedCoord = new WcsDemo.Wcs.Topology.GridCoord(2, 3, 2);
            var chargerL2 = new WcsDemo.Wcs.Topology.GridCoord(2, 3, 4);
            var hoistWaitCells = topology.GetNeighbors(new WcsDemo.Wcs.Topology.GridCoord(2, 1, 1))
                .Where(c => !topology.IsHoistAccess(c))
                .ToList();
            Assert.NotEmpty(hoistWaitCells);
            var dynamicAvoid = new HashSet<WcsDemo.Wcs.Topology.GridCoord> { parkedCoord };
            Assert.All(hoistWaitCells, waitCell =>
            {
                var path = planner.FindPath(
                    topology,
                    waitCell,
                    chargerL2,
                    isLoaded: false,
                    blockedCargoCells: new HashSet<WcsDemo.Wcs.Topology.GridCoord>(),
                    occupiedChargingStations: new HashSet<WcsDemo.Wcs.Topology.GridCoord>(),
                    dynamicAvoidCells: dynamicAvoid,
                    preferConflictFree: true,
                    allowFallbackOnDynamicBlock: false,
                    avoidGoalIfDynamicBlocked: true);
                Assert.NotNull(path);
            });
        }

        Assert.Equal(new Position(3, 2, 2), shuttle1Pos);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task IdleCharge_TriggersAfterIdleDelay_AndPreemptsImmediatelyMidRouteOnSameLayer()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // 单车 60%（低于 70% 闲时阈值、高于 20% 低电量阈值），停在离 CHG-L01(1,3,1) 较远的 (3,4,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 60));
        fake.PostWakeup("idle-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var reportDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < reportDeadline && stateStore.TryGet("SHUTTLE-01")?.HasReported != true)
            await Task.Delay(15);
        await Task.Delay(60);

        // 推进 9 分钟：未满 10 分钟不应生成闲时补电任务
        time.Advance(TimeSpan.FromMinutes(9));
        fake.PostWakeup("idle-9min");
        await Task.Delay(100);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge));
        }
        Assert.Empty(fake.SentTasks);

        // 再推进 1 分钟（累计 10 分钟）：应生成 ICH-* 闲时补电任务并开始按格向 CHG-L01 移动
        time.Advance(TimeSpan.FromMinutes(1));
        fake.PostWakeup("idle-10min");

        var dispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dispatchDeadline && fake.SentTasks.Count < 1)
            await Task.Delay(15);

        Assert.Single(fake.SentTasks);
        var firstStep = fake.SentTasks[0];
        Assert.Equal("SHUTTLE-01", firstStep.DeviceId);
        Assert.Equal(DeviceCommands.MoveTo, firstStep.Command);

        long idleTaskId;
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var idleTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge));
            Assert.StartsWith("ICH-", idleTask.TaskNo);
            Assert.Equal(TransferTaskStatus.Executing, idleTask.Status);
            idleTaskId = idleTask.Id;
        }

        // 在第 1 格 MoveTo 在途时下发业务移库任务：在途步未完成前不得中断
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-PREEMPT", "抢占测试物料", "1x1");
            var srcLoc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dstLoc = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            srcLoc.Occupy();
            var ctn = new Container("CTN-PREEMPT-1", item.Id, 5, srcLoc.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, dstLoc.Id, "test");
            bizTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Move)).Single().Id;
        }
        fake.PostWakeup("biz-enqueued");
        await Task.Delay(80);
        Assert.Single(fake.SentTasks);

        // 完成当前 1 格 MoveTo -> 闲时补电立即 Cancelled(PREEMPTED_BY_TASK)，穿梭车立刻改派执行业务任务
        var firstArgs = System.Text.Json.JsonSerializer.SerializeToElement(firstStep.Args);
        var midPos = new Position(firstArgs.GetProperty("row").GetInt32(), firstArgs.GetProperty("column").GetInt32(), 1);
        fake.PushAccepted(firstStep.DeviceId, firstStep.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, midPos, 59.8));
        fake.PushCompleted(firstStep.DeviceId, firstStep.CorrelationId);
        fake.PostWakeup("step1-done");

        var preemptDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < preemptDeadline && fake.SentTasks.Count < 2)
            await Task.Delay(15);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var idleTask = (await tasks.GetByIdAsync(idleTaskId))!;
            var bizTask = (await tasks.GetByIdAsync(bizTaskId))!;

            Assert.Equal(TransferTaskStatus.Cancelled, idleTask.Status);
            Assert.Equal("PREEMPTED_BY_TASK", idleTask.ErrorCode);
            Assert.Equal(TransferTaskStatus.Executing, bizTask.Status);
        }

        Assert.Empty(notifier.FailedEvents);
        Assert.Contains(notifier.CompletedEvents, e =>
            e.TaskId == idleTaskId
            && e.TaskType == TransferTaskType.IdleCharge
            && e.Status == TransferTaskStatus.Cancelled
            && e.ErrorCode == "PREEMPTED_BY_TASK");
        Assert.Equal("SHUTTLE-01", fake.SentTasks[1].DeviceId);

        // 驱动业务任务完成后再空闲 10 分钟：验证未被写入 _suppressedAutoBatteryTasks，仍可再次触发新的 ICH-*
        var handled = 1;
        var pos = midPos;
        var isLoaded = false;
        var bizDoneDeadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < bizDoneDeadline
            && notifier.CompletedEvents.All(e => e.TaskId != bizTaskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (cmd == DeviceCommands.MoveTo)
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), pos.Layer);
                else if (cmd == DeviceCommands.Fetch)
                    isLoaded = true;
                else if (cmd == DeviceCommands.Store)
                    isLoaded = false;

                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 58.0, IsLoaded: isLoaded));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(15);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == bizTaskId && e.Status == TransferTaskStatus.Completed);

        // 等待业务完成后的首拍记录新的空闲起始时间，再推进 10 分钟应生成第 2 个 ICH-* 任务
        fake.PostWakeup("after-biz-idle");
        await Task.Delay(60);
        time.Advance(TimeSpan.FromMinutes(10));
        fake.PostWakeup("second-idle-10min");

        var secondIdleDeadline = DateTime.UtcNow.AddSeconds(5);
        var idleCount = 0;
        while (DateTime.UtcNow < secondIdleDeadline && idleCount < 2)
        {
            using var s = sp.CreateScope();
            var tRepo = s.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            idleCount = (await tRepo.ListAllAsync(type: TransferTaskType.IdleCharge)).Count;
            if (idleCount < 2)
                await Task.Delay(20);
        }

        Assert.Equal(2, idleCount);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task IdleCharge_CrossLayerRidingHoist_WaitsUntilExitHoistBeforePreempting()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);

        // 构建 2 层仓，仅第 2 层 (1,3,2) 有充电桩 CHG-L02，逼迫 1 层穿梭车乘 LIFT-01 跨层闲时补电
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
            var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

            var warehouse = new Warehouse("跨层闲时补电打断仓", 3, 4, 2);
            await layouts.AddWarehouseAsync(warehouse);
            await db.SaveChangesAsync();
            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await layouts.AddVersionAsync(version);
            await db.SaveChangesAsync();
            warehouse.SetCurrentVersion(1);

            var cells = new List<GridCell>();
            for (var layer = 1; layer <= 2; layer++)
            {
                cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 1, 3, layer == 2 ? GridCellKind.ChargingStation : GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.Aisle, GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

                for (var col = 1; col <= 4; col++)
                    await locations.AddRangeAsync([new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer)]);
            }

            await layouts.AddGridCellsAsync(cells);
            await layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L02", 2, 1, 3)]);
            await layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1)]);
            await layouts.AddDeviceInstancesAsync(
            [
                new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 60),
                new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
                new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            ]);
            await policies.AddAsync(new ChargingPolicy());
            await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 位于 1 层 LIFT-01 外侧等候格 (2,1,1)，LIFT-01 已在 1 层，触发闲时补电后直接进入 EnteringHoist
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 60));
        fake.PostWakeup("xlayer-idle-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var repDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < repDeadline && stateStore.TryGet("SHUTTLE-01")?.HasReported != true)
            await Task.Delay(15);
        await Task.Delay(60);

        time.Advance(TimeSpan.FromMinutes(10));
        fake.PostWakeup("xlayer-idle-10min");

        var enterDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < enterDeadline && !fake.SentTasks.Any(t => t.Command == DeviceCommands.EnterHoist))
            await Task.Delay(15);

        var enterStep = Assert.Single(fake.SentTasks, t => t.Command == DeviceCommands.EnterHoist);
        long idleTaskId;
        using (var s = sp.CreateScope())
        {
            var tasks = s.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var idleTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge));
            Assert.Equal("CHG-L02", idleTask.TargetCode);
            idleTaskId = idleTask.Id;
        }

        // 在 EnteringHoist 阶段下发 2 层业务任务：必须等待出梯后再打断
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-XLAYER-PREEMPT", TransferTaskType.Move, 70, "R2-C02-L02", "R2-C03-L02");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-during-entering");
        await Task.Delay(80);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(idleTaskId))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        // 1. 完成 EnterHoist -> 推进到 MovingLift，期间闲时补电不得中止
        fake.PushAccepted(enterStep.DeviceId, enterStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 59.8, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted(enterStep.DeviceId, enterStep.CorrelationId);

        var liftMoveDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < liftMoveDeadline
            && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
        {
            await Task.Delay(15);
        }

        var liftStep = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(idleTaskId))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        // 2. 完成 LIFT-01 升至 2 层 -> 推进到 ExitingHoist，期间仍不得中止
        fake.PushAccepted(liftStep.DeviceId, liftStep.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 2), 59.8, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted(liftStep.DeviceId, liftStep.CorrelationId);

        var exitDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < exitDeadline
            && !fake.SentTasks.Any(t => t.Command == DeviceCommands.ExitHoist))
        {
            await Task.Delay(15);
        }

        var exitStep = Assert.Single(fake.SentTasks, t => t.Command == DeviceCommands.ExitHoist);
        var exitArgs = System.Text.Json.JsonSerializer.SerializeToElement(exitStep.Args);
        var exitPos = new Position(exitArgs.GetProperty("row").GetInt32(), exitArgs.GetProperty("column").GetInt32(), 2);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(idleTaskId))!.Status);
        }

        // 3. 完成 ExitHoist -> 释放提升机，在进入尾段前往 CHG-L02 的 ShuttleMoveStage 之前立刻取消闲时补电并启动业务任务
        fake.PushAccepted(exitStep.DeviceId, exitStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            exitPos, 59.6, IsLoaded: false, InHoist: false, HoistId: null));
        fake.PushCompleted(exitStep.DeviceId, exitStep.CorrelationId);

        var bizStartDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < bizStartDeadline && fake.SentTasks.Count < 4)
            await Task.Delay(15);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();

            var idleTask = (await tasks.GetByIdAsync(idleTaskId))!;
            var bizTask = (await tasks.GetByIdAsync(bizTaskId))!;
            Assert.Equal(TransferTaskStatus.Cancelled, idleTask.Status);
            Assert.Equal("PREEMPTED_BY_TASK", idleTask.ErrorCode);
            Assert.Equal(TransferTaskStatus.Executing, bizTask.Status);

            // 闲时补电仅执行了 EnterHoist / Lift MoveTo / ExitHoist，绝未下发前往充电桩的尾段 MoveTo
            var idleSteps = await steps.ListByTaskAsync(idleTaskId);
            Assert.Equal(3, idleSteps.Count);
            Assert.DoesNotContain(idleSteps, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.MoveTo);

            var bizSteps = await steps.ListByTaskAsync(bizTaskId);
            Assert.NotEmpty(bizSteps);
            Assert.All(bizSteps, s => Assert.Equal("SHUTTLE-01", s.DeviceId));
        }

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "OTHER"));
        Assert.True(reservations.IsHoistShaftFree("LIFT-01"));
        Assert.Empty(notifier.FailedEvents);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task IdleCharge_PrefersTrulyIdleShuttle_OverIdleChargeEnRouteShuttle()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 电量 60% 且紧邻业务起点 R2-C01-L01；SHUTTLE-02 电量 85%（纯空闲不触发闲时补电）且离业务起点更远 (3,4,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 60));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 85));
        fake.PostWakeup("prefer-idle-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var repDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < repDeadline
            && (stateStore.TryGet("SHUTTLE-01")?.HasReported != true
                || stateStore.TryGet("SHUTTLE-02")?.HasReported != true))
        {
            await Task.Delay(15);
        }
        await Task.Delay(60);

        // 推进 10 分钟：仅 SHUTTLE-01 触发闲时补电并开始赴桩
        time.Advance(TimeSpan.FromMinutes(10));
        fake.PostWakeup("prefer-idle-10min");

        var idleStartDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < idleStartDeadline && fake.SentTasks.Count < 1)
            await Task.Delay(15);

        Assert.Equal("SHUTTLE-01", fake.SentTasks[0].DeviceId);

        // 下发起点在 (2,1,1) 的业务任务：尽管 SHUTTLE-01 更近，但必须优先选纯空闲的 SHUTTLE-02（Tier 0 > Tier 1）
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-PREFER-TIER0", TransferTaskType.Move, 70, "R2-C01-L01", "R2-C02-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-tier0-check");

        var bizDispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < bizDispatchDeadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02"))
            await Task.Delay(15);

        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");

        // 继续驱动 SHUTTLE-01 完成闲时补电到达 CHG-L01 (1,3,1)
        var handled = 0;
        var s1Pos = new Position(2, 1, 1);
        var finishDeadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < finishDeadline
            && notifier.CompletedEvents.All(e => e.TaskType != TransferTaskType.IdleCharge))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                if (devId != "SHUTTLE-01")
                    continue;
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                if (cmd == DeviceCommands.MoveTo)
                    s1Pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, s1Pos, 59.5));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(15);
        }

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var idleTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge));
            Assert.Equal(TransferTaskStatus.Completed, idleTask.Status);

            var bizSteps = await steps.ListByTaskAsync(bizTaskId);
            Assert.NotEmpty(bizSteps);
            Assert.All(bizSteps, s => Assert.Equal("SHUTTLE-02", s.DeviceId));
        }

        Assert.Equal(new Position(1, 3, 1), s1Pos);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargingShuttle_AboveInterruptibleThreshold_StopsChargingAndExecutesTask_IncludingCrossLayer()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 正在第 2 层充电桩 CHG-L02(1,3,2) 充电，电量 55%（> 50% 可中断阈值）
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 2), 55, ChargingState.Charging));
        fake.PostWakeup("charging-l2-seed");

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var stationCoordL2 = new WcsDemo.Wcs.Topology.GridCoord(2, 1, 3);
        var lockDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < lockDeadline && !reservations.IsChargingStationOccupiedByOther(stationCoordL2, "OTHER"))
            await Task.Delay(15);

        Assert.True(reservations.IsChargingStationOccupiedByOther(stationCoordL2, "OTHER"));

        // 下发 1 层业务任务（不先推回 Idle 状态，验证在 StopCharging 回包抵达前 HoistTransferStage 也能无卡死推进）
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-INT-XLAYER", TransferTaskType.Move, 70, "R2-C01-L01", "R2-C02-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-l1-interrupt-charging");

        var dispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dispatchDeadline
            && (!fake.SentStopChargings.Contains("SHUTTLE-01")
                || !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-01")
                || !fake.SentTasks.Any(t => t.DeviceId is "LIFT-01" or "LIFT-02")))
        {
            await Task.Delay(15);
        }

        Assert.Contains("SHUTTLE-01", fake.SentStopChargings);
        Assert.False(reservations.IsChargingStationOccupiedByOther(stationCoordL2, "OTHER"));
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01" && t.Command == DeviceCommands.MoveTo);
        Assert.Contains(fake.SentTasks, t => t.DeviceId is "LIFT-01" or "LIFT-02" && t.Command == DeviceCommands.MoveTo);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var bizTask = (await tasks.GetByIdAsync(bizTaskId))!;
            Assert.Equal(TransferTaskStatus.Executing, bizTask.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargingShuttle_AtOrBelowInterruptibleThreshold_DoesNotInterrupt()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // 唯一穿梭车在 CHG-L01 充电中且电量恰好 50%（<= 50%，不可中断）
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), 50, ChargingState.Charging));
        fake.PostWakeup("charging-50-seed");

        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-WAIT-OVER-50", TransferTaskType.Move, 70, "R2-C01-L01", "R2-C02-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-at-50");
        await Task.Delay(150);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }
        Assert.Empty(fake.SentStopChargings);
        Assert.Empty(fake.SentTasks);

        // 电量升至 51%（严格 > 50%）-> 立即发送 StopCharging 并启动业务任务
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), 51, ChargingState.Charging));
        fake.PostWakeup("charging-51");

        var dispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dispatchDeadline
            && (!fake.SentStopChargings.Contains("SHUTTLE-01") || fake.SentTasks.Count < 1))
        {
            await Task.Delay(15);
        }

        Assert.Contains("SHUTTLE-01", fake.SentStopChargings);
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01");
        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargingShuttle_PrefersIdleShuttle_OverInterruptibleChargingShuttle()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        // SHUTTLE-01 充电中 65% 且紧邻起点 R2-C03-L01；SHUTTLE-02 纯空闲 80% 但在较远的 (3,4,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), 65, ChargingState.Charging));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 80));
        fake.PostWakeup("prefer-idle-over-chg-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var repDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < repDeadline
            && (stateStore.TryGet("SHUTTLE-01")?.HasReported != true
                || stateStore.TryGet("SHUTTLE-02")?.HasReported != true))
        {
            await Task.Delay(15);
        }

        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-PREFER-IDLE-OVER-CHG", TransferTaskType.Move, 70, "R2-C03-L01", "R2-C04-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-prefer-idle-over-chg");

        var dispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dispatchDeadline && fake.SentTasks.Count < 1)
            await Task.Delay(15);

        Assert.Equal("SHUTTLE-02", fake.SentTasks[0].DeviceId);
        Assert.Empty(fake.SentStopChargings);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(bizTaskId))!.Status);
            var bizSteps = await steps.ListByTaskAsync(bizTaskId);
            Assert.NotEmpty(bizSteps);
            Assert.All(bizSteps, s => Assert.Equal("SHUTTLE-02", s.DeviceId));
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task IdleCharge_SameLayerMoveTo_TaskCompletedBeforeStatusReport_WaitsForStatusBeforeCancellingAndPreservesPhysicalCell()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 4, 1), 60));
        fake.PostWakeup("race-same-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var repDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < repDeadline && stateStore.TryGet("SHUTTLE-01")?.HasReported != true)
            await Task.Delay(15);
        await Task.Delay(60);

        time.Advance(TimeSpan.FromMinutes(10));
        fake.PostWakeup("race-same-10min");

        var step1Deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < step1Deadline && fake.SentTasks.Count < 1)
            await Task.Delay(15);

        var step1 = Assert.Single(fake.SentTasks);
        var step1Args = System.Text.Json.JsonSerializer.SerializeToElement(step1.Args);
        var currPos = new Position(step1Args.GetProperty("row").GetInt32(), step1Args.GetProperty("column").GetInt32(), 1);
        var currCoord = new WcsDemo.Wcs.Topology.GridCoord(1, currPos.Row, currPos.Column);
        var prevCoord = new WcsDemo.Wcs.Topology.GridCoord(1, 3, 4);

        long idleTaskId;
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            idleTaskId = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge)).Id;
            var biz = new TransferTask("MV-RACE-SAME", TransferTaskType.Move, 70, "R2-C01-L01", "R2-C02-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }

        // 模拟真实模拟器时序：命令受理后设备进入 Busy（坐标仍为 prev），随后先到 TaskCompleted、下一拍才到 StatusReport
        fake.PushAccepted(step1.DeviceId, step1.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy, new Position(3, 4, 1), 60));
        fake.PostWakeup("race-same-biz");
        await Task.Delay(80);

        // Tick N：仅推 TaskCompleted，暂不推 StatusReport
        fake.PushCompleted(step1.DeviceId, step1.CorrelationId);
        fake.PostWakeup("race-same-completed-only");
        await Task.Delay(100);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var physicalBeforeStatus = reservations.GetPhysicalCellsByOthers("OTHER");
        Assert.Contains(currCoord, physicalBeforeStatus);
        Assert.DoesNotContain(prevCoord, physicalBeforeStatus);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(idleTaskId))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }
        Assert.Single(fake.SentTasks);

        // Tick N+1：StatusReport(Idle, curr) 到达 -> 此时安全取消 IdleCharge 并派发业务任务
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, currPos, 59.8));
        fake.PostWakeup("race-same-status-arrived");

        var bizDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < bizDeadline && fake.SentTasks.Count < 2)
            await Task.Delay(15);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var idleTask = (await tasks.GetByIdAsync(idleTaskId))!;
            var bizTask = (await tasks.GetByIdAsync(bizTaskId))!;
            Assert.Equal(TransferTaskStatus.Cancelled, idleTask.Status);
            Assert.Equal("PREEMPTED_BY_TASK", idleTask.ErrorCode);
            Assert.Equal(TransferTaskStatus.Executing, bizTask.Status);
        }

        Assert.Contains(currCoord, reservations.GetPhysicalCellsByOthers("OTHER"));
        Assert.DoesNotContain(prevCoord, reservations.GetPhysicalCellsByOthers("OTHER"));
        Assert.Empty(notifier.FailedEvents);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task IdleCharge_CrossLayerExitHoist_TaskCompletedBeforeStatusReport_WaitsForStatusBeforeCancellingAndPreservesExitLocks()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
            var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

            var warehouse = new Warehouse("跨层出梯竞态仓", 3, 4, 2);
            await layouts.AddWarehouseAsync(warehouse);
            await db.SaveChangesAsync();
            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await layouts.AddVersionAsync(version);
            await db.SaveChangesAsync();
            warehouse.SetCurrentVersion(1);

            var cells = new List<GridCell>();
            for (var layer = 1; layer <= 2; layer++)
            {
                cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 1, 3, layer == 2 ? GridCellKind.ChargingStation : GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.Aisle, GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

                for (var col = 1; col <= 4; col++)
                    await locations.AddRangeAsync([new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer)]);
            }

            await layouts.AddGridCellsAsync(cells);
            await layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L02", 2, 1, 3)]);
            await layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1)]);
            await layouts.AddDeviceInstancesAsync(
            [
                new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 60),
                new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
                new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            ]);
            await policies.AddAsync(new ChargingPolicy());
            await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 60));
        fake.PostWakeup("race-xlayer-seed");

        var stateStore = sp.GetRequiredService<WcsDemo.Wcs.State.DeviceStateStore>();
        var repDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < repDeadline && stateStore.TryGet("SHUTTLE-01")?.HasReported != true)
            await Task.Delay(15);
        await Task.Delay(60);

        time.Advance(TimeSpan.FromMinutes(10));
        fake.PostWakeup("race-xlayer-10min");

        var enterDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < enterDeadline && !fake.SentTasks.Any(t => t.Command == DeviceCommands.EnterHoist))
            await Task.Delay(15);
        var enterStep = Assert.Single(fake.SentTasks, t => t.Command == DeviceCommands.EnterHoist);

        long idleTaskId;
        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            idleTaskId = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.IdleCharge)).Id;
            var biz = new TransferTask("MV-RACE-XLAYER", TransferTaskType.Move, 70, "R2-C02-L02", "R2-C03-L02");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("race-xlayer-biz");
        await Task.Delay(60);

        // 完成 EnterHoist & LIFT-01 MoveTo(layer=2)
        fake.PushAccepted(enterStep.DeviceId, enterStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 59.8, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted(enterStep.DeviceId, enterStep.CorrelationId);

        var liftDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < liftDeadline
            && !fake.SentTasks.Any(t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo))
        {
            await Task.Delay(15);
        }
        var liftStep = Assert.Single(fake.SentTasks, t => t.DeviceId == "LIFT-01" && t.Command == DeviceCommands.MoveTo);

        fake.PushAccepted(liftStep.DeviceId, liftStep.CorrelationId);
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 2), 59.8, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        fake.PushCompleted(liftStep.DeviceId, liftStep.CorrelationId);

        var exitDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < exitDeadline && !fake.SentTasks.Any(t => t.Command == DeviceCommands.ExitHoist))
            await Task.Delay(15);
        var exitStep = Assert.Single(fake.SentTasks, t => t.Command == DeviceCommands.ExitHoist);
        var exitArgs = System.Text.Json.JsonSerializer.SerializeToElement(exitStep.Args);
        var exitPos = new Position(exitArgs.GetProperty("row").GetInt32(), exitArgs.GetProperty("column").GetInt32(), 2);
        var exitCoord = new WcsDemo.Wcs.Topology.GridCoord(2, exitPos.Row, exitPos.Column);

        // ExitHoist 受理后穿梭车仍处于 Busy + InHoist=true；Tick N 仅到达 TaskCompleted（StatusReport 尚未到达）
        fake.PushAccepted(exitStep.DeviceId, exitStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy,
            new Position(1, 1, 2), 59.8, IsLoaded: false, InHoist: true, HoistId: "LIFT-01"));
        fake.PostWakeup("race-xlayer-exit-busy");
        await Task.Delay(60);

        fake.PushCompleted(exitStep.DeviceId, exitStep.CorrelationId);
        fake.PostWakeup("race-xlayer-exit-completed-only");
        await Task.Delay(100);

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        // 在 StatusReport 抵达前：不得提前取消 IdleCharge，不得清空 TargetExitCoord 物理占位，不得重新锁定轿厢，不得下发尾段 MoveTo
        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "OTHER"));
        Assert.Contains(exitCoord, reservations.GetPhysicalCellsByOthers("OTHER"));
        Assert.Equal(3, fake.SentTasks.Count);
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(idleTaskId))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        // Tick N+1：StatusReport(Idle, exitPos, InHoist=false) 抵达 -> 立即取消 IdleCharge 并派发业务任务
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            exitPos, 59.6, IsLoaded: false, InHoist: false, HoistId: null));
        fake.PostWakeup("race-xlayer-exit-status-arrived");

        var bizStartDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < bizStartDeadline && fake.SentTasks.Count < 4)
            await Task.Delay(15);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var idleTask = (await tasks.GetByIdAsync(idleTaskId))!;
            var bizTask = (await tasks.GetByIdAsync(bizTaskId))!;
            Assert.Equal(TransferTaskStatus.Cancelled, idleTask.Status);
            Assert.Equal("PREEMPTED_BY_TASK", idleTask.ErrorCode);
            Assert.Equal(TransferTaskStatus.Executing, bizTask.Status);
            Assert.Equal(3, (await steps.ListByTaskAsync(idleTaskId)).Count);
        }

        Assert.True(reservations.IsHoistCabinFree("LIFT-01", "OTHER"));
        Assert.Contains(exitCoord, reservations.GetPhysicalCellsByOthers("OTHER"));
        Assert.Empty(notifier.FailedEvents);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ChargingShuttle_SendStopChargingReturnsFalse_KeepsTaskQueuedAndPreservesChargerLock()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 1), 55, ChargingState.Charging));
        fake.PostWakeup("stop-fail-seed");

        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        var stationCoord = new WcsDemo.Wcs.Topology.GridCoord(1, 1, 3);
        var lockDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < lockDeadline && !reservations.IsChargingStationOccupiedByOther(stationCoord, "OTHER"))
            await Task.Delay(15);

        fake.StopChargingResultOverride = _ => false;

        long bizTaskId;
        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var biz = new TransferTask("MV-STOP-FAIL", TransferTaskType.Move, 70, "R2-C01-L01", "R2-C02-L01");
            await tasks.AddAsync(biz);
            await uow.SaveChangesAsync();
            bizTaskId = biz.Id;
        }
        fake.PostWakeup("biz-stop-fail");

        var stopCallDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < stopCallDeadline && !fake.SentStopChargings.Contains("SHUTTLE-01"))
            await Task.Delay(15);
        await Task.Delay(100);

        // SendStopChargingAsync 返回 false 时：任务保持 Queued、未释放充电桩锁、未下发步进、未报失败
        Assert.Contains("SHUTTLE-01", fake.SentStopChargings);
        Assert.True(reservations.IsChargingStationOccupiedByOther(stationCoord, "OTHER"));
        Assert.Empty(fake.SentTasks);
        Assert.Empty(notifier.FailedEvents);
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        // 恢复 SendStopChargingAsync 返回 true -> 业务任务立即放行并释放充电桩锁
        fake.StopChargingResultOverride = null;
        fake.PostWakeup("biz-stop-recover");

        var dispatchDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dispatchDeadline && fake.SentTasks.Count < 1)
            await Task.Delay(15);

        Assert.False(reservations.IsChargingStationOccupiedByOther(stationCoord, "OTHER"));
        Assert.Contains(fake.SentTasks, t => t.DeviceId == "SHUTTLE-01");
        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(bizTaskId))!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InboundTask_StaysQueuedWhileLoadedShuttleIsOnSourceConveyor_StartsAfterShuttleLeaves()
    {
        var dbName = $"wcs-loaded-shuttle-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long inboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var item = await items.CreateAsync("SKU-LC-1", "防撞测试物料", "1x1");
            var order = await inbound.CreateAsync("IN-LC-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
            inboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // SHUTTLE-01 载货停在源输送线格 (3,1,1)，SHUTTLE-02 空载空闲可接单，CONVEYOR-01 空闲无货
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        fake.PostWakeup("blocked-by-loaded-shuttle");
        await Task.Delay(120);

        // 入库任务必须保持 Queued，且不得向 CONVEYOR-01 下发 Transfer
        Assert.Empty(fake.SentTasks);
        using (var checkScope = sp.CreateScope())
        {
            var task = await checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>().GetByIdAsync(inboundTaskId);
            Assert.Equal(TransferTaskStatus.Queued, task!.Status);
        }

        // 即使载货穿梭车进入 Fault 或 Offline，仍物理停留在 (3,1,1)，同样不得启动入库
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Fault, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PostWakeup("blocked-by-faulted-loaded-shuttle");
        await Task.Delay(80);
        Assert.Empty(fake.SentTasks);

        fake.PushDisconnected("SHUTTLE-01", "TEST_OFFLINE");
        fake.PostWakeup("blocked-by-offline-loaded-shuttle");
        await Task.Delay(80);
        Assert.Empty(fake.SentTasks);

        // 载货穿梭车恢复并驶离输送线格至 (2,1,1) 后，入库任务应自动启动并下发 CONVEYOR-01 Transfer
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PostWakeup("loaded-shuttle-left");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        var firstCmd = Assert.Single(fake.SentTasks);
        Assert.Equal("CONVEYOR-01", firstCmd.DeviceId);
        Assert.Equal(DeviceCommands.Transfer, firstCmd.Command);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InboundTask_StartsNormallyWhenEmptyShuttleIsOnSourceConveyor()
    {
        var dbName = $"wcs-empty-shuttle-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-EC-1", "空车放行物料", "1x1");
            var order = await inbound.CreateAsync("IN-EC-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 空载穿梭车停在源输送线格 (3,1,1)，不应阻塞入库启动
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: false));
        fake.PostWakeup("empty-shuttle-ok");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SecondInboundTask_WaitsUntilFirstLoadedShuttleLeavesConveyorCellAfterFetch()
    {
        var dbName = $"wcs-two-inbound-leave-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item1 = await items.CreateAsync("SKU-TL-1", "物料1", "1x1");
            var item2 = await items.CreateAsync("SKU-TL-2", "物料2", "1x1");
            var order = await inbound.CreateAsync("IN-TL-2", [new OrderLineInput(item1.Id, 5), new OrderLineInput(item2.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PostWakeup("start");

        // 1. 驱动首单完成 Conveyor.Transfer -> Shuttle MoveTo(3,1,1) -> Fetch，但不执行首车离开 (3,1,1) 的 MoveTo
        var handled = 0;
        var fetchDone = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !fetchDone)
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (devId == "CONVEYOR-01")
                {
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: true));
                    fake.PushCompleted(devId, corr);
                    continue;
                }

                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : 3;
                var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
                if (cmd == DeviceCommands.Fetch)
                {
                    fetchDone = true;
                    fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 84, IsLoaded: true));
                    fake.PushCompleted(devId, corr);
                    break;
                }

                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, new Position(row, col, 1), 84, IsLoaded: false));
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.True(fetchDone);
        // 等待首车收到离开 (3,1,1) 的第一步 MoveTo，但尚未完成（首车仍在 (3,1,1) 载货）
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && handled >= fake.SentTasks.Count)
            await Task.Delay(20);

        await Task.Delay(120);
        // 首车仍载货停在 (3,1,1) 期间，CONVEYOR-01 绝不可下发第二条入库输送
        Assert.Equal(1, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));

        // 2. 完成首车离开 (3,1,1) 的第一步 MoveTo，上报新坐标离开输送线格
        var leaveStep = fake.SentTasks[handled++];
        Assert.Equal(DeviceCommands.MoveTo, leaveStep.Command);
        var leaveJson = System.Text.Json.JsonSerializer.SerializeToElement(leaveStep.Args);
        var nextRow = leaveJson.GetProperty("row").GetInt32();
        var nextCol = leaveJson.GetProperty("column").GetInt32();
        Assert.NotEqual((3, 1), (nextRow, nextCol));
        fake.PushAccepted(leaveStep.DeviceId, leaveStep.CorrelationId);
        fake.PushStatus(new DeviceStatus(leaveStep.DeviceId, DeviceType.Shuttle, DeviceState.Idle, new Position(nextRow, nextCol, 1), 83, IsLoaded: true));
        fake.PushCompleted(leaveStep.DeviceId, leaveStep.CorrelationId);

        // 3. 首车载货离开后，第二笔入库立即启动并下发第二条 CONVEYOR-01 Transfer
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer) < 2)
            await Task.Delay(20);

        Assert.Equal(2, fake.SentTasks.Count(s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer));
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ExecutingInboundStage_WaitsWithoutAcquiringConveyorPortLockWhenLoadedShuttleIsOnConveyor()
    {
        var dbName = $"wcs-exec-inbound-wait-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        string taskNo;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Common.IUnitOfWork>();
            var item = await items.CreateAsync("SKU-EW-1", "执行态等待物料", "1x1");
            var order = await inbound.CreateAsync("IN-EW-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
            var task = (await tasks.ListAllAsync(type: TransferTaskType.Inbound)).Single();
            task.Start();
            await uow.SaveChangesAsync();
            taskId = task.Id;
            taskNo = task.TaskNo;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        await engine.StartAsync(CancellationToken.None);

        // 先让引擎初始化拓扑并上报设备状态，SHUTTLE-01 载货停在输送线格 (3,1,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        fake.PostWakeup("init-executing-inbound");
        await Task.Delay(150);

        // 执行态恢复的入库任务首阶段为 ConveyorTransferStage(IsInbound=true)：
        // 必须等待载货车离开，不得下发 Transfer，且不得提前占用 ConveyorPort 锁（防止死锁）
        Assert.Empty(fake.SentTasks);
        Assert.False(reservations.IsConveyorPortOccupied("CONVEYOR-01"));
        Assert.Contains(notifier.WaitingEvents, w => w.TaskId == taskId && w.TaskNo == taskNo);

        // 载货车驶离 (3,1,1) 后，入库阶段立即自动推进并下发 Transfer
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 84, IsLoaded: true));
        fake.PostWakeup("unblock-executing-inbound");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InboundTask_StaysQueuedWhenLoadedShuttleHoldsConveyorCellWindowReservation()
    {
        var dbName = $"wcs-window-loaded-conv-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-WL-1", "窗口防撞物料", "1x1");
            var order = await inbound.CreateAsync("IN-WL-1", [new OrderLineInput(item.Id, 5)]);
            await inbound.ReceiveAsync(order.OrderNo);
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // SHUTTLE-01 载货位于相邻格 (2,1,1)，但已持有进入输送线格 (3,1,1) 的前瞻窗口预约
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1), IsLoaded: false));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85, IsLoaded: false));
        Assert.True(reservations.TryAcquireMoveWindow(
            "SHUTTLE-01", 999, [new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1), new WcsDemo.Wcs.Topology.GridCoord(1, 3, 1)], windowAhead: 2, out _));

        fake.PostWakeup("blocked-by-loaded-window");
        await Task.Delay(120);
        Assert.Empty(fake.SentTasks);

        // 释放窗口预约后，入库任务立即启动
        reservations.ReleaseUnusedWindow("SHUTTLE-01", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 1));
        fake.PostWakeup("window-released");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);

        Assert.Contains(fake.SentTasks, s => s.DeviceId == "CONVEYOR-01" && s.Command == DeviceCommands.Transfer);
        await engine.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// 构造单层 3×4 严格深巷道清障/恢复单测布局：
    /// Row 1 为上通道 + BUF-1(1,4)；Row 2 为盲巷库位行 R2-C01(入口)→R2-C02(外层)→R2-C03(里层)→R2-C04；
    /// Row 3 为下通道 + BUF-2(3,4)；同层两台空闲穿梭车 SHUTTLE-01(1,2,1) 与 SHUTTLE-02(3,2,1)。
    /// </summary>
    private static async Task<(long Buf1Id, long Buf2Id)> SeedDeepAlleyClearanceRestoreLayoutAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("深巷道清障恢复单测仓", 3, 4, 1);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Aisle, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 1, 4, GridCellKind.Buffer, GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.West),

            new(version.Id, 1, 3, 1, GridCellKind.Conveyor, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 3, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 3, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 3, 4, GridCellKind.Buffer, GridDirection.West),
        };

        for (var col = 1; col <= 4; col++)
            await locations.AddRangeAsync([new Location($"R2-C{col:D2}-L01", 2, col, 1)]);

        await layouts.AddGridCellsAsync(cells);

        var buf1 = new BufferPosition(version.Id, "BUF-1", 1, 1, 4, 1);
        var buf2 = new BufferPosition(version.Id, "BUF-2", 1, 3, 4, 1);
        await layouts.AddBufferPositionsAsync([buf1, buf2]);

        await layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
            new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 3, 2, 1, 85),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
        ]);

        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
        await db.SaveChangesAsync();

        return (buf1.Id, buf2.Id);
    }

    private static void DrivePendingShuttleCommands(
        FakeDeviceClientManager fake,
        ref int handledCount,
        Dictionary<string, (int Row, int Col, int Layer, bool Loaded)> shuttleState,
        List<(string DeviceId, int Row, int Col, bool Loaded)>? moveTrace = null)
    {
        while (handledCount < fake.SentTasks.Count)
        {
            var (devId, corr, cmd, args) = fake.SentTasks[handledCount++];
            fake.PushAccepted(devId, corr);

            if (shuttleState.TryGetValue(devId, out var cur))
            {
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : cur.Row;
                    var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : cur.Col;
                    var layer = json.TryGetProperty("layer", out var l) ? l.GetInt32() : cur.Layer;
                    cur = (row, col, layer, cur.Loaded);
                    moveTrace?.Add((devId, row, col, cur.Loaded));
                }
                else if (cmd == DeviceCommands.Fetch)
                {
                    cur = (cur.Row, cur.Col, cur.Layer, true);
                }
                else if (cmd == DeviceCommands.Store)
                {
                    cur = (cur.Row, cur.Col, cur.Layer, false);
                }

                shuttleState[devId] = cur;
                fake.PushStatus(new DeviceStatus(
                    devId, DeviceType.Shuttle, DeviceState.Idle,
                    new Position(cur.Row, cur.Col, cur.Layer), 84, IsLoaded: cur.Loaded));
            }

            fake.PushCompleted(devId, corr);
        }
    }

    [Fact]
    public async Task ClearanceTasks_SameParent_DispatchedStrictlyOuterToInnerOneByOne()
    {
        var dbName = $"wcs-clr-serial-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        var (buf1Id, buf2Id) = await SeedDeepAlleyClearanceRestoreLayoutAsync(sp);

        long c1Id;
        long c2Id;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var moveOrders = scope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-CLR-S", "清障串行物料", "1x1");
            var loc22 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var loc23 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            var loc24 = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            loc22.Occupy();
            loc23.Occupy();
            loc24.Occupy();
            var ctnOuter = new Container("CTN-OUTER", item.Id, 5, loc22.Id);
            var ctnInner = new Container("CTN-INNER", item.Id, 5, loc23.Id);
            var ctnTarget = new Container("CTN-TARGET", item.Id, 5, loc24.Id);
            await containers.AddAsync(ctnOuter);
            await containers.AddAsync(ctnInner);
            await containers.AddAsync(ctnTarget);
            await db.SaveChangesAsync();

            loc22.Reserve();
            loc23.Reserve();
            loc24.Reserve();

            var parentTask = new TransferTask("TSK-PAR-CLR-1", TransferTaskType.Outbound, 60, loc24.Code, "CONVEYOR-01", "OUT-PAR-1");
            parentTask.MarkWaitingForClearance();
            await tasks.AddAsync(parentTask);
            await db.SaveChangesAsync();

            var clrOrder1 = new MoveOrder("CLR-SER-01", parentTask.Id);
            clrOrder1.AddClearanceLine(ctnOuter.Id, loc22.Id, buf1Id);
            clrOrder1.Start();
            await moveOrders.AddAsync(clrOrder1);
            var c1 = new TransferTask("TSK-CLR-01", TransferTaskType.Clearance, 90, loc22.Code, "BUF-1", clrOrder1.OrderNo, parentTask.Id);
            await tasks.AddAsync(c1);
            await db.SaveChangesAsync();

            var clrOrder2 = new MoveOrder("CLR-SER-02", parentTask.Id);
            clrOrder2.AddClearanceLine(ctnInner.Id, loc23.Id, buf2Id);
            clrOrder2.Start();
            await moveOrders.AddAsync(clrOrder2);
            var c2 = new TransferTask("TSK-CLR-02", TransferTaskType.Clearance, 90, loc23.Code, "BUF-2", clrOrder2.OrderNo, parentTask.Id);
            await tasks.AddAsync(c2);
            await db.SaveChangesAsync();

            Assert.True(c1.Id < c2.Id);
            c1Id = c1.Id;
            c2Id = c2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("start-clearance-serial");

        // 等待首次派单
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        await Task.Delay(120);

        // 断言仅 C1 进入 Executing，C2 保持 Queued，且仅有 1 台穿梭车出发，另一台未收到任何 MoveTo
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var c1State = (await tasks.GetByIdAsync(c1Id))!;
            var c2State = (await tasks.GetByIdAsync(c2Id))!;
            Assert.Equal(TransferTaskStatus.Executing, c1State.Status);
            Assert.Equal(TransferTaskStatus.Queued, c2State.Status);
        }

        var dispatchedShuttlesBeforeC1Done = fake.SentTasks
            .Where(s => s.Command == DeviceCommands.MoveTo)
            .Select(s => s.DeviceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Single(dispatchedShuttlesBeforeC1Done);

        // 模拟 C1 完成全部步骤（MoveTo -> Fetch -> MoveTo -> Store）及 WMS 回调落账
        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (1, 2, 1, false),
            ["SHUTTLE-02"] = (3, 2, 1, false),
        };
        var handled = 0;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != c1Id))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == c1Id);

        using (var postC1Scope = sp.CreateScope())
        {
            var tasks = postC1Scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var locations = postC1Scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            Assert.Equal(TransferTaskStatus.Completed, (await tasks.GetByIdAsync(c1Id))!.Status);
            Assert.Equal(LocationStatus.Free, (await locations.GetByCodeAsync("R2-C02-L01"))!.Status);
        }

        // C1 Completed 后，C2 应立即进入 Executing 并派车出发
        deadline = DateTime.UtcNow.AddSeconds(5);
        TransferTaskStatus c2StatusAfterC1 = TransferTaskStatus.Queued;
        while (DateTime.UtcNow < deadline)
        {
            using var scope = sp.CreateScope();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            c2StatusAfterC1 = (await tasks.GetByIdAsync(c2Id))!.Status;
            if (c2StatusAfterC1 == TransferTaskStatus.Executing && fake.SentTasks.Count > handled)
                break;
            await Task.Delay(20);
        }

        Assert.Equal(TransferTaskStatus.Executing, c2StatusAfterC1);
        Assert.True(fake.SentTasks.Count > handled);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ClearanceTasks_PredecessorFailed_BlocksInnerClearanceUntilRequeuedAndCompleted()
    {
        var dbName = $"wcs-clr-fail-block-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        var (buf1Id, buf2Id) = await SeedDeepAlleyClearanceRestoreLayoutAsync(sp);

        long c1Id;
        long c2Id;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var moveOrders = scope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-CLR-F", "清障失败阻断物料", "1x1");
            var loc22 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var loc23 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            var loc24 = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            loc22.Occupy();
            loc23.Occupy();
            loc24.Occupy();
            var ctnOuter = new Container("CTN-F-OUTER", item.Id, 5, loc22.Id);
            var ctnInner = new Container("CTN-F-INNER", item.Id, 5, loc23.Id);
            var ctnTarget = new Container("CTN-F-TARGET", item.Id, 5, loc24.Id);
            await containers.AddAsync(ctnOuter);
            await containers.AddAsync(ctnInner);
            await containers.AddAsync(ctnTarget);
            await db.SaveChangesAsync();

            loc22.Reserve();
            loc23.Reserve();
            loc24.Reserve();

            var parentTask = new TransferTask("TSK-PAR-CLR-F", TransferTaskType.Outbound, 60, loc24.Code, "CONVEYOR-01", "OUT-PAR-F");
            parentTask.MarkWaitingForClearance();
            await tasks.AddAsync(parentTask);
            await db.SaveChangesAsync();

            var clrOrder1 = new MoveOrder("CLR-FAIL-01", parentTask.Id);
            clrOrder1.AddClearanceLine(ctnOuter.Id, loc22.Id, buf1Id);
            clrOrder1.Start();
            await moveOrders.AddAsync(clrOrder1);
            var c1 = new TransferTask("TSK-CLR-F1", TransferTaskType.Clearance, 90, loc22.Code, "BUF-1", clrOrder1.OrderNo, parentTask.Id);
            c1.Fail("DEVICE_FAULT");
            await tasks.AddAsync(c1);
            await db.SaveChangesAsync();

            var clrOrder2 = new MoveOrder("CLR-FAIL-02", parentTask.Id);
            clrOrder2.AddClearanceLine(ctnInner.Id, loc23.Id, buf2Id);
            clrOrder2.Start();
            await moveOrders.AddAsync(clrOrder2);
            var c2 = new TransferTask("TSK-CLR-F2", TransferTaskType.Clearance, 90, loc23.Code, "BUF-2", clrOrder2.OrderNo, parentTask.Id);
            await tasks.AddAsync(c2);
            await db.SaveChangesAsync();

            Assert.True(c1.Id < c2.Id);
            c1Id = c1.Id;
            c2Id = c2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("check-failed-predecessor");
        await Task.Delay(150);

        // C1 处于 Failed 时，即使有两台空闲车，C2 仍必须保持 Queued 不派单
        Assert.Empty(fake.SentTasks);
        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Failed, (await tasks.GetByIdAsync(c1Id))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(c2Id))!.Status);
        }

        // 人工 Requeue C1 后，先仅派发 C1，C2 仍等待 C1 完成
        using (var requeueScope = sp.CreateScope())
        {
            var control = requeueScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await control.RequeueTaskAsync(c1Id, "operator-test");
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        await Task.Delay(100);

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(c1Id))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(c2Id))!.Status);
        }

        // 驱动 C1 完成
        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (1, 2, 1, false),
            ["SHUTTLE-02"] = (3, 2, 1, false),
        };
        var handled = 0;
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != c1Id))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == c1Id);

        // C1 完成后，C2 才开始派单进入 Executing
        deadline = DateTime.UtcNow.AddSeconds(5);
        var c2Status = TransferTaskStatus.Queued;
        while (DateTime.UtcNow < deadline)
        {
            using var scope = sp.CreateScope();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            c2Status = (await tasks.GetByIdAsync(c2Id))!.Status;
            if (c2Status == TransferTaskStatus.Executing && fake.SentTasks.Count > handled)
                break;
            await Task.Delay(20);
        }

        Assert.Equal(TransferTaskStatus.Executing, c2Status);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RestoreTasks_SameParent_DispatchedStrictlyInnerToOuter_AndInnerCanPassQueuedOuterLockedLocation()
    {
        var dbName = $"wcs-rst-serial-deep-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        var (buf1Id, buf2Id) = await SeedDeepAlleyClearanceRestoreLayoutAsync(sp);

        long r1Id;
        long r2Id;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var moveOrders = scope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-RST-D", "深巷道恢复物料", "1x1");
            var loc22 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var loc23 = (await locations.GetByCodeAsync("R2-C03-L01"))!;

            var parentTask = new TransferTask("TSK-PAR-RST-1", TransferTaskType.Outbound, 60, "R2-C04-L01", "CONVEYOR-01", "OUT-RST-1");
            parentTask.Start();
            parentTask.Complete();
            await tasks.AddAsync(parentTask);
            await db.SaveChangesAsync();

            // cOuter 暂存在 BUF-1，原库位 R2-C02（外层，Locked，R2 目标）
            // cInner 暂存在 BUF-2，原库位 R2-C03（里层，Locked，R1 目标）
            loc22.Occupy();
            loc23.Occupy();
            var ctnOuter = new Container("CTN-RST-OUTER", item.Id, 5, loc22.Id);
            var ctnInner = new Container("CTN-RST-INNER", item.Id, 5, loc23.Id);
            await containers.AddAsync(ctnOuter);
            await containers.AddAsync(ctnInner);
            await db.SaveChangesAsync();

            ctnOuter.StageTo(buf1Id, loc22.Id, parentTask.Id);
            ctnInner.StageTo(buf2Id, loc23.Id, parentTask.Id);
            loc22.Release();
            loc23.Release();
            loc22.Lock();
            loc23.Lock();

            // R1（里层，先创建 Id 更小）：BUF-2 -> R2-C03-L01
            var rstOrder1 = new MoveOrder("RST-DEEP-01", parentTask.Id);
            rstOrder1.AddRestoreLine(ctnInner.Id, buf2Id, loc23.Id);
            rstOrder1.Start();
            await moveOrders.AddAsync(rstOrder1);
            var r1 = new TransferTask("TSK-RST-01", TransferTaskType.Restore, 70, "BUF-2", loc23.Code, rstOrder1.OrderNo, parentTask.Id);
            await tasks.AddAsync(r1);
            await db.SaveChangesAsync();

            // R2（外层，后创建 Id 更大）：BUF-1 -> R2-C02-L01
            var rstOrder2 = new MoveOrder("RST-DEEP-02", parentTask.Id);
            rstOrder2.AddRestoreLine(ctnOuter.Id, buf1Id, loc22.Id);
            rstOrder2.Start();
            await moveOrders.AddAsync(rstOrder2);
            var r2 = new TransferTask("TSK-RST-02", TransferTaskType.Restore, 70, "BUF-1", loc22.Code, rstOrder2.OrderNo, parentTask.Id);
            await tasks.AddAsync(r2);
            await db.SaveChangesAsync();

            Assert.True(r1.Id < r2.Id);
            r1Id = r1.Id;
            r2Id = r2.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 2, 1), 85));
        fake.PostWakeup("start-restore-serial");

        // 等待首次派单：仅 R1 启动，R2 保持 Queued
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        await Task.Delay(120);

        using (var checkScope = sp.CreateScope())
        {
            var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Equal(TransferTaskStatus.Executing, (await tasks.GetByIdAsync(r1Id))!.Status);
            Assert.Equal(TransferTaskStatus.Queued, (await tasks.GetByIdAsync(r2Id))!.Status);
        }

        // 驱动 R1 完成：验证 R1 载货顺利穿过外层 Locked 空库位 (2,2) 到达 (2,3) 并放货完成
        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (1, 2, 1, false),
            ["SHUTTLE-02"] = (3, 2, 1, false),
        };
        var moveTrace = new List<(string DeviceId, int Row, int Col, bool Loaded)>();
        var handled = 0;

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != r1Id))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos, moveTrace);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == r1Id);
        // 确认 R1 载货穿过了外层 (2,2) 并到达里层 (2,3)
        Assert.Contains(moveTrace, m => m.Loaded && m.Row == 2 && m.Col == 2);
        Assert.Contains(moveTrace, m => m.Loaded && m.Row == 2 && m.Col == 3);

        // R1 完成后，R2 启动并放货至 R2-C02-L01 完成
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != r2Id))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos, moveTrace);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == r2Id);

        using (var finalScope = sp.CreateScope())
        {
            var tasks = finalScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var locations = finalScope.ServiceProvider.GetRequiredService<ILocationRepository>();
            Assert.Equal(TransferTaskStatus.Completed, (await tasks.GetByIdAsync(r1Id))!.Status);
            Assert.Equal(TransferTaskStatus.Completed, (await tasks.GetByIdAsync(r2Id))!.Status);
            Assert.Equal(LocationStatus.Occupied, (await locations.GetByCodeAsync("R2-C03-L01"))!.Status);
            Assert.Equal(LocationStatus.Occupied, (await locations.GetByCodeAsync("R2-C02-L01"))!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(Entries);

        public void Dispose() { }

        private sealed class RecordingLogger(ConcurrentQueue<(LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                entries.Enqueue((logLevel, formatter(state, exception)));
            }
        }
    }

    /// <summary>
    /// 构造含输送线瓶颈门口（割点 (1,2)）与充电桩瓶颈门口（割点 (1,3)）的 2x4 单层布局：
    /// (1,1) Conveyor -> (1,2) Aisle(割点) -> (1,3) Aisle(割点) -> (1,4) ChargingStation
    ///                   |
    /// (2,1) Location -- (2,2) Aisle(库位割点) -- (2,3) Aisle -- (2,4) Buffer(安全叶待命格)
    /// </summary>
    private static async Task SeedBottleneckConveyorLayoutAsync(
        IServiceProvider sp,
        bool autoConfirmOutboundPickup = true,
        double shuttle1Battery = 85)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("输送线瓶颈离场单测仓", 2, 4, 1);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 1, 4, GridCellKind.ChargingStation, GridDirection.West),
            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 3, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 4, GridCellKind.Buffer, GridDirection.West),
        };
        await layouts.AddGridCellsAsync(cells);
        await locations.AddRangeAsync([new Location("R2-C01-L01", 2, 1, 1)]);
        await layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L01", 1, 1, 4)]);
        await layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-SAFE", 1, 2, 4, 1)]);
        await layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5501, 2, 3, 1, shuttle1Battery),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5502, 1, 1, 1),
        ]);
        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(
            waitTimeoutSeconds: 60,
            rerouteLimit: 1,
            autoConfirmOutboundPickup: autoConfirmOutboundPickup));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// 构造仅有一个安全待命格 (2,3) Buffer 的 2x3 双车单层布局：
    /// (1,1) Conveyor -> (1,2) Aisle(割点) -> (1,3) ChargingStation
    ///                   |
    /// (2,1) Location -- (2,2) Aisle(割点) -- (2,3) Buffer(唯一安全待命格)
    /// </summary>
    private static async Task SeedSingleSafeStandbyLayoutAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("唯一安全待命格单测仓", 2, 3, 1);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.Conveyor, GridDirection.East),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.West),
            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 3, GridCellKind.Buffer, GridDirection.West),
        };
        await layouts.AddGridCellsAsync(cells);
        await locations.AddRangeAsync([new Location("R2-C01-L01", 2, 1, 1)]);
        await layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L01", 1, 1, 3)]);
        await layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-ONLY", 1, 2, 3, 1)]);
        await layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5511, 2, 2, 1, 85),
            new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5512, 2, 3, 1, 85),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5513, 1, 1, 1),
        ]);
        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1, autoConfirmOutboundPickup: true));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task OutboundAutoConfirm_CompletedOnConveyor_GeneratesLeaveConveyorTaskAndMovesToSafeStandby()
    {
        var dbName = $"wcs-lcv-auto-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedBottleneckConveyorLayoutAsync(sp, autoConfirmOutboundPickup: true);

        long outboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-LCV-AUTO", "自动确认离输送线物料", "1x1");
            var loc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc.Occupy();
            await containers.AddAsync(new Container("CTN-LCV-AUTO", item.Id, 5, loc.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-LCV-AUTO", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-LCV-AUTO", "test");
            await outbound.StartPickingAsync("OUT-LCV-AUTO", "test");
            outboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Outbound)).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("start-outbound-auto");

        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (2, 3, 1, false),
        };
        var handled = 0;

        // 1. 驱动出库任务完成，并继续驱动自动生成的 LeaveConveyor 任务完成
        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            if (notifier.CompletedEvents.Any(e => e.TaskId == outboundTaskId)
                && notifier.CompletedEvents.Any(e => e.TaskType == TransferTaskType.LeaveConveyor))
            {
                break;
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == outboundTaskId);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.LeaveConveyor);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var leaveTasks = await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor);
            var leave = Assert.Single(leaveTasks);
            Assert.Equal(TransferTaskStatus.Completed, leave.Status);
            Assert.StartsWith("LCV-", leave.TaskNo);
            Assert.Equal(65, leave.Priority);
            Assert.Equal("CONVEYOR-01", leave.SourceCode);
            Assert.Equal("SHUTTLE-01", leave.OrderNo);
            // 必须避开输送线 (1,1)、输送线门口割点 (1,2)、充电桩门口割点 (1,3) 与库位割点 (2,2)，停靠在安全缓冲格 (2,4)
            Assert.Equal("R2-C04-L01", leave.TargetCode);
        }

        var finalPos = shuttlePos["SHUTTLE-01"];
        Assert.Equal((2, 4, 1, false), finalPos);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task OutboundManualConfirm_WaitingPickup_StillLeavesConveyorToSafeStandby()
    {
        var dbName = $"wcs-lcv-manual-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedBottleneckConveyorLayoutAsync(sp, autoConfirmOutboundPickup: false);

        long outboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-LCV-MAN", "手动确认离输送线物料", "1x1");
            var loc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc.Occupy();
            await containers.AddAsync(new Container("CTN-LCV-MAN", item.Id, 5, loc.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-LCV-MAN", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-LCV-MAN", "test");
            await outbound.StartPickingAsync("OUT-LCV-MAN", "test");
            outboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Outbound)).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("start-outbound-manual");

        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (2, 3, 1, false),
        };
        var handled = 0;

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);

                if (shuttlePos.TryGetValue(devId, out var cur))
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                        var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : cur.Row;
                        var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : cur.Col;
                        var layer = json.TryGetProperty("layer", out var l) ? l.GetInt32() : cur.Layer;
                        cur = (row, col, layer, cur.Loaded);
                    }
                    else if (cmd == DeviceCommands.Fetch)
                    {
                        cur = (cur.Row, cur.Col, cur.Layer, true);
                    }
                    else if (cmd == DeviceCommands.Store)
                    {
                        cur = (cur.Row, cur.Col, cur.Layer, false);
                    }

                    shuttlePos[devId] = cur;
                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(cur.Row, cur.Col, cur.Layer), 84, IsLoaded: cur.Loaded));
                }
                else if (devId == "CONVEYOR-01" && cmd == DeviceCommands.Transfer)
                {
                    // 模拟手动确认场景下输送线上已放货等待人工搬离
                    fake.PushStatus(new DeviceStatus(
                        "CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle,
                        new Position(1, 1, 1), IsLoaded: true));
                }

                fake.PushCompleted(devId, corr);
            }

            if (notifier.CompletedEvents.Any(e => e.TaskType == TransferTaskType.LeaveConveyor))
                break;
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.LeaveConveyor);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var control = verifyScope.ServiceProvider.GetRequiredService<IWcsControlService>();

            // 出库任务仍处于 WaitingPickup 且 ConveyorPort 锁保持占有
            var outTask = (await tasks.GetByIdAsync(outboundTaskId))!;
            Assert.Equal(TransferTaskStatus.WaitingPickup, outTask.Status);
            Assert.Contains(control.ListReservations(),
                r => r.ResourceKey == "ConveyorPort(CONVEYOR-01)" && r.TaskId == outboundTaskId);

            // 穿梭车已不受 ConveyorPort 锁阻挡完成 LeaveConveyor 并停靠在安全待命格 (2,4)
            var leave = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
            Assert.Equal(TransferTaskStatus.Completed, leave.Status);
            Assert.Equal("R2-C04-L01", leave.TargetCode);
        }

        Assert.Equal((2, 4, 1, false), shuttlePos["SHUTTLE-01"]);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task OutboundCompleted_WithQueuedRestoreOrLowBattery_PrefersBusinessOrChargeOverLeaveConveyor()
    {
        // === 情况 A：出库完成后触发同层 Restore 排队任务 -> 直接接单 Restore，不生成多余 LeaveConveyor ===
        {
            var dbName = $"wcs-lcv-pref-restore-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedBottleneckConveyorLayoutAsync(sp, autoConfirmOutboundPickup: true);

            long outboundTaskId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var items = scope.ServiceProvider.GetRequiredService<IItemService>();
                var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
                var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
                var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();

                var warehouse = (await layouts.GetDefaultWarehouseAsync())!;
                var version = (await layouts.GetCurrentVersionAsync(warehouse.Id))!;
                var bufSafe = (await layouts.ListBufferPositionsAsync(version.Id)).Single();

                var item = await items.CreateAsync("SKU-PREF-RST", "优先恢复物料", "1x1");
                var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
                loc21.Occupy();
                var outCtn = new Container("CTN-PREF-OUT", item.Id, 5, loc21.Id);
                await containers.AddAsync(outCtn);

                // 额外挂一个同层库位作为暂存货物的原库位，并与本出库任务绑定，使出库完成回调自动生成 Restore
                var origLoc = new Location("R2-C03-L01", 2, 3, 1);
                origLoc.Occupy();
                await locations.AddRangeAsync([origLoc]);
                await db.SaveChangesAsync();

                var stagedCtn = new Container("CTN-PREF-STG", item.Id, 3, origLoc.Id);
                await containers.AddAsync(stagedCtn);
                await db.SaveChangesAsync();

                await outbound.CreateAsync("OUT-PREF-RST", [new OrderLineInput(item.Id, 5)]);
                await outbound.AllocateAsync("OUT-PREF-RST", "test");
                await outbound.StartPickingAsync("OUT-PREF-RST", "test");
                outboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Outbound)).Single().Id;

                stagedCtn.StageTo(bufSafe.Id, origLoc.Id, outboundTaskId);
                origLoc.Release();
                await db.SaveChangesAsync();
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);
            Assert.True(engine.GetHealthSnapshot().IsInitialized);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
            fake.PostWakeup("start-pref-restore");

            var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
            {
                ["SHUTTLE-01"] = (2, 2, 1, false),
            };
            var handled = 0;

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
                if (notifier.CompletedEvents.Any(e => e.TaskId == outboundTaskId)
                    && notifier.CompletedEvents.Any(e => e.TaskType == TransferTaskType.Restore))
                {
                    break;
                }
                await Task.Delay(20);
            }

            Assert.Contains(notifier.CompletedEvents, e => e.TaskId == outboundTaskId);
            Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.Restore);

            using (var verifyScope = sp.CreateScope())
            {
                var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Restore));
                Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
            }

            await engine.StopAsync(CancellationToken.None);
        }

        // === 情况 B：出库完成瞬间电量低于 LowBatteryThreshold -> 优先生成 Charge，不生成多余 LeaveConveyor ===
        {
            var dbName = $"wcs-lcv-pref-charge-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedBottleneckConveyorLayoutAsync(sp, autoConfirmOutboundPickup: true, shuttle1Battery: 40);

            long outboundTaskId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var items = scope.ServiceProvider.GetRequiredService<IItemService>();
                var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
                var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
                var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

                var item = await items.CreateAsync("SKU-PREF-CHG", "优先充电物料", "1x1");
                var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
                loc21.Occupy();
                await containers.AddAsync(new Container("CTN-PREF-CHG", item.Id, 5, loc21.Id));
                await db.SaveChangesAsync();

                await outbound.CreateAsync("OUT-PREF-CHG", [new OrderLineInput(item.Id, 5)]);
                await outbound.AllocateAsync("OUT-PREF-CHG", "test");
                await outbound.StartPickingAsync("OUT-PREF-CHG", "test");
                outboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Outbound)).Single().Id;
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);
            Assert.True(engine.GetHealthSnapshot().IsInitialized);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 40));
            fake.PostWakeup("start-pref-charge");

            var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
            {
                ["SHUTTLE-01"] = (2, 3, 1, false),
            };
            var handled = 0;

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                while (handled < fake.SentTasks.Count)
                {
                    var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                    fake.PushAccepted(devId, corr);

                    if (shuttlePos.TryGetValue(devId, out var cur))
                    {
                        double reportedBattery = 40;
                        if (cmd == DeviceCommands.MoveTo)
                        {
                            var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                            var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : cur.Row;
                            var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : cur.Col;
                            var layer = json.TryGetProperty("layer", out var l) ? l.GetInt32() : cur.Layer;
                            cur = (row, col, layer, cur.Loaded);
                        }
                        else if (cmd == DeviceCommands.Fetch)
                        {
                            cur = (cur.Row, cur.Col, cur.Layer, true);
                        }
                        else if (cmd == DeviceCommands.Store)
                        {
                            cur = (cur.Row, cur.Col, cur.Layer, false);
                            // 放货到输送线瞬间电量跌破 LowBatteryThreshold (20%)
                            reportedBattery = 15;
                        }

                        shuttlePos[devId] = cur;
                        fake.PushStatus(new DeviceStatus(
                            devId, DeviceType.Shuttle, DeviceState.Idle,
                            new Position(cur.Row, cur.Col, cur.Layer), reportedBattery, IsLoaded: cur.Loaded));
                    }

                    fake.PushCompleted(devId, corr);
                }

                using (var checkScope = sp.CreateScope())
                {
                    var tasks = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                    var chargeTasks = await tasks.ListAllAsync(type: TransferTaskType.Charge);
                    if (notifier.CompletedEvents.Any(e => e.TaskId == outboundTaskId) && chargeTasks.Count > 0)
                        break;
                }
                await Task.Delay(20);
            }

            await Task.Delay(100);
            using (var verifyScope = sp.CreateScope())
            {
                var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Charge));
                Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
            }

            await engine.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task OutboundCompleted_NoSafeStandbyAvailable_DoesNotFailOutboundAndRetriesWhenFreed()
    {
        var dbName = $"wcs-lcv-retry-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        var loggerProvider = new RecordingLoggerProvider();

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Wcs:Enabled"] = "true",
            ["Wcs:ScheduleIntervalMs"] = "20",
            ["Wcs:StepTimeoutSeconds"] = "30",
            ["Wcs:SnapshotFlushIntervalSeconds"] = "5",
            ["Wcs:ReservationWindowAhead"] = "2",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(loggerProvider));
        services.AddWcsInfrastructure("server=localhost;database=unused;user=u;password=p");
        services.RemoveAll<DbContextOptions<WcsDbContext>>();
        services.RemoveAll<DbContextOptions>();
        services.RemoveAll<IDbContextOptionsConfiguration<WcsDbContext>>();
        services.RemoveAll<WcsDbContext>();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddWcsWms();
        services.AddWcsEngine(config);
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(time));
        services.Replace(ServiceDescriptor.Singleton<IDeviceClientManager>(fake));
        services.Replace(ServiceDescriptor.Singleton<IWcsMonitorNotifier>(notifier));
        await using var sp = services.BuildServiceProvider();

        await SeedSingleSafeStandbyLayoutAsync(sp);

        long outboundTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-LCV-RETRY", "无安全待命格重试物料", "1x1");
            var loc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc.Occupy();
            await containers.AddAsync(new Container("CTN-LCV-RETRY", item.Id, 5, loc.Id));
            await db.SaveChangesAsync();

            await outbound.CreateAsync("OUT-LCV-RETRY", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-LCV-RETRY", "test");
            await outbound.StartPickingAsync("OUT-LCV-RETRY", "test");
            outboundTaskId = (await tasks.ListAllAsync(type: TransferTaskType.Outbound)).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // SHUTTLE-02 占据唯一安全待命格 (2,3) Buffer
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("start-outbound-blocked-standby");

        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (2, 2, 1, false),
            ["SHUTTLE-02"] = (2, 3, 1, false),
        };
        var handled = 0;

        // 1. 驱动出库完成：不得因无安全待命格而失败
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != outboundTaskId))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == outboundTaskId);

        // 让调度循环多拍运行，确认无安全待命格时不生成 LeaveConveyor 且告警日志去重仅记录 1 次
        for (var i = 0; i < 4; i++)
        {
            fake.PostWakeup($"retry-tick-{i}");
            await Task.Delay(40);
        }

        using (var midScope = sp.CreateScope())
        {
            var outbound = midScope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var order = await outbound.GetByNoAsync("OUT-LCV-RETRY");
            Assert.Equal(OutboundOrderStatus.Completed, order?.Status);
            Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
        }

        var unavailableWarnings = loggerProvider.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("暂无不阻断输送线的安全待命格", StringComparison.Ordinal))
            .ToList();
        Assert.Single(unavailableWarnings);

        // 2. SHUTTLE-02 移开到已空置的 (2,1) 释放唯一安全待命格 (2,3) -> 下一拍自动生成并完成 LeaveConveyor
        shuttlePos["SHUTTLE-02"] = (2, 1, 1, false);
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("standby-freed");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskType != TransferTaskType.LeaveConveyor))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.LeaveConveyor);
        using (var finalScope = sp.CreateScope())
        {
            var tasks = finalScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var leave = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.LeaveConveyor));
            Assert.Equal(TransferTaskStatus.Completed, leave.Status);
            Assert.Equal("R2-C03-L01", leave.TargetCode);
        }

        Assert.Equal((2, 3, 1, false), shuttlePos["SHUTTLE-01"]);
        await engine.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// 构造窄通道空闲车让道单测布局（2 层，主业务在 1 层）：
    /// Row 1: (1,1) HoistAccess(LIFT-01) -- (1,2) 提升机唯一等候格 | (1,3) 充电桩入口割点 -- (1,4) ChargingStation
    /// Row 2: (2,1) Location -- (2,2) Aisle -- (2,3) Aisle(挡路点) -- (2,4) Aisle -- (2,5) Location
    /// Row 3: (3,1) Conveyor -- (3,2) 输送线入口割点 | [可选 (3,3) Buffer 安全侧向让道格] | [可选 (3,5) Buffer 目标侧向让道格]
    /// </summary>
    private static async Task SeedNarrowCorridorYieldLayoutAsync(
        IServiceProvider sp,
        bool includeSafeMidBay = true,
        bool includeTargetSideBay = false)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("窄通道让道单测仓", 3, 5, 2);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var r2c3Dir = GridDirection.West | GridDirection.East | GridDirection.North
            | (includeSafeMidBay ? GridDirection.South : GridDirection.None);
        var r2c5Dir = GridDirection.West
            | (includeTargetSideBay ? GridDirection.South : GridDirection.None);

        var cells = new List<GridCell>
        {
            // 第 1 层
            new(version.Id, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
            new(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.South),
            new(version.Id, 1, 1, 3, GridCellKind.Aisle, GridDirection.South | GridDirection.East),
            new(version.Id, 1, 1, 4, GridCellKind.ChargingStation, GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.North | GridDirection.East | GridDirection.South),
            new(version.Id, 1, 2, 3, GridCellKind.Aisle, r2c3Dir),
            new(version.Id, 1, 2, 4, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
            new(version.Id, 1, 2, 5, GridCellKind.Location, r2c5Dir),

            new(version.Id, 1, 3, 1, GridCellKind.Conveyor, GridDirection.East),
            new(version.Id, 1, 3, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.North),

            // 第 2 层（最小提升机配对层）
            new(version.Id, 2, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
            new(version.Id, 2, 1, 2, GridCellKind.Aisle, GridDirection.West),
        };

        var buffers = new List<BufferPosition>();
        if (includeSafeMidBay)
        {
            cells.Add(new GridCell(version.Id, 1, 3, 3, GridCellKind.Buffer, GridDirection.North));
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1));
        }

        if (includeTargetSideBay)
        {
            cells.Add(new GridCell(version.Id, 1, 3, 5, GridCellKind.Buffer, GridDirection.North));
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R3-C5", 1, 3, 5, 2));
        }

        await layouts.AddGridCellsAsync(cells);
        await locations.AddRangeAsync(
        [
            new Location("R2-C01-L01", 2, 1, 1),
            new Location("R2-C05-L01", 2, 5, 1),
        ]);
        await layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L01", 1, 1, 4)]);
        if (buffers.Count > 0)
            await layouts.AddBufferPositionsAsync(buffers);

        await layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 85),
            new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 3, 1, 85),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
        ]);

        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
        await db.SaveChangesAsync();
    }

    private static async Task<long> SeedMoveTaskR2C1ToR2C5Async(IServiceProvider sp, string orderNo)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var items = scope.ServiceProvider.GetRequiredService<IItemService>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
        var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
        var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

        var item = await items.CreateAsync($"SKU-{orderNo}", "窄通道移库物料", "1x1");
        var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
        var dst = (await locations.GetByCodeAsync("R2-C05-L01"))!;
        src.Occupy();
        var container = new Container($"CTN-{orderNo}", item.Id, 5, src.Id);
        await containers.AddAsync(container);
        await db.SaveChangesAsync();

        await relocation.CreateAndStartAsync(container.Id, dst.Id, "test");
        return (await tasks.ListAllAsync(type: TransferTaskType.Move)).Single().Id;
    }

    [Fact]
    public async Task ConflictWait_BlockedByIdleUnloadedTasklessShuttle_ImmediatelyCreatesYieldTaskWithoutWaitingTimeout()
    {
        var dbName = $"wcs-yield-imm-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: true);
        var moveTaskId = await SeedMoveTaskR2C1ToR2C5Async(sp, "YLD-IMM");

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("yield-imm-start");

        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (2, 1, 1, false),
            ["SHUTTLE-02"] = (2, 3, 1, false),
        };
        var handled = 0;

        // 1. 仅驱动 SHUTTLE-01 完成起点取货，触发前进窗口冲突（严禁推进 time，始终 t = 0s）
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (handled < fake.SentTasks.Count && fake.SentTasks[handled].DeviceId == "SHUTTLE-01")
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var cur = shuttlePos[devId];
                if (cmd == DeviceCommands.Fetch)
                    cur = (cur.Row, cur.Col, cur.Layer, true);
                shuttlePos[devId] = cur;
                fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle,
                    new Position(cur.Row, cur.Col, cur.Layer), 84, IsLoaded: cur.Loaded));
                fake.PushCompleted(devId, corr);
            }

            if (fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo))
                break;

            await Task.Delay(20);
        }

        // 不等待 60s 超时，刚冲突即刻为 SHUTTLE-02 生成并下发 Yield 让道至唯一安全侧向格 (3,3)
        var yieldCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);
        var yieldArgs = System.Text.Json.JsonSerializer.SerializeToElement(yieldCmd.Args);
        Assert.Equal(3, yieldArgs.GetProperty("row").GetInt32());
        Assert.Equal(3, yieldArgs.GetProperty("column").GetInt32());

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var yieldTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            Assert.StartsWith("YLD-", yieldTask.TaskNo);
            Assert.Equal(100, yieldTask.Priority);
            Assert.Equal("SHUTTLE-02", yieldTask.OrderNo);
            Assert.Equal("R2-C03-L01", yieldTask.SourceCode);
            Assert.Equal("R3-C03-L01", yieldTask.TargetCode);
        }

        // 2. 驱动 SHUTTLE-02 完成让道，随后 SHUTTLE-01 立即恢复行驶并完成原移库任务（全程不推进等待超时时钟）
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != moveTaskId))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == moveTaskId);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.Yield);
        Assert.Empty(notifier.ReroutedEvents);

        using (var finalScope = sp.CreateScope())
        {
            var tasks = finalScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var orig = (await tasks.GetByIdAsync(moveTaskId))!;
            Assert.Equal(TransferTaskStatus.Completed, orig.Status);
            Assert.Equal(0, orig.RerouteCount);
            var yieldTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            Assert.Equal(TransferTaskStatus.Completed, yieldTask.Status);
        }

        Assert.Equal((3, 3, 1, false), shuttlePos["SHUTTLE-02"]);
        Assert.Equal((2, 5, 1, false), shuttlePos["SHUTTLE-01"]);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ConflictWait_YieldShuttleFailsOrStuck_WaitTimerKeepsTickingAndFailsOriginalTaskOnRerouteLimit()
    {
        var dbName = $"wcs-yield-fail-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: true);
        var moveTaskId = await SeedMoveTaskR2C1ToR2C5Async(sp, "YLD-FAIL");

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("yield-fail-start");

        // 驱动 SHUTTLE-01 完成取货，等待 SHUTTLE-02 收到让道指令
        var handled = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (handled < fake.SentTasks.Count && fake.SentTasks[handled].DeviceId == "SHUTTLE-01")
            {
                var (devId, corr, cmd, _) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.Fetch)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(2, 1, 1), 84, IsLoaded: true));
                }
                fake.PushCompleted(devId, corr);
            }

            if (fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02"))
                break;

            await Task.Delay(20);
        }

        var yieldStep = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");
        fake.PushAccepted(yieldStep.DeviceId, yieldStep.CorrelationId);
        // 模拟让道车执行步骤失败并滞留原格 (2,3)
        fake.PushFailed(yieldStep.DeviceId, yieldStep.CorrelationId, "MOTOR_STALL", "让道电机堵转");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskType == TransferTaskType.Yield))
            await Task.Delay(20);
        Assert.Contains(notifier.FailedEvents, e => e.TaskType == TransferTaskType.Yield);

        // 推进 10s 多拍调度：严禁对同一异常车重复刷 Yield 任务
        time.Advance(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 4; i++)
        {
            fake.PostWakeup($"post-yield-fail-{i}");
            await Task.Delay(30);
        }

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
        }

        // 再推进 51s（从首次冲突等待起累计 61s >= 60s，证明未重置冲突等待计时器）：原任务按既有改道上限失败转人工介入
        time.Advance(TimeSpan.FromSeconds(51));
        fake.PostWakeup("orig-wait-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == moveTaskId))
            await Task.Delay(20);

        var origFailed = Assert.Single(notifier.FailedEvents, e => e.TaskId == moveTaskId);
        Assert.Equal("REROUTE_LIMIT_EXCEEDED", origFailed.ErrorCode);

        using (var finalScope = sp.CreateScope())
        {
            var tasks = finalScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            var orig = (await tasks.GetByIdAsync(moveTaskId))!;
            Assert.Equal(TransferTaskStatus.Failed, orig.Status);
            Assert.Equal("REROUTE_LIMIT_EXCEEDED", orig.ErrorCode);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ConflictWait_IdleUnloadedShuttleParkedOnTargetCell_ImmediatelyYieldsAndFailsIfYieldCannotClear()
    {
        // 场景 A：空闲无载货无任务的 SHUTTLE-02 直接停在 SHUTTLE-01 的目标格 (2,5) 上 -> 刚冲突即刻让道至 (3,5)，SHUTTLE-01 顺利抵达
        {
            var dbName = $"wcs-yield-target-a-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: false, includeTargetSideBay: true);

            long taskId;
            using (var scope = sp.CreateScope())
            {
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var task = new TransferTask("TSK-TGT-YLD-A", TransferTaskType.LeaveCharger, 80, "R2-C04-L01", "R2-C05-L01", "SHUTTLE-01");
                await tasks.AddAsync(task);
                await db.SaveChangesAsync();
                taskId = task.Id;
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
            fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 1), 85));
            fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 85));
            fake.PostWakeup("target-yield-a");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02"))
                await Task.Delay(20);

            // 未推进时钟即刻下发 SHUTTLE-02 移离目标格 (2,5) -> (3,5)
            var yldCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");
            var yldArgs = System.Text.Json.JsonSerializer.SerializeToElement(yldCmd.Args);
            Assert.Equal(3, yldArgs.GetProperty("row").GetInt32());
            Assert.Equal(5, yldArgs.GetProperty("column").GetInt32());

            var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
            {
                ["SHUTTLE-01"] = (2, 4, 1, false),
                ["SHUTTLE-02"] = (2, 5, 1, false),
            };
            var handled = 0;
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
            {
                DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
                await Task.Delay(20);
            }

            Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
            Assert.Empty(notifier.ReroutedEvents);
            Assert.Equal((2, 5, 1, false), shuttlePos["SHUTTLE-01"]);
            Assert.Equal((3, 5, 1, false), shuttlePos["SHUTTLE-02"]);
            await engine.StopAsync(CancellationToken.None);
        }

        // 场景 B：SHUTTLE-02 停在目标格 (2,5) 且让道失败仍滞留目标格 -> 目标格保护不再无限死等，超时达上限以 REROUTE_LIMIT_EXCEEDED 失败
        {
            var dbName = $"wcs-yield-target-b-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: false, includeTargetSideBay: true);

            long taskId;
            using (var scope = sp.CreateScope())
            {
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var task = new TransferTask("TSK-TGT-YLD-B", TransferTaskType.LeaveCharger, 80, "R2-C04-L01", "R2-C05-L01", "SHUTTLE-01");
                await tasks.AddAsync(task);
                await db.SaveChangesAsync();
                taskId = task.Id;
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
            fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 1), 85));
            fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 85));
            fake.PostWakeup("target-yield-b");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02"))
                await Task.Delay(20);

            var yldCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");
            fake.PushAccepted(yldCmd.DeviceId, yldCmd.CorrelationId);
            fake.PushFailed(yldCmd.DeviceId, yldCmd.CorrelationId, "MOTOR_STALL", "目标格让道失败");

            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskType == TransferTaskType.Yield))
                await Task.Delay(20);

            time.Advance(TimeSpan.FromSeconds(61));
            fake.PostWakeup("target-yield-b-timeout");

            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
                await Task.Delay(20);

            var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == taskId);
            Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);
            await engine.StopAsync(CancellationToken.None);
        }

        // 场景 C：SHUTTLE-02 停在目标格 (2,5) 且无任何安全让道格 -> 不生成非法 Yield，目标格保护也不再无限死等，超时达上限以 REROUTE_LIMIT_EXCEEDED 失败
        {
            var dbName = $"wcs-yield-target-c-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: false, includeTargetSideBay: false);

            long taskId;
            using (var scope = sp.CreateScope())
            {
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var task = new TransferTask("TSK-TGT-YLD-C", TransferTaskType.LeaveCharger, 80, "R2-C04-L01", "R2-C05-L01", "SHUTTLE-01");
                await tasks.AddAsync(task);
                await db.SaveChangesAsync();
                taskId = task.Id;
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
            fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 1), 85));
            fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 5, 1), 85));
            fake.PostWakeup("target-yield-c");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == taskId))
                await Task.Delay(20);

            await Task.Delay(100);
            using (var midScope = sp.CreateScope())
            {
                var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            }

            time.Advance(TimeSpan.FromSeconds(61));
            fake.PostWakeup("target-yield-c-timeout");

            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == taskId))
                await Task.Delay(20);

            var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == taskId);
            Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);
            await engine.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ConflictWait_BlockedByLoadedShuttle_DoesNotYieldAndFailsOnRerouteLimit()
    {
        var dbName = $"wcs-yield-loaded-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: true);
        var moveTaskId = await SeedMoveTaskR2C1ToR2C5Async(sp, "YLD-LOADED");

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        // 挡路车处于 Idle 无任务，但 IsLoaded == true（载货），严禁自动生成 Yield
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85, IsLoaded: true));
        fake.PostWakeup("yield-loaded-start");

        var handled = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == moveTaskId))
        {
            while (handled < fake.SentTasks.Count && fake.SentTasks[handled].DeviceId == "SHUTTLE-01")
            {
                var (devId, corr, cmd, _) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.Fetch)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(2, 1, 1), 84, IsLoaded: true));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.WaitingEvents, e => e.TaskId == moveTaskId);
        await Task.Delay(100);

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.Yield));
        }
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");

        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("yield-loaded-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == moveTaskId))
            await Task.Delay(20);

        var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == moveTaskId);
        Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ConflictWait_BlockedByChargingOrBusyOrWindowHoldingShuttle_DoesNotYield()
    {
        async Task AssertDoesNotYieldAsync(string scenario)
        {
            var dbName = $"wcs-yield-inelig-{scenario}-{Guid.NewGuid():N}";
            var time = new TestTimeProvider();
            var fake = new FakeDeviceClientManager(time);
            var notifier = new RecordingNotifier();
            await using var sp = BuildProvider(dbName, time, fake, notifier);
            await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: true);

            long origTaskId;
            using (var scope = sp.CreateScope())
            {
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
                var task = new TransferTask($"TSK-INELIG-{scenario}", TransferTaskType.LeaveCharger, 80, "R2-C01-L01", "R2-C05-L01", "SHUTTLE-01");
                await tasks.AddAsync(task);
                await db.SaveChangesAsync();
                origTaskId = task.Id;

                if (scenario == "busy-task")
                {
                    var s2Task = new TransferTask("TSK-S2-BUSY", TransferTaskType.LeaveCharger, 70, "R2-C03-L01", "R2-C04-L01", "SHUTTLE-02");
                    s2Task.Start();
                    await tasks.AddAsync(s2Task);
                    await db.SaveChangesAsync();
                }
            }

            var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
            await engine.StartAsync(CancellationToken.None);

            var initDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
                await Task.Delay(10);

            fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
            fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
            fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));

            var s2State = scenario == "charging" ? DeviceState.Charging : DeviceState.Idle;
            fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, s2State, new Position(2, 3, 1), 85));

            if (scenario == "busy-task")
            {
                using var scope = sp.CreateScope();
                var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var s2Task = (await tasks.GetByNoAsync("TSK-S2-BUSY"))!;
                var s2Ctx = new TaskExecutionContext(
                    s2Task.Id, s2Task.TaskNo, s2Task.Type, "SHUTTLE-02",
                    [new ShuttleMoveStage("SHUTTLE-02", new WcsDemo.Wcs.Topology.GridCoord(1, 2, 4), IsLoaded: false)]);
                engine.RegisterActiveTaskForTest(s2Ctx);
            }
            else if (scenario == "window-holding")
            {
                var reservations = sp.GetRequiredService<WcsDemo.Wcs.Routing.SpaceReservationManager>();
                Assert.True(reservations.TryAcquireMoveWindow(
                    "SHUTTLE-02",
                    taskId: 888,
                    [new WcsDemo.Wcs.Topology.GridCoord(1, 2, 3), new WcsDemo.Wcs.Topology.GridCoord(1, 2, 4)],
                    windowAhead: 1,
                    out _));
                Assert.True(reservations.HasWindowReservation("SHUTTLE-02"));
            }

            fake.PostWakeup($"inelig-{scenario}-start");

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == origTaskId))
                await Task.Delay(20);
            Assert.Contains(notifier.WaitingEvents, e => e.TaskId == origTaskId);

            await Task.Delay(120);
            using (var verifyScope = sp.CreateScope())
            {
                var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            }

            await engine.StopAsync(CancellationToken.None);
        }

        await AssertDoesNotYieldAsync("charging");
        await AssertDoesNotYieldAsync("busy-task");
        await AssertDoesNotYieldAsync("window-holding");
    }

    [Fact]
    public async Task ConflictWait_IdleBlockerHasNoSafeYieldCell_DoesNotCreateIllegalYieldAndFailsOnRerouteLimit()
    {
        var dbName = $"wcs-yield-nosafe-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        // 去掉 (3,3) 安全侧向格后，周边仅剩提升机井道/等候格、充电桩及其入口割点、输送线及其入口割点，无任何合法安全让道格
        await SeedNarrowCorridorYieldLayoutAsync(sp, includeSafeMidBay: false, includeTargetSideBay: false);
        var moveTaskId = await SeedMoveTaskR2C1ToR2C5Async(sp, "YLD-NOSAFE");

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 3, 1), 85));
        fake.PostWakeup("yield-nosafe-start");

        var handled = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.WaitingEvents.Any(e => e.TaskId == moveTaskId))
        {
            while (handled < fake.SentTasks.Count && fake.SentTasks[handled].DeviceId == "SHUTTLE-01")
            {
                var (devId, corr, cmd, _) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.Fetch)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(2, 1, 1), 84, IsLoaded: true));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.WaitingEvents, e => e.TaskId == moveTaskId);
        // 推进 2 秒多拍探测：不得生成任何非法 Yield
        time.Advance(TimeSpan.FromSeconds(2));
        for (var i = 0; i < 3; i++)
        {
            fake.PostWakeup($"nosafe-probe-{i}");
            await Task.Delay(30);
        }

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            Assert.Empty(await tasks.ListAllAsync(type: TransferTaskType.Yield));
        }
        Assert.DoesNotContain(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02");

        // 再推进 59s（总计 61s >= 60s）达改道上限失败转人工介入
        time.Advance(TimeSpan.FromSeconds(59));
        fake.PostWakeup("nosafe-timeout");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !notifier.FailedEvents.Any(e => e.TaskId == moveTaskId))
            await Task.Delay(20);

        var failed = Assert.Single(notifier.FailedEvents, e => e.TaskId == moveTaskId);
        Assert.Equal("REROUTE_LIMIT_EXCEEDED", failed.ErrorCode);
        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LeaveConveyor_PreemptedByHigherPriorityRestore_CancelsStaleLeaveConveyorInsteadOfDrivingBack()
    {
        var dbName = $"wcs-lcv-preempt-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedBottleneckConveyorLayoutAsync(sp, autoConfirmOutboundPickup: true);

        long leaveTaskId;
        long restoreTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var moveOrders = scope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var warehouse = (await layouts.GetDefaultWarehouseAsync())!;
            var version = (await layouts.GetCurrentVersionAsync(warehouse.Id))!;
            var bufSafe = (await layouts.ListBufferPositionsAsync(version.Id)).Single();

            var item = await items.CreateAsync("SKU-LCV-PREEMPT", "抢占恢复物料", "1x1");
            var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc21.Occupy();
            var stagedCtn = new Container("CTN-LCV-PREEMPT", item.Id, 5, loc21.Id);
            await containers.AddAsync(stagedCtn);
            await db.SaveChangesAsync();

            stagedCtn.StageTo(bufSafe.Id, loc21.Id, parentTaskId: 999);
            loc21.Release();
            loc21.Lock();

            var restoreOrder = new MoveOrder("RST-PREEMPT-01", parentTaskId: 999);
            restoreOrder.AddRestoreLine(stagedCtn.Id, bufSafe.Id, loc21.Id);
            restoreOrder.Start();
            await moveOrders.AddAsync(restoreOrder);

            // 同时存在排队中的低优先级 LeaveConveyor（65）与更高优先级 Restore（90）
            var leaveTask = new TransferTask(
                "LCV-PREEMPT-01",
                TransferTaskType.LeaveConveyor,
                priority: 65,
                sourceCode: "CONVEYOR-01",
                targetCode: "R2-C04-L01",
                orderNo: "SHUTTLE-01");
            var restoreTask = new TransferTask(
                "TSK-RST-PREEMPT-01",
                TransferTaskType.Restore,
                priority: 90,
                sourceCode: bufSafe.Code,
                targetCode: loc21.Code,
                orderNo: restoreOrder.OrderNo,
                parentTaskId: 999);
            await tasks.AddAsync(leaveTask);
            await tasks.AddAsync(restoreTask);
            await db.SaveChangesAsync();

            leaveTaskId = leaveTask.Id;
            restoreTaskId = restoreTask.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // SHUTTLE-01 初始停留在 CONVEYOR-01 (1,1,1)
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85));
        fake.PostWakeup("lcv-preempt-start");

        var shuttlePos = new Dictionary<string, (int Row, int Col, int Layer, bool Loaded)>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHUTTLE-01"] = (1, 1, 1, false),
        };
        var handled = 0;

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != restoreTaskId))
        {
            DrivePendingShuttleCommands(fake, ref handled, shuttlePos);
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == restoreTaskId && e.Status == TransferTaskStatus.Completed);

        // 再跑数拍调度循环，确认已过期的 LeaveConveyor 被取消而非把穿梭车从 (2,1) 拉回 (2,4)
        for (var i = 0; i < 4; i++)
        {
            fake.PostWakeup($"lcv-post-restore-{i}");
            await Task.Delay(30);
        }

        var cancelledLeaveEvent = Assert.Single(
            notifier.CompletedEvents,
            e => e.TaskId == leaveTaskId);
        Assert.Equal(TransferTaskStatus.Cancelled, cancelledLeaveEvent.Status);
        Assert.Equal("ALREADY_LEFT_CONVEYOR", cancelledLeaveEvent.ErrorCode);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var leave = (await tasks.GetByIdAsync(leaveTaskId))!;
            Assert.Equal(TransferTaskStatus.Cancelled, leave.Status);
            Assert.Equal("ALREADY_LEFT_CONVEYOR", leave.ErrorCode);

            var restore = (await tasks.GetByIdAsync(restoreTaskId))!;
            Assert.Equal(TransferTaskStatus.Completed, restore.Status);
        }

        // Restore 放货完成后 SHUTTLE-01 留在目标库位 (2,1,1)，绝不再被旧 LeaveConveyor 派往 (2,4,1)
        Assert.Equal((2, 1, 1, false), shuttlePos["SHUTTLE-01"]);
        Assert.Equal(handled, fake.SentTasks.Count);
        Assert.Empty(notifier.FailedEvents);

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Yield_ShuttleAlreadyMovedAway_CancelsStaleYieldInsteadOfFailingNoRoute()
    {
        var dbName = $"wcs-yield-stale-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long yieldTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            // 排队中的 Yield 起点为 1 层 R2-C01-L01，目标为 1 层 R3-C03-L01
            var yieldTask = new TransferTask(
                "YLD-STALE-01",
                TransferTaskType.Yield,
                priority: 100,
                sourceCode: "R2-C01-L01",
                targetCode: "R3-C03-L01",
                orderNo: "SHUTTLE-01");
            await tasks.AddAsync(yieldTask);
            await db.SaveChangesAsync();
            yieldTaskId = yieldTask.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // SHUTTLE-01 已离开原占道格并到达第 2 层 (2,2,2)：若不取消过期 Yield，派单会因跨层 Yield 失败为 NO_ROUTE
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(3, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 2, 2), 85));
        fake.PostWakeup("yield-stale-start");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline
            && notifier.CompletedEvents.All(e => e.TaskId != yieldTaskId)
            && notifier.FailedEvents.All(e => e.TaskId != yieldTaskId))
        {
            await Task.Delay(20);
        }

        var cancelledEvent = Assert.Single(notifier.CompletedEvents, e => e.TaskId == yieldTaskId);
        Assert.Equal(TransferTaskStatus.Cancelled, cancelledEvent.Status);
        Assert.Equal("ALREADY_MOVED", cancelledEvent.ErrorCode);
        Assert.Empty(notifier.FailedEvents);
        Assert.Empty(fake.SentTasks);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var yieldTask = (await tasks.GetByIdAsync(yieldTaskId))!;
            Assert.Equal(TransferTaskStatus.Cancelled, yieldTask.Status);
            Assert.Equal("ALREADY_MOVED", yieldTask.ErrorCode);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HoistExitConflictWait_BlockedByIdleUnloadedShuttle_ImmediatelyCreatesYieldTaskAndCompletesExit()
    {
        var dbName = $"wcs-hoist-exit-yield-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);

        // 构建 2 层单提升机布局：
        // L1: (1,1) HoistAccess(LIFT-01) -- (1,2) Aisle(源等候格) -- (1,3) Location
        // L2: (1,1) HoistAccess(LIFT-01) -- (1,2) Aisle(唯一目标出梯格，被空闲 SHUTTLE-02 占住) -- (1,3) Location(目标格)
        //                                       |
        //                                    (2,2) Buffer(L2 安全侧向让道格)
        long crossLayerTaskId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
            var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var warehouse = new Warehouse("跨层出梯让道单测仓", 2, 3, 2);
            await layouts.AddWarehouseAsync(warehouse);
            await db.SaveChangesAsync();
            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await layouts.AddVersionAsync(version);
            await db.SaveChangesAsync();
            warehouse.SetCurrentVersion(1);

            await layouts.AddGridCellsAsync(
            [
                // 第 1 层
                new GridCell(version.Id, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
                new GridCell(version.Id, 1, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East),
                new GridCell(version.Id, 1, 1, 3, GridCellKind.Location, GridDirection.West),
                // 第 2 层
                new GridCell(version.Id, 2, 1, 1, GridCellKind.HoistAccess, GridDirection.East),
                new GridCell(version.Id, 2, 1, 2, GridCellKind.Aisle, GridDirection.West | GridDirection.East | GridDirection.South),
                new GridCell(version.Id, 2, 1, 3, GridCellKind.Location, GridDirection.West),
                new GridCell(version.Id, 2, 2, 2, GridCellKind.Buffer, GridDirection.North),
            ]);
            await locations.AddRangeAsync(
            [
                new Location("R1-C03-L01", 1, 3, 1),
                new Location("R1-C03-L02", 1, 3, 2),
            ]);
            await layouts.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-L2-SAFE", 2, 2, 2, 1)]);
            await layouts.AddDeviceInstancesAsync(
            [
                new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5601, 1, 2, 1, 85),
                new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5602, 1, 2, 2, 85),
                new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5603, 1, 1, 1),
            ]);
            await policies.AddAsync(new ChargingPolicy());
            await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));

            var task = new TransferTask(
                "TSK-HOIST-EXIT-YLD",
                TransferTaskType.LeaveCharger,
                priority: 80,
                sourceCode: "R1-C02-L01",
                targetCode: "R1-C03-L02",
                orderNo: "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
            crossLayerTaskId = task.Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        var initDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < initDeadline && !engine.GetHealthSnapshot().IsInitialized)
            await Task.Delay(10);
        Assert.True(engine.GetHealthSnapshot().IsInitialized);

        // SHUTTLE-01 在 1 层等候格 (1,2,1)，LIFT-01 在 1 层，SHUTTLE-02 空闲无载货无任务挡在 2 层唯一出梯格 (1,2,2)
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 2), 85));
        fake.PostWakeup("hoist-exit-yield-start");

        var shuttle1Pos = new Position(1, 2, 1);
        var shuttle1InHoist = false;
        string? shuttle1HoistId = null;
        var shuttle2Pos = new Position(1, 2, 2);
        var handled = 0;

        // 1. 驱动 SHUTTLE-01 进入轿厢（不推进时间 t = 0s），进入 WaitingLiftAcquire 后受阻于 2 层唯一出梯格 (1,2,2)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            while (handled < fake.SentTasks.Count && fake.SentTasks[handled].DeviceId == "SHUTTLE-01")
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.EnterHoist)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    shuttle1InHoist = true;
                    shuttle1HoistId = json.GetProperty("hoistId").GetString();
                    shuttle1Pos = new Position(1, 1, 1);
                }

                fake.PushStatus(new DeviceStatus(
                    devId, DeviceType.Shuttle, DeviceState.Idle,
                    shuttle1Pos, 84, IsLoaded: false, InHoist: shuttle1InHoist, HoistId: shuttle1HoistId));
                fake.PushCompleted(devId, corr);
            }

            if (fake.SentTasks.Any(t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo))
                break;

            await Task.Delay(20);
        }

        // 不等待超时，WaitingLiftAcquire 冲突等待立即生成并派发 2 层 Yield 让道至 (2,2,2)
        var yieldCmd = Assert.Single(fake.SentTasks, t => t.DeviceId == "SHUTTLE-02" && t.Command == DeviceCommands.MoveTo);
        var yieldArgs = System.Text.Json.JsonSerializer.SerializeToElement(yieldCmd.Args);
        Assert.Equal(2, yieldArgs.GetProperty("row").GetInt32());
        Assert.Equal(2, yieldArgs.GetProperty("column").GetInt32());

        using (var midScope = sp.CreateScope())
        {
            var tasks = midScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var yieldTask = Assert.Single(await tasks.ListAllAsync(type: TransferTaskType.Yield));
            Assert.StartsWith("YLD-", yieldTask.TaskNo);
            Assert.Equal(100, yieldTask.Priority);
            Assert.Equal("SHUTTLE-02", yieldTask.OrderNo);
            Assert.Equal("R1-C02-L02", yieldTask.SourceCode);
            Assert.Equal("R2-C02-L02", yieldTask.TargetCode);
        }

        // 2. 驱动 SHUTTLE-02 让道、LIFT-01 载车升至 2 层、SHUTTLE-01 出梯至 (1,2,2) 并抵达终点 (1,3,2)
        deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != crossLayerTaskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(args);

                if (devId == "LIFT-01")
                {
                    var layer = json.GetProperty("layer").GetInt32();
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Lift, DeviceState.Idle, new Position(1, 1, layer)));
                    if (shuttle1InHoist)
                    {
                        shuttle1Pos = new Position(1, 1, layer);
                        fake.PushStatus(new DeviceStatus(
                            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
                            shuttle1Pos, 84, IsLoaded: false, InHoist: true, HoistId: shuttle1HoistId));
                    }
                }
                else if (devId == "SHUTTLE-02")
                {
                    if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttle2Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle2Pos.Layer);
                    }
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, shuttle2Pos, 84));
                }
                else if (devId == "SHUTTLE-01")
                {
                    if (cmd == DeviceCommands.ExitHoist)
                    {
                        shuttle1InHoist = false;
                        shuttle1HoistId = null;
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }
                    else if (cmd == DeviceCommands.MoveTo)
                    {
                        shuttle1Pos = new Position(
                            json.GetProperty("row").GetInt32(),
                            json.GetProperty("column").GetInt32(),
                            shuttle1Pos.Layer);
                    }
                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        shuttle1Pos, 84, IsLoaded: false, InHoist: shuttle1InHoist, HoistId: shuttle1HoistId));
                }

                fake.PushCompleted(devId, corr);
            }

            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == crossLayerTaskId && e.Status == TransferTaskStatus.Completed);
        Assert.Contains(notifier.CompletedEvents, e => e.TaskType == TransferTaskType.Yield && e.Status == TransferTaskStatus.Completed);
        Assert.Empty(notifier.ReroutedEvents);
        Assert.Empty(notifier.FailedEvents);
        Assert.Equal(new Position(1, 3, 2), shuttle1Pos);
        Assert.Equal(new Position(2, 2, 2), shuttle2Pos);

        await engine.StopAsync(CancellationToken.None);
    }
}
