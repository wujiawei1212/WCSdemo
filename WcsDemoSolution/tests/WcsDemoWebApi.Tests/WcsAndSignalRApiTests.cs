using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Tests;

public sealed class WcsAndSignalRApiTests
{
    private static int GetUnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static LayoutDraft CreateValidDraft(
        int? shuttlePort = null,
        int? conveyorPort = null,
        int? lift1Port = null,
        int? lift2Port = null,
        string warehouseName = "SignalR测试仓")
    {
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new LayoutCellDraft(layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(
                layer, 3, 1,
                layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle,
                GridDirection.North | GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.West));
        }

        var devices = new List<LayoutDeviceDraft>
        {
            new("SHUTTLE-01", DeviceKind.Shuttle, shuttlePort ?? 5101, 1, 2, 1, 85),
            new("CONVEYOR-01", DeviceKind.Conveyor, conveyorPort ?? 5201, 3, 1, 1, null),
            new("LIFT-01", DeviceKind.Lift, lift1Port ?? 5301, 1, 1, 1, null),
            new("LIFT-02", DeviceKind.Lift, lift2Port ?? 5302, 1, 4, 1, null),
        };

        return new LayoutDraft(warehouseName, 3, 4, 2, cells, devices);
    }

    private static HubConnection CreateMonitorConnection(WcsWebApiFactory factory, string? token)
    {
        var relative = string.IsNullOrEmpty(token)
            ? "/hubs/monitor"
            : $"/hubs/monitor?access_token={Uri.EscapeDataString(token)}";

        return new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, relative), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.PayloadSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
            })
            .Build();
    }

    [Fact]
    public async Task SignalRHub_RequiresJwtAndBroadcastsLayoutPublishedOnPublish()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        var token = await factory.LoginAndGetTokenAsync("admin", "Admin@123");

        // 无令牌连接应被拒绝并返回 401
        await using var unauthConn = CreateMonitorConnection(factory, token: null);
        var unauthEx = await Assert.ThrowsAsync<HttpRequestException>(() => unauthConn.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, unauthEx.StatusCode);

        var receivedLayout = new TaskCompletionSource<LayoutPublishedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var authConn = CreateMonitorConnection(factory, token);

        authConn.On<LayoutPublishedEvent>("LayoutPublished", payload => receivedLayout.TrySetResult(payload));
        await authConn.StartAsync();

        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        publishResp.EnsureSuccessStatusCode();

        var completed = await Task.WhenAny(receivedLayout.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(receivedLayout.Task, completed);
        var ev = await receivedLayout.Task;
        Assert.Equal(1, ev.VersionNumber);
    }

    [Fact]
    public async Task LayoutsRollback_BroadcastsLayoutPublishedToSignalRClients()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        var token = await factory.LoginAndGetTokenAsync("admin", "Admin@123");

        var publish1 = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(warehouseName: "仓V1"), WcsWebApiFactory.JsonOptions);
        publish1.EnsureSuccessStatusCode();
        var publish2 = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(warehouseName: "仓V2"), WcsWebApiFactory.JsonOptions);
        publish2.EnsureSuccessStatusCode();

        var receivedRollback = new TaskCompletionSource<LayoutPublishedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var authConn = CreateMonitorConnection(factory, token);
        authConn.On<LayoutPublishedEvent>("LayoutPublished", payload => receivedRollback.TrySetResult(payload));
        await authConn.StartAsync();

        var rollbackResp = await adminClient.PostAsync("/api/v1/layouts/rollback/1", null);
        rollbackResp.EnsureSuccessStatusCode();

        var completed = await Task.WhenAny(receivedRollback.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(receivedRollback.Task, completed);
        var ev = await receivedRollback.Task;
        Assert.Equal(1, ev.VersionNumber);
    }

    [Fact]
    public async Task SignalRMonitorNotifier_ReplacesNullNotifierAndBroadcastsAllEightEvents()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        var viewerName = $"vw_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(viewerName, "View@123", AppRoles.Viewer);
        var token = await factory.LoginAndGetTokenAsync(viewerName, "View@123");

        var notifiers = factory.Services.GetServices<IWcsMonitorNotifier>().ToList();
        var notifier = Assert.Single(notifiers);
        Assert.Equal("SignalRMonitorNotifier", notifier.GetType().Name);

        var deviceTcs = new TaskCompletionSource<DeviceStatusChangedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressTcs = new TaskCompletionSource<TaskProgressEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedTcs = new TaskCompletionSource<TaskTerminalEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedTcs = new TaskCompletionSource<TaskTerminalEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layoutTcs = new TaskCompletionSource<LayoutPublishedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitingTcs = new TaskCompletionSource<TaskWaitingEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reroutedTcs = new TaskCompletionSource<TaskReroutedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var relocationTcs = new TaskCompletionSource<RelocationCreatedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var conn = CreateMonitorConnection(factory, token);
        conn.On<DeviceStatusChangedEvent>("DeviceStatusChanged", e => deviceTcs.TrySetResult(e));
        conn.On<TaskProgressEvent>("TaskProgress", e => progressTcs.TrySetResult(e));
        conn.On<TaskTerminalEvent>("TaskCompleted", e => completedTcs.TrySetResult(e));
        conn.On<TaskTerminalEvent>("TaskFailed", e => failedTcs.TrySetResult(e));
        conn.On<LayoutPublishedEvent>("LayoutPublished", e => layoutTcs.TrySetResult(e));
        conn.On<TaskWaitingEvent>("TaskWaiting", e => waitingTcs.TrySetResult(e));
        conn.On<TaskReroutedEvent>("TaskRerouted", e => reroutedTcs.TrySetResult(e));
        conn.On<RelocationCreatedEvent>("RelocationCreated", e => relocationTcs.TrySetResult(e));
        await conn.StartAsync();

        var now = DateTime.UtcNow;
        await notifier.NotifyDeviceStatusChangedAsync(new DeviceStatusChangedEvent("SHUTTLE-01", DeviceKind.Shuttle, DeviceRunState.Busy, 88.5, DeviceChargingState.NotCharging, 1, 2, 1, true, false, null, now));
        await notifier.NotifyTaskProgressAsync(new TaskProgressEvent(10, "TSK-10", TransferTaskType.Inbound, TransferTaskStatus.Executing, 100, "SHUTTLE-01", "MOVE", TaskStepStatus.Running, 0, now));
        await notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(10, "TSK-10", TransferTaskType.Inbound, TransferTaskStatus.Completed, null, now));
        await notifier.NotifyTaskFailedAsync(new TaskTerminalEvent(11, "TSK-11", TransferTaskType.Outbound, TransferTaskStatus.Failed, "STEP_TIMEOUT", now));
        await notifier.NotifyLayoutPublishedAsync(new LayoutPublishedEvent(1, 3, now));
        await notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(12, "TSK-12", "SHUTTLE-01", "CELL:1-2-1", 15, now));
        await notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(12, "TSK-12", "SHUTTLE-01", 1, true, "rerouted", now));
        await notifier.NotifyRelocationCreatedAsync(new RelocationCreatedEvent(12, 13, "TSK-13", TransferTaskType.Clearance, "R2-C01-L01", "R3-C03-L01", now, "TSK-12"));

        var allTasks = Task.WhenAll(
            deviceTcs.Task,
            progressTcs.Task,
            completedTcs.Task,
            failedTcs.Task,
            layoutTcs.Task,
            waitingTcs.Task,
            reroutedTcs.Task,
            relocationTcs.Task);
        var winner = await Task.WhenAny(allTasks, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(allTasks, winner);

        Assert.Equal("SHUTTLE-01", (await deviceTcs.Task).DeviceId);
        Assert.Equal(DeviceRunState.Busy, (await deviceTcs.Task).State);
        Assert.Equal("TSK-10", (await progressTcs.Task).TaskNo);
        Assert.Equal(TransferTaskStatus.Completed, (await completedTcs.Task).Status);
        Assert.Equal("STEP_TIMEOUT", (await failedTcs.Task).ErrorCode);
        Assert.Equal(3, (await layoutTcs.Task).VersionNumber);
        Assert.Equal("CELL:1-2-1", (await waitingTcs.Task).ResourceKey);
        Assert.True((await reroutedTcs.Task).Succeeded);
        Assert.Equal("TSK-13", (await relocationTcs.Task).ChildTaskNo);
        Assert.Equal("TSK-12", (await relocationTcs.Task).ParentTaskNo);
    }

    [Fact]
    public async Task DevicesAndTaskRequeueEndpoints_EnforceRbacAndValidateState()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        var viewerName = $"vw_{Guid.NewGuid():N}"[..16];
        var opName = $"op_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(viewerName, "View@123", AppRoles.Viewer);
        await factory.SeedUserAsync(opName, "Oper@123", AppRoles.Operator);

        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerName, "View@123");
        using var opClient = await factory.CreateAuthenticatedClientAsync(opName, "Oper@123");

        // Viewer 可读设备与预约视图，但不能清故障、查状态或重发任务
        var devicesResp = await viewerClient.GetAsync("/api/v1/devices");
        Assert.Equal(HttpStatusCode.OK, devicesResp.StatusCode);
        var resResp = await viewerClient.GetAsync("/api/v1/devices/reservations");
        Assert.Equal(HttpStatusCode.OK, resResp.StatusCode);

        var forbiddenClear = await viewerClient.PostAsync("/api/v1/devices/SHUTTLE-01/clear-fault", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenClear.StatusCode);
        var forbiddenQuery = await viewerClient.PostAsync("/api/v1/devices/SHUTTLE-01/query-status", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenQuery.StatusCode);

        var notFoundDevice = await viewerClient.GetAsync("/api/v1/devices/NON-EXISTENT");
        Assert.Equal(HttpStatusCode.NotFound, notFoundDevice.StatusCode);
        var notFoundClear = await opClient.PostAsync("/api/v1/devices/NON-EXISTENT/clear-fault", null);
        Assert.Equal(HttpStatusCode.NotFound, notFoundClear.StatusCode);
        var notFoundQuery = await opClient.PostAsync("/api/v1/devices/NON-EXISTENT/query-status", null);
        Assert.Equal(HttpStatusCode.NotFound, notFoundQuery.StatusCode);

        // 写入一条失败任务与一条排队任务供校验
        long failedTaskId;
        long queuedTaskId;
        using (var scope = factory.Services.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var failed = new TransferTask("TSK-API-FAIL", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C01-L01", "IN-API-1");
            failed.Fail("STEP_TIMEOUT");
            var queued = new TransferTask("TSK-API-QUEUED", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C02-L01", "IN-API-2");
            await tasks.AddAsync(failed);
            await tasks.AddAsync(queued);
            await uow.SaveChangesAsync();
            failedTaskId = failed.Id;
            queuedTaskId = queued.Id;
        }

        var forbiddenRequeue = await viewerClient.PostAsync($"/api/v1/tasks/{failedTaskId}/requeue", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRequeue.StatusCode);

        var badRequeue = await opClient.PostAsync($"/api/v1/tasks/{queuedTaskId}/requeue", null);
        Assert.Equal(HttpStatusCode.BadRequest, badRequeue.StatusCode);

        var missingRequeue = await opClient.PostAsync("/api/v1/tasks/999999/requeue", null);
        Assert.Equal(HttpStatusCode.NotFound, missingRequeue.StatusCode);

        var requeueResp = await opClient.PostAsync($"/api/v1/tasks/{failedTaskId}/requeue", null);
        Assert.Equal(HttpStatusCode.OK, requeueResp.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await requeueResp.Content.ReadAsStreamAsync());
        Assert.Equal("Queued", doc.RootElement.GetProperty("data").GetProperty("status").GetString());

        // /health 包含 wcs 探针
        using var anon = factory.CreateClient();
        var healthResp = await anon.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

        using var healthScope = factory.Services.CreateScope();
        var healthService = healthScope.ServiceProvider.GetRequiredService<HealthCheckService>();
        var report = await healthService.CheckHealthAsync();
        Assert.True(report.Entries.TryGetValue("wcs", out var wcsEntry));
        Assert.Equal(HealthStatus.Healthy, wcsEntry.Status);
        Assert.Equal(false, wcsEntry.Data["enabled"]);
    }

    [Fact]
    public async Task EnabledWcsEngine_ReloadsOnPublishAndReportsHealthAndOfflineDeviceControl()
    {
        var extraConfig = new Dictionary<string, string?>
        {
            ["Wcs:ConnectTimeoutSeconds"] = "1",
            ["Wcs:ReconnectDelaySeconds"] = "30",
            ["Wcs:ScheduleIntervalMs"] = "50",
            ["Wcs:SnapshotFlushIntervalSeconds"] = "60",
        };
        using var factory = new WcsWebApiFactory(enableWcsEngine: true, extraConfig: extraConfig);
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 尚未发布布局时，wcs 健康检查应为 Degraded
        using (var scope = factory.Services.CreateScope())
        {
            var healthService = scope.ServiceProvider.GetRequiredService<HealthCheckService>();
            var initialReport = await healthService.CheckHealthAsync();
            Assert.True(initialReport.Entries.TryGetValue("wcs", out var initialWcs));
            Assert.Equal(HealthStatus.Degraded, initialWcs.Status);
            Assert.Equal(true, initialWcs.Data["enabled"]);
            Assert.Equal(false, initialWcs.Data["initialized"]);
        }

        var draft = CreateValidDraft(
            shuttlePort: GetUnusedPort(),
            conveyorPort: GetUnusedPort(),
            lift1Port: GetUnusedPort(),
            lift2Port: GetUnusedPort());
        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", draft, WcsWebApiFactory.JsonOptions);
        publishResp.EnsureSuccessStatusCode();

        // 发布后 LayoutsController 触发引擎热重载，设备列表应出现 4 台设备
        var deadline = DateTime.UtcNow.AddSeconds(5);
        JsonElement devicesData = default;
        while (DateTime.UtcNow < deadline)
        {
            var listResp = await adminClient.GetAsync("/api/v1/devices");
            listResp.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await listResp.Content.ReadAsStreamAsync());
            devicesData = doc.RootElement.GetProperty("data").Clone();
            if (devicesData.GetArrayLength() == 4)
                break;
            await Task.Delay(50);
        }

        Assert.Equal(4, devicesData.GetArrayLength());

        var getOneResp = await adminClient.GetAsync("/api/v1/devices/SHUTTLE-01");
        Assert.Equal(HttpStatusCode.OK, getOneResp.StatusCode);

        // 离线设备清故障/查状态返回 409 Conflict
        var offlineClear = await adminClient.PostAsync("/api/v1/devices/SHUTTLE-01/clear-fault", null);
        Assert.Equal(HttpStatusCode.Conflict, offlineClear.StatusCode);
        var offlineQuery = await adminClient.PostAsync("/api/v1/devices/SHUTTLE-01/query-status", null);
        Assert.Equal(HttpStatusCode.Conflict, offlineQuery.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var healthService = scope.ServiceProvider.GetRequiredService<HealthCheckService>();
            var loadedReport = await healthService.CheckHealthAsync();
            Assert.True(loadedReport.Entries.TryGetValue("wcs", out var loadedWcs));
            Assert.Equal(HealthStatus.Degraded, loadedWcs.Status);
            Assert.Equal(true, loadedWcs.Data["initialized"]);
            Assert.Equal(4, loadedWcs.Data["totalDevices"]);
        }
    }

    private sealed class StubWcsEngineControl(WcsHealthSnapshot snapshot) : IWcsEngineControl
    {
        public void NotifyWakeup(string reason) { }
        public Task RequestLayoutReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ConfirmConveyorPickupAsync(long taskId, string? operatorName = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> ResetDeviceAsync(string deviceId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> UpdateConveyorStateAsync(string deviceId, DeviceRunState state, bool isLoaded, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public WcsHealthSnapshot GetHealthSnapshot() => snapshot;
    }

    [Fact]
    public async Task ConfirmPickupEndpoints_EnforceRbacValidateStateAndCompleteOutboundOrder()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        var viewerName = $"vw_{Guid.NewGuid():N}"[..16];
        var opName = $"op_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(viewerName, "View@123", AppRoles.Viewer);
        await factory.SeedUserAsync(opName, "Oper@123", AppRoles.Operator);

        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerName, "View@123");
        using var opClient = await factory.CreateAuthenticatedClientAsync(opName, "Oper@123");

        // 1. 发布包含 1 层输送线格的有效布局
        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        publishResp.EnsureSuccessStatusCode();

        // 2. 构造两条出库任务并推进至 WaitingPickup（分别通过 taskId 与 deviceId 端点确认）
        long waitingTask1Id;
        long waitingTask2Id;
        long queuedTaskId;
        using (var scope = factory.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Wms.Repositories.ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Wms.Repositories.IContainerRepository>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var item = await items.CreateAsync("SKU-CP", "确认搬离物料", "标准箱");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            loc1.Occupy();
            loc2.Occupy();
            await containers.AddAsync(new WcsDemo.Domain.Wms.Container("CTN-CP-1", item.Id, 5, loc1.Id));
            await containers.AddAsync(new WcsDemo.Domain.Wms.Container("CTN-CP-2", item.Id, 5, loc2.Id));
            await uow.SaveChangesAsync();

            await outbound.CreateAsync("OUT-CP-1", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-CP-1", "admin");
            await outbound.StartPickingAsync("OUT-CP-1", "admin");

            await outbound.CreateAsync("OUT-CP-2", [new OrderLineInput(item.Id, 5)]);
            await outbound.AllocateAsync("OUT-CP-2", "admin");
            await outbound.StartPickingAsync("OUT-CP-2", "admin");

            var allTasks = (await tasks.ListAllAsync()).OrderBy(t => t.Id).ToList();
            allTasks[0].Start();
            allTasks[0].MarkWaitingPickup();
            allTasks[1].Start();
            allTasks[1].MarkWaitingPickup();

            var queued = new TransferTask("TSK-CP-Q", TransferTaskType.Outbound, 50, "R2-C03-L01", "CONVEYOR-01", "OUT-NONE");
            await tasks.AddAsync(queued);
            await uow.SaveChangesAsync();

            waitingTask1Id = allTasks[0].Id;
            waitingTask2Id = allTasks[1].Id;
            queuedTaskId = queued.Id;
        }

        // 3. Viewer 角色访问确认搬离接口必须返回 403 Forbidden
        var forbiddenByTask = await viewerClient.PostAsync($"/api/v1/tasks/{waitingTask1Id}/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenByTask.StatusCode);
        var forbiddenByDevice = await viewerClient.PostAsync("/api/v1/devices/CONVEYOR-01/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenByDevice.StatusCode);

        // 4. 非 WaitingPickup 状态返回 400 BadRequest；不存在的任务返回 404 NotFound
        var badState = await opClient.PostAsync($"/api/v1/tasks/{queuedTaskId}/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.BadRequest, badState.StatusCode);
        var notFoundTask = await opClient.PostAsync("/api/v1/tasks/999999/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.NotFound, notFoundTask.StatusCode);

        // 5. Operator 通过 /api/v1/tasks/{id}/confirm-pickup 确认任务 1
        var confirmTask1Resp = await opClient.PostAsync($"/api/v1/tasks/{waitingTask1Id}/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.OK, confirmTask1Resp.StatusCode);
        using (var doc1 = await JsonDocument.ParseAsync(await confirmTask1Resp.Content.ReadAsStreamAsync()))
        {
            Assert.Equal("Completed", doc1.RootElement.GetProperty("data").GetProperty("status").GetString());
        }

        // 6. Operator 通过 /api/v1/devices/{deviceId}/confirm-pickup 确认任务 2
        var confirmDevResp = await opClient.PostAsync("/api/v1/devices/CONVEYOR-01/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.OK, confirmDevResp.StatusCode);
        using (var doc2 = await JsonDocument.ParseAsync(await confirmDevResp.Content.ReadAsStreamAsync()))
        {
            Assert.Equal(waitingTask2Id, doc2.RootElement.GetProperty("data").GetProperty("id").GetInt64());
            Assert.Equal("Completed", doc2.RootElement.GetProperty("data").GetProperty("status").GetString());
        }

        // 7. 此时 CONVEYOR-01 已无 WaitingPickup 任务，再次调用返回 400 BadRequest
        var noMoreWaiting = await opClient.PostAsync("/api/v1/devices/CONVEYOR-01/confirm-pickup", null);
        Assert.Equal(HttpStatusCode.BadRequest, noMoreWaiting.StatusCode);

        // 8. 校验两张出库单均已由回调自动闭环
        using (var verifyScope = factory.Services.CreateScope())
        {
            var outbound = verifyScope.ServiceProvider.GetRequiredService<IOutboundService>();
            var o1 = await outbound.GetByNoAsync("OUT-CP-1");
            var o2 = await outbound.GetByNoAsync("OUT-CP-2");
            Assert.Equal(WcsDemo.Domain.Wms.OutboundOrderStatus.Completed, o1!.Status);
            Assert.Equal(WcsDemo.Domain.Wms.OutboundOrderStatus.Completed, o2!.Status);
        }
    }

    [Fact]
    public async Task WcsHealthCheck_CoversAllEngineHealthStates()
    {
        var context = new HealthCheckContext();

        var disabled = await new WcsHealthCheck(new StubWcsEngineControl(
                new WcsHealthSnapshot(false, false, 0, 0, 0, 0, null, null)))
            .CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Healthy, disabled.Status);

        var uninitialized = await new WcsHealthCheck(new StubWcsEngineControl(
                new WcsHealthSnapshot(true, false, 0, 0, 0, 0, null, null)))
            .CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Degraded, uninitialized.Status);

        var partialOffline = await new WcsHealthCheck(new StubWcsEngineControl(
                new WcsHealthSnapshot(true, true, 3, 4, 1, 2, 10, 2)))
            .CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Degraded, partialOffline.Status);

        var allConnected = await new WcsHealthCheck(new StubWcsEngineControl(
                new WcsHealthSnapshot(true, true, 4, 4, 1, 2, 10, 2)))
            .CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Healthy, allConnected.Status);
        Assert.Equal(2, allConnected.Data["layoutVersionNumber"]);
    }

    [Fact]
    public async Task ManualRecoveryEndpoints_EnforceOperatorOrAboveRbacAndWriteAuditLogs()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        var viewerName = $"vw_{Guid.NewGuid():N}"[..16];
        var opName = $"op_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(viewerName, "View@123", AppRoles.Viewer);
        await factory.SeedUserAsync(opName, "Oper@123", AppRoles.Operator);

        using var anonClient = factory.CreateClient();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerName, "View@123");
        using var opClient = await factory.CreateAuthenticatedClientAsync(opName, "Oper@123");

        // 1. 发布有效布局并准备物料和库位
        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        publishResp.EnsureSuccessStatusCode();

        long itemId;
        long locId;
        using (var scope = factory.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<WcsDemo.Domain.Wms.Repositories.ILocationRepository>();
            var item = await items.CreateAsync("SKU-REC-API", "恢复接口物料", "箱");
            itemId = item.Id;
            locId = (await locations.GetByCodeAsync("R2-C01-L01"))!.Id;
        }

        var conveyorPayload = new { state = "Fault", isLoaded = true };
        var locationOccupyPayload = new
        {
            status = "Occupied",
            hasContainer = true,
            containerBarcode = "PAL-API-REC-1",
            itemId,
            quantity = 6,
            remark = "API恢复补录"
        };
        var locationFreePayload = new
        {
            status = "Free",
            hasContainer = false,
            containerBarcode = (string?)null,
            itemId = (long?)null,
            quantity = (int?)null,
            remark = "API恢复清空"
        };

        // 2. 未登录访问三个写接口均返回 401 Unauthorized
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonClient.PostAsync("/api/v1/devices/SHUTTLE-01/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonClient.PutAsJsonAsync("/api/v1/devices/CONVEYOR-01/conveyor-state", conveyorPayload, WcsWebApiFactory.JsonOptions)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonClient.PutAsJsonAsync($"/api/v1/locations/{locId}", locationOccupyPayload, WcsWebApiFactory.JsonOptions)).StatusCode);

        // 3. Viewer 访问三个写接口全部返回 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PostAsync("/api/v1/devices/SHUTTLE-01/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PutAsJsonAsync("/api/v1/devices/CONVEYOR-01/conveyor-state", conveyorPayload, WcsWebApiFactory.JsonOptions)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PutAsJsonAsync($"/api/v1/locations/{locId}", locationOccupyPayload, WcsWebApiFactory.JsonOptions)).StatusCode);

        // 4. Operator 调用三个写接口均返回 200 OK
        var opReset = await opClient.PostAsync("/api/v1/devices/SHUTTLE-01/reset", null);
        Assert.Equal(HttpStatusCode.OK, opReset.StatusCode);

        var opConv = await opClient.PutAsJsonAsync("/api/v1/devices/CONVEYOR-01/conveyor-state", conveyorPayload, WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, opConv.StatusCode);
        using (var convDoc = await JsonDocument.ParseAsync(await opConv.Content.ReadAsStreamAsync()))
        {
            var data = convDoc.RootElement.GetProperty("data");
            Assert.Equal("Fault", data.GetProperty("state").GetString());
            Assert.True(data.GetProperty("isLoaded").GetBoolean());
        }

        var opLoc = await opClient.PutAsJsonAsync($"/api/v1/locations/{locId}", locationOccupyPayload, WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, opLoc.StatusCode);
        using (var locDoc = await JsonDocument.ParseAsync(await opLoc.Content.ReadAsStreamAsync()))
        {
            Assert.Equal("Occupied", locDoc.RootElement.GetProperty("data").GetProperty("status").GetString());
        }

        // 5. Admin 调用三个写接口均返回 200 OK
        var adminReset = await adminClient.PostAsync("/api/v1/devices/CONVEYOR-01/reset", null);
        Assert.Equal(HttpStatusCode.OK, adminReset.StatusCode);

        var adminConv = await adminClient.PutAsJsonAsync(
            "/api/v1/devices/CONVEYOR-01/conveyor-state",
            new { state = "Idle", isLoaded = false },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminConv.StatusCode);

        var adminLoc = await adminClient.PutAsJsonAsync($"/api/v1/locations/{locId}", locationFreePayload, WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminLoc.StatusCode);
        using (var locFreeDoc = await JsonDocument.ParseAsync(await adminLoc.Content.ReadAsStreamAsync()))
        {
            Assert.Equal("Free", locFreeDoc.RootElement.GetProperty("data").GetProperty("status").GetString());
        }

        // 6. 验证 OperationLogs 审计记录均已落库
        using (var verifyScope = factory.Services.CreateScope())
        {
            var opLogs = verifyScope.ServiceProvider.GetRequiredService<WcsDemo.Domain.System.Repositories.IOperationLogRepository>();
            var recent = await opLogs.ListRecentAsync(50);
            Assert.Contains(recent, l => l.Category == "DeviceControl" && l.UserName == opName && l.Message.Contains("SHUTTLE-01"));
            Assert.Contains(recent, l => l.Category == "DeviceControl" && l.UserName == opName && l.Message.Contains("CONVEYOR-01"));
            Assert.Contains(recent, l => l.Category == "Location" && l.UserName == opName);
            Assert.Contains(recent, l => l.Category == "DeviceControl" && l.UserName == "admin" && l.Message.Contains("CONVEYOR-01"));
            Assert.Contains(recent, l => l.Category == "Location" && l.UserName == "admin");
        }
    }
}
