using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Wms.Services;

namespace WcsDemoWebApi.Tests;

/// <summary>WMS 业务与 WCS 任务只读控制器端到端工作流集成测试。</summary>
public sealed class WmsWorkflowApiTests
{
    private sealed record ApiEnvelope<T>(bool Success, T? Data, string? Message);

    private sealed record ItemPayload(long Id, string Sku, string Name, string? Specification);

    private sealed record LocationPayload(long Id, string Code, int Row, int Column, int Layer, LocationStatus Status);

    private sealed record InboundOrderLinePayload(long Id, long ItemId, int Quantity, long? TargetLocationId);

    private sealed record InboundOrderPayload(
        long Id,
        string OrderNo,
        InboundOrderStatus Status,
        DateTime CreatedAt,
        IReadOnlyList<InboundOrderLinePayload> Lines,
        string? SourceConveyorId);

    private sealed record OutboundOrderLinePayload(
        long Id,
        long ItemId,
        int Quantity,
        long? ContainerId,
        long? SourceLocationId,
        string? TargetConveyorId);

    private sealed record OutboundOrderPayload(
        long Id,
        string OrderNo,
        OutboundOrderStatus Status,
        DateTime CreatedAt,
        IReadOnlyList<OutboundOrderLinePayload> Lines);

    private sealed record MoveOrderLinePayload(
        long Id,
        long ContainerId,
        long? SourceLocationId,
        long? SourceBufferId,
        long? TargetLocationId,
        long? TargetBufferId,
        string? SourceLocationCode = null,
        string? SourceBufferCode = null,
        string? TargetLocationCode = null,
        string? TargetBufferCode = null);

    private sealed record MoveOrderPayload(
        long Id,
        string OrderNo,
        MoveOrderStatus Status,
        long? ParentTaskId,
        DateTime CreatedAt,
        IReadOnlyList<MoveOrderLinePayload> Lines,
        string? ParentTaskNo = null);

    private sealed record TransferTaskPayload(
        long Id,
        string TaskNo,
        TransferTaskType Type,
        int Priority,
        TransferTaskStatus Status,
        string SourceCode,
        string TargetCode,
        string? OrderNo,
        long? ParentTaskId,
        int RerouteCount,
        bool WaitingForClearance,
        string? ErrorCode,
        DateTime CreatedAt,
        DateTime? StartedAt,
        DateTime? FinishedAt,
        string? ParentTaskNo = null);

    private sealed record TaskStepPayload(
        long Id,
        long TransferTaskId,
        string DeviceId,
        string Command,
        string ArgsJson,
        int SegmentIndex,
        string? ResourceKey,
        int? FromRow,
        int? FromColumn,
        int? FromLayer,
        int? ToRow,
        int? ToColumn,
        int? ToLayer,
        TaskStepStatus Status,
        string? ErrorCode,
        DateTime CreatedAt,
        DateTime? StartedAt,
        DateTime? FinishedAt);

    private sealed record TaskEventPayload(
        long Id,
        long TransferTaskId,
        TaskEventType Type,
        string Detail,
        DateTime OccurredAt);

    private static LayoutDraft CreateValidDraft()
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
            new("SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
            new("CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1, null),
            new("LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1, null),
            new("LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1, null),
        };

        return new LayoutDraft("主仓库", 3, 4, 2, cells, devices);
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<T>>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(envelope);
        Assert.True(envelope!.Success);
        Assert.NotNull(envelope.Data);
        return envelope.Data!;
    }

    [Fact]
    public async Task FullWmsWorkflow_InboundMoveOutbound_AndErrorHandling_Succeeds()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 1. Admin 发布布局，创建 Operator 与 Viewer 账号并登录
        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var opUser = $"op_{Guid.NewGuid():N}"[..14];
        var viewerUser = $"vw_{Guid.NewGuid():N}"[..14];

        var createOpResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = opUser,
                password = "Oper@123",
                displayName = "测试操作员",
                roles = new[] { AppRoles.Operator },
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createOpResp.StatusCode);

        var createViewerResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = viewerUser,
                password = "View@123",
                displayName = "测试观察员",
                roles = new[] { AppRoles.Viewer },
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createViewerResp.StatusCode);

        using var anonClient = factory.CreateClient();
        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerUser, "View@123");
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");

        // 匿名访问受保护 WMS/Task 接口返回 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/items")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/tasks")).StatusCode);

        // 2. Viewer 尝试创建物料返回 403；Operator 创建与更新物料成功
        var viewerCreateItemResp = await viewerClient.PostAsJsonAsync(
            "/api/v1/items",
            new { sku = "SKU-DENIED", name = "无权创建", specification = "1kg" },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, viewerCreateItemResp.StatusCode);

        var createItemResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/items",
            new { sku = "SKU-HTTP-01", name = "控制器测试物料", specification = "500ml*12" },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createItemResp.StatusCode);
        var createdItem = await ReadDataAsync<ItemPayload>(createItemResp);
        Assert.Equal("SKU-HTTP-01", createdItem.Sku);

        var updateItemResp = await operatorClient.PutAsJsonAsync(
            $"/api/v1/items/{createdItem.Id}",
            new { name = "控制器测试物料-已更新", specification = "500ml*24" },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, updateItemResp.StatusCode);
        var updatedItem = await ReadDataAsync<ItemPayload>(updateItemResp);
        Assert.Equal("控制器测试物料-已更新", updatedItem.Name);

        var itemsListResp = await viewerClient.GetAsync("/api/v1/items");
        Assert.Equal(HttpStatusCode.OK, itemsListResp.StatusCode);
        var itemsList = await ReadDataAsync<List<ItemPayload>>(itemsListResp);
        Assert.Contains(itemsList, x => x.Id == createdItem.Id && x.Sku == "SKU-HTTP-01");

        // Operator 创建并收货入库单
        var createInboundResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/inbound-orders",
            new
            {
                orderNo = (string?)null,
                lines = new[] { new { itemId = createdItem.Id, quantity = 10 } },
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createInboundResp.StatusCode);
        var inboundOrder = await ReadDataAsync<InboundOrderPayload>(createInboundResp);
        Assert.Equal(InboundOrderStatus.Created, inboundOrder.Status);
        Assert.Equal("CONVEYOR-01", inboundOrder.SourceConveyorId);

        var receiveResp = await operatorClient.PostAsync(
            $"/api/v1/inbound-orders/{inboundOrder.OrderNo}/receive",
            content: null);
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);
        var receivingOrder = await ReadDataAsync<InboundOrderPayload>(receiveResp);
        Assert.Equal(InboundOrderStatus.Receiving, receivingOrder.Status);
        var allocatedLocId = Assert.Single(receivingOrder.Lines).TargetLocationId;
        Assert.NotNull(allocatedLocId);

        // 查询 /api/v1/tasks 见到 Inbound Queued 任务，库位状态为 Locked
        var inboundTasksResp = await viewerClient.GetAsync("/api/v1/tasks?status=Queued&type=Inbound");
        Assert.Equal(HttpStatusCode.OK, inboundTasksResp.StatusCode);
        var inboundTasks = await ReadDataAsync<List<TransferTaskPayload>>(inboundTasksResp);
        var inboundTask = Assert.Single(inboundTasks, t => t.OrderNo == inboundOrder.OrderNo);
        Assert.Equal(TransferTaskType.Inbound, inboundTask.Type);
        Assert.Equal(TransferTaskStatus.Queued, inboundTask.Status);

        var taskDetailResp = await viewerClient.GetAsync($"/api/v1/tasks/{inboundTask.TaskNo}");
        Assert.Equal(HttpStatusCode.OK, taskDetailResp.StatusCode);
        Assert.Equal(inboundTask.Id, (await ReadDataAsync<TransferTaskPayload>(taskDetailResp)).Id);

        var stepsResp = await viewerClient.GetAsync($"/api/v1/tasks/{inboundTask.Id}/steps");
        Assert.Equal(HttpStatusCode.OK, stepsResp.StatusCode);
        _ = await ReadDataAsync<List<TaskStepPayload>>(stepsResp);

        var eventsResp = await viewerClient.GetAsync($"/api/v1/tasks/{inboundTask.Id}/events");
        Assert.Equal(HttpStatusCode.OK, eventsResp.StatusCode);
        _ = await ReadDataAsync<List<TaskEventPayload>>(eventsResp);

        var locAfterReceiveResp = await viewerClient.GetAsync($"/api/v1/locations/{allocatedLocId!.Value}");
        Assert.Equal(HttpStatusCode.OK, locAfterReceiveResp.StatusCode);
        var locAfterReceive = await ReadDataAsync<LocationPayload>(locAfterReceiveResp);
        Assert.Equal(LocationStatus.Locked, locAfterReceive.Status);

        // 3. 获取 scoped ITaskCompletionCallback 回调完成入库任务
        using (var scope = factory.Services.CreateScope())
        {
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            await callback.OnTaskCompletedAsync(inboundTask.Id);
        }

        var containersResp = await viewerClient.GetAsync($"/api/v1/inventory/containers?sku={createdItem.Sku}");
        Assert.Equal(HttpStatusCode.OK, containersResp.StatusCode);
        var containers = await ReadDataAsync<List<ContainerView>>(containersResp);
        var container = Assert.Single(containers);
        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(allocatedLocId.Value, container.LocationId);
        Assert.Equal(10, container.Quantity);

        var inboundAfterComplete = await ReadDataAsync<InboundOrderPayload>(
            await viewerClient.GetAsync($"/api/v1/inbound-orders/{inboundOrder.OrderNo}"));
        Assert.Equal(InboundOrderStatus.Completed, inboundAfterComplete.Status);

        var txAfterInbound = await ReadDataAsync<List<InventoryTransactionView>>(
            await viewerClient.GetAsync($"/api/v1/inventory/transactions?containerId={container.Id}&take=50"));
        Assert.Contains(txAfterInbound, tx => tx.Type == InventoryTransactionType.Inbound && tx.OrderNo == inboundOrder.OrderNo);

        // 6a. 在库位被占用时禁用库位返回 400 ProblemDetails
        var disableOccupiedResp = await operatorClient.PostAsync(
            $"/api/v1/locations/{allocatedLocId.Value}/disable",
            content: null);
        Assert.Equal(HttpStatusCode.BadRequest, disableOccupiedResp.StatusCode);
        var disableProblem = await disableOccupiedResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, disableProblem?.Status);

        // 4. Operator 发起移库单 POST /api/v1/move-orders → 完成后容器移至新库位
        var freeLocations = await ReadDataAsync<List<LocationPayload>>(
            await viewerClient.GetAsync("/api/v1/locations?status=Free"));
        var moveTargetLoc = freeLocations.First(l => l.Id != allocatedLocId.Value);

        var createMoveResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/move-orders",
            new { containerId = container.Id, targetLocationId = moveTargetLoc.Id },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createMoveResp.StatusCode);
        var moveOrder = await ReadDataAsync<MoveOrderPayload>(createMoveResp);
        Assert.Equal(MoveOrderStatus.Executing, moveOrder.Status);
        Assert.Null(moveOrder.ParentTaskId);
        Assert.Single(moveOrder.Lines);

        var moveTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await viewerClient.GetAsync("/api/v1/tasks?status=Queued&type=Move"));
        var moveTask = Assert.Single(moveTasks, t => t.OrderNo == moveOrder.OrderNo);

        using (var scope = factory.Services.CreateScope())
        {
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            await callback.OnTaskCompletedAsync(moveTask.Id);
        }

        var moveAfterComplete = await ReadDataAsync<MoveOrderPayload>(
            await viewerClient.GetAsync($"/api/v1/move-orders/{moveOrder.OrderNo}"));
        Assert.Equal(MoveOrderStatus.Completed, moveAfterComplete.Status);

        var containerAfterMove = await ReadDataAsync<ContainerView>(
            await viewerClient.GetAsync($"/api/v1/inventory/containers/{container.Id}"));
        Assert.Equal(moveTargetLoc.Id, containerAfterMove.LocationId);

        var oldLocAfterMove = await ReadDataAsync<LocationPayload>(
            await viewerClient.GetAsync($"/api/v1/locations/{allocatedLocId.Value}"));
        Assert.Equal(LocationStatus.Free, oldLocAfterMove.Status);

        // 5. Operator 创建出库单 → 分配 → 开始拣货 → 回调完成 → 验证 Completed & 库位 Free
        var createOutboundResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/outbound-orders",
            new
            {
                orderNo = (string?)null,
                lines = new[] { new { itemId = createdItem.Id, quantity = 10 } },
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createOutboundResp.StatusCode);
        var outboundOrder = await ReadDataAsync<OutboundOrderPayload>(createOutboundResp);
        Assert.Equal(OutboundOrderStatus.Created, outboundOrder.Status);

        var allocateResp = await operatorClient.PostAsync(
            $"/api/v1/outbound-orders/{outboundOrder.OrderNo}/allocate",
            content: null);
        Assert.Equal(HttpStatusCode.OK, allocateResp.StatusCode);
        var allocatedOutbound = await ReadDataAsync<OutboundOrderPayload>(allocateResp);
        Assert.Equal(OutboundOrderStatus.Allocated, allocatedOutbound.Status);
        Assert.Equal(moveTargetLoc.Id, Assert.Single(allocatedOutbound.Lines).SourceLocationId);

        var pickResp = await operatorClient.PostAsync(
            $"/api/v1/outbound-orders/{outboundOrder.OrderNo}/pick",
            content: null);
        Assert.Equal(HttpStatusCode.OK, pickResp.StatusCode);
        var pickingOutbound = await ReadDataAsync<OutboundOrderPayload>(pickResp);
        Assert.Equal(OutboundOrderStatus.Picking, pickingOutbound.Status);
        Assert.Equal("CONVEYOR-01", Assert.Single(pickingOutbound.Lines).TargetConveyorId);

        var outboundTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await viewerClient.GetAsync("/api/v1/tasks?status=Queued&type=Outbound"));
        var outboundTask = Assert.Single(outboundTasks, t => t.OrderNo == outboundOrder.OrderNo);

        using (var scope = factory.Services.CreateScope())
        {
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            await callback.OnTaskCompletedAsync(outboundTask.Id);
        }

        var outboundAfterComplete = await ReadDataAsync<OutboundOrderPayload>(
            await viewerClient.GetAsync($"/api/v1/outbound-orders/{outboundOrder.OrderNo}"));
        Assert.Equal(OutboundOrderStatus.Completed, outboundAfterComplete.Status);

        var locAfterOutbound = await ReadDataAsync<LocationPayload>(
            await viewerClient.GetAsync($"/api/v1/locations/{moveTargetLoc.Id}"));
        Assert.Equal(LocationStatus.Free, locAfterOutbound.Status);

        var allTx = await ReadDataAsync<List<InventoryTransactionView>>(
            await viewerClient.GetAsync("/api/v1/inventory/transactions?take=50"));
        Assert.Contains(allTx, tx => tx.Type == InventoryTransactionType.Outbound && tx.OrderNo == outboundOrder.OrderNo);

        // 6b. 查询不存在订单号与任务返回 404 ProblemDetails，非法 take 返回 400 ProblemDetails
        var missingInboundResp = await viewerClient.GetAsync("/api/v1/inbound-orders/IN-NOT-EXISTS");
        Assert.Equal(HttpStatusCode.NotFound, missingInboundResp.StatusCode);
        Assert.Equal(404, (await missingInboundResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions))?.Status);

        var missingOutboundResp = await viewerClient.GetAsync("/api/v1/outbound-orders/OUT-NOT-EXISTS");
        Assert.Equal(HttpStatusCode.NotFound, missingOutboundResp.StatusCode);

        var missingMoveResp = await viewerClient.GetAsync("/api/v1/move-orders/MOV-NOT-EXISTS");
        Assert.Equal(HttpStatusCode.NotFound, missingMoveResp.StatusCode);

        var missingTaskResp = await viewerClient.GetAsync("/api/v1/tasks/TSK-NOT-EXISTS");
        Assert.Equal(HttpStatusCode.NotFound, missingTaskResp.StatusCode);

        var missingStepsResp = await viewerClient.GetAsync("/api/v1/tasks/999999/steps");
        Assert.Equal(HttpStatusCode.NotFound, missingStepsResp.StatusCode);

        var invalidTakeResp = await viewerClient.GetAsync("/api/v1/tasks?take=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalidTakeResp.StatusCode);
        Assert.Equal(400, (await invalidTakeResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions))?.Status);

        var overTakeTasksResp = await viewerClient.GetAsync("/api/v1/tasks?take=501");
        Assert.Equal(HttpStatusCode.BadRequest, overTakeTasksResp.StatusCode);
        Assert.Equal(400, (await overTakeTasksResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions))?.Status);

        var overTakeTxResp = await viewerClient.GetAsync("/api/v1/inventory/transactions?take=501");
        Assert.Equal(HttpStatusCode.BadRequest, overTakeTxResp.StatusCode);
        Assert.Equal(400, (await overTakeTxResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions))?.Status);
    }

    [Fact]
    public async Task CreateOrders_WithNullLineElement_Return400ProblemDetails()
    {
        using var factory = new WcsWebApiFactory();
        var opUser = $"op_null_{Guid.NewGuid():N}"[..14];
        await factory.SeedUserAsync(opUser, "Oper@123", AppRoles.Operator);
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");

        using var inboundContent = new StringContent(
            """{"lines":[null]}""",
            System.Text.Encoding.UTF8,
            "application/json");
        var inboundResp = await operatorClient.PostAsync("/api/v1/inbound-orders", inboundContent);
        Assert.Equal(HttpStatusCode.BadRequest, inboundResp.StatusCode);
        var inboundProblem = await inboundResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, inboundProblem?.Status);

        using var outboundContent = new StringContent(
            """{"lines":[null]}""",
            System.Text.Encoding.UTF8,
            "application/json");
        var outboundResp = await operatorClient.PostAsync("/api/v1/outbound-orders", outboundContent);
        Assert.Equal(HttpStatusCode.BadRequest, outboundResp.StatusCode);
        var outboundProblem = await outboundResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, outboundProblem?.Status);
    }

    [Fact]
    public async Task LocationToggle_AndOrderCancel_WorkThroughHttpEndpoints()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var opUser = $"op_{Guid.NewGuid():N}"[..14];
        await factory.SeedUserAsync(opUser, "Oper@123", AppRoles.Operator);
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");

        // 启禁用空闲库位
        var locations = await ReadDataAsync<List<LocationPayload>>(
            await operatorClient.GetAsync("/api/v1/locations?layer=1"));
        var targetLoc = locations.First();

        var disabledLoc = await ReadDataAsync<LocationPayload>(
            await operatorClient.PostAsync($"/api/v1/locations/{targetLoc.Id}/disable", content: null));
        Assert.Equal(LocationStatus.Disabled, disabledLoc.Status);

        var enabledLoc = await ReadDataAsync<LocationPayload>(
            await operatorClient.PostAsync($"/api/v1/locations/{targetLoc.Id}/enable", content: null));
        Assert.Equal(LocationStatus.Free, enabledLoc.Status);

        // 创建物料并测试入库单/出库单取消与列表查询
        var item = await ReadDataAsync<ItemPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/items",
                new { sku = "SKU-CANCEL-01", name = "取消测试物料" },
                WcsWebApiFactory.JsonOptions));

        var inbound = await ReadDataAsync<InboundOrderPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/inbound-orders",
                new { orderNo = (string?)null, lines = new[] { new { itemId = item.Id, quantity = 5 } } },
                WcsWebApiFactory.JsonOptions));

        var cancelledInbound = await ReadDataAsync<InboundOrderPayload>(
            await operatorClient.PostAsync($"/api/v1/inbound-orders/{inbound.OrderNo}/cancel", content: null));
        Assert.Equal(InboundOrderStatus.Cancelled, cancelledInbound.Status);

        var inboundList = await ReadDataAsync<List<InboundOrderPayload>>(
            await operatorClient.GetAsync("/api/v1/inbound-orders?status=Cancelled"));
        Assert.Contains(inboundList, o => o.OrderNo == inbound.OrderNo);

        var outbound = await ReadDataAsync<OutboundOrderPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/outbound-orders",
                new { orderNo = (string?)null, lines = new[] { new { itemId = item.Id, quantity = 5 } } },
                WcsWebApiFactory.JsonOptions));

        var cancelledOutbound = await ReadDataAsync<OutboundOrderPayload>(
            await operatorClient.PostAsync($"/api/v1/outbound-orders/{outbound.OrderNo}/cancel", content: null));
        Assert.Equal(OutboundOrderStatus.Cancelled, cancelledOutbound.Status);

        var outboundList = await ReadDataAsync<List<OutboundOrderPayload>>(
            await operatorClient.GetAsync("/api/v1/outbound-orders?status=Cancelled"));
        Assert.Contains(outboundList, o => o.OrderNo == outbound.OrderNo);

        var moveOrdersList = await ReadDataAsync<List<MoveOrderPayload>>(
            await operatorClient.GetAsync("/api/v1/move-orders"));
        Assert.Empty(moveOrdersList);
    }

    [Fact]
    public async Task MultiConveyorWorkflow_InboundBindingAndOutboundAutoAllocation_WorkThroughHttpEndpoints()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 构造双输送线布局：CONVEYOR-01 在 (3,1)，CONVEYOR-02 在 (3,4)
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

            cells.Add(new LayoutCellDraft(layer, 3, 1, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, layer == 1 ? GridCellKind.Conveyor : GridCellKind.Aisle, GridDirection.North | GridDirection.West));
        }

        var draft = new LayoutDraft(
            "双输送线主仓",
            3,
            4,
            2,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, 5201, 3, 1, 1, null),
                new LayoutDeviceDraft("CONVEYOR-02", DeviceKind.Conveyor, 5202, 3, 4, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1, null),
            ]);

        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            draft,
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var opUser = $"op_cv_{Guid.NewGuid():N}"[..14];
        await factory.SeedUserAsync(opUser, "Oper@123", AppRoles.Operator);
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");

        var item = await ReadDataAsync<ItemPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/items",
                new { sku = "SKU-CV-API", name = "双口测试物料" },
                WcsWebApiFactory.JsonOptions));

        // 1. 多输送线布局下未传 sourceConveyorId → 400 ProblemDetails
        var missingCvResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/inbound-orders",
            new { orderNo = "IN-API-MISSING", lines = new[] { new { itemId = item.Id, quantity = 10 } } },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, missingCvResp.StatusCode);

        // 2. 传入不存在的 sourceConveyorId → 400 ProblemDetails
        var invalidCvResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/inbound-orders",
            new
            {
                orderNo = "IN-API-BAD",
                lines = new[] { new { itemId = item.Id, quantity = 10 } },
                sourceConveyorId = "CV-UNKNOWN",
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCvResp.StatusCode);

        // 3. 传入两行入库单绑定 conveyor-02（小写）→ 201 规范化为 CONVEYOR-02 并完成入库
        var createInboundResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/inbound-orders",
            new
            {
                orderNo = "IN-API-CV02",
                lines = new[]
                {
                    new { itemId = item.Id, quantity = 10 },
                    new { itemId = item.Id, quantity = 10 },
                },
                sourceConveyorId = "conveyor-02",
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createInboundResp.StatusCode);
        var createdInbound = await ReadDataAsync<InboundOrderPayload>(createInboundResp);
        Assert.Equal("CONVEYOR-02", createdInbound.SourceConveyorId);

        var receiveResp = await operatorClient.PostAsync(
            $"/api/v1/inbound-orders/{createdInbound.OrderNo}/receive",
            content: null);
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);

        var inboundTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await operatorClient.GetAsync("/api/v1/tasks?status=Queued&type=Inbound"));
        var orderInboundTasks = inboundTasks.Where(t => t.OrderNo == createdInbound.OrderNo).ToList();
        Assert.Equal(2, orderInboundTasks.Count);
        Assert.All(orderInboundTasks, t => Assert.Equal("CONVEYOR-02", t.SourceCode));

        // 回调完成两条入库任务生成 2 托库存
        using (var scope = factory.Services.CreateScope())
        {
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            foreach (var t in orderInboundTasks)
                await callback.OnTaskCompletedAsync(t.Id);
        }

        // 4. 创建 2 行出库单 → 分配 → 拣货 → 返回两行负载均衡分配的 targetConveyorId
        var outboundOrder = await ReadDataAsync<OutboundOrderPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/outbound-orders",
                new
                {
                    orderNo = "OUT-API-BAL",
                    lines = new[]
                    {
                        new { itemId = item.Id, quantity = 10 },
                        new { itemId = item.Id, quantity = 10 },
                    },
                },
                WcsWebApiFactory.JsonOptions));

        var allocResp = await operatorClient.PostAsync(
            $"/api/v1/outbound-orders/{outboundOrder.OrderNo}/allocate",
            content: null);
        Assert.Equal(HttpStatusCode.OK, allocResp.StatusCode);

        var pickResp = await operatorClient.PostAsync(
            $"/api/v1/outbound-orders/{outboundOrder.OrderNo}/pick",
            content: null);
        Assert.Equal(HttpStatusCode.OK, pickResp.StatusCode);
        var picking = await ReadDataAsync<OutboundOrderPayload>(pickResp);
        var lineTargets = picking.Lines.Select(l => l.TargetConveyorId).ToList();
        Assert.Contains("CONVEYOR-01", lineTargets);
        Assert.Contains("CONVEYOR-02", lineTargets);

        var outboundTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await operatorClient.GetAsync("/api/v1/tasks?status=Queued&type=Outbound"));
        var orderOutboundTasks = outboundTasks.Where(t => t.OrderNo == outboundOrder.OrderNo).ToList();
        Assert.Equal(2, orderOutboundTasks.Count);
        Assert.Contains(orderOutboundTasks, t => t.TargetCode == "CONVEYOR-01");
        Assert.Contains(orderOutboundTasks, t => t.TargetCode == "CONVEYOR-02");
    }

    [Fact]
    public async Task InventoryContainers_FilterByBatchNo_AndExposeBatchAndInboundAt_ThroughHttpEndpoint()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var opUser = $"op_bt_{Guid.NewGuid():N}"[..14];
        await factory.SeedUserAsync(opUser, "Oper@123", AppRoles.Operator);
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");

        var item = await ReadDataAsync<ItemPayload>(
            await operatorClient.PostAsJsonAsync(
                "/api/v1/items",
                new { sku = "SKU-BATCH-API", name = "批次查询物料" },
                WcsWebApiFactory.JsonOptions));

        var locations = await ReadDataAsync<List<LocationPayload>>(
            await operatorClient.GetAsync("/api/v1/locations?status=Free"));
        var loc1 = locations[0];
        var loc2 = locations[1];

        var put1 = await operatorClient.PutAsJsonAsync(
            $"/api/v1/locations/{loc1.Id}",
            new
            {
                status = LocationStatus.Occupied,
                hasContainer = true,
                containerBarcode = "PAL-API-B1",
                itemId = item.Id,
                quantity = 10,
                remark = "批次1补录",
                batchNo = "2026-12-07",
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, put1.StatusCode);

        var put2 = await operatorClient.PutAsJsonAsync(
            $"/api/v1/locations/{loc2.Id}",
            new
            {
                status = LocationStatus.Occupied,
                hasContainer = true,
                containerBarcode = "PAL-API-B2",
                itemId = item.Id,
                quantity = 15,
                remark = "批次2补录",
                batchNo = "20261208",
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, put2.StatusCode);

        var compactResp = await operatorClient.GetAsync("/api/v1/inventory/containers?batchNo=20261208");
        Assert.Equal(HttpStatusCode.OK, compactResp.StatusCode);
        var compactList = await ReadDataAsync<List<ContainerView>>(compactResp);
        var cDec08 = Assert.Single(compactList);
        Assert.Equal("PAL-API-B2", cDec08.Barcode);
        Assert.Equal("20261208", cDec08.BatchNo);
        Assert.True(cDec08.InboundAt > DateTime.MinValue);

        var hyphenResp = await operatorClient.GetAsync($"/api/v1/inventory/containers?sku={item.Sku}&status=InStock&batchNo=2026-12-07");
        Assert.Equal(HttpStatusCode.OK, hyphenResp.StatusCode);
        var hyphenList = await ReadDataAsync<List<ContainerView>>(hyphenResp);
        var cDec07 = Assert.Single(hyphenList);
        Assert.Equal("PAL-API-B1", cDec07.Barcode);
        Assert.Equal("20261207", cDec07.BatchNo);
    }

    [Fact]
    public async Task MoveOrdersAndTasksEndpoints_ReturnResolvedLocationBufferCodesAndParentTaskNo_IncludingAfterLocationRebuild()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        await factory.SeedUserAsync("op_codes", "Op@123456", AppRoles.Operator);
        using var client = await factory.CreateAuthenticatedClientAsync("op_codes", "Op@123456");

        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        string clrOrderNo;
        string rstOrderNo;
        string clrTaskNo;
        string parentTaskNo;
        string expectedSourceCode;
        string expectedBufferCode;
        long containerId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDemo.Infrastructure.Persistence.WcsDbContext>();
            var loc1 = db.Locations.First(l => l.Code == "R2-C01-L01");
            var buf1 = db.BufferPositions.First(b => b.Layer == 1);
            expectedSourceCode = loc1.Code;
            expectedBufferCode = buf1.Code;

            var item = new Item("SKU-CODE-TEST", "编码测试物料");
            await db.Items.AddAsync(item);
            await db.SaveChangesAsync();

            var container = new Container("CNT-CODE-01", item.Id, 5, loc1.Id);
            await db.Containers.AddAsync(container);

            var parentTask = new TransferTask("TSK-PARENT-900", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-900");
            await db.TransferTasks.AddAsync(parentTask);
            await db.SaveChangesAsync();
            parentTaskNo = parentTask.TaskNo;
            containerId = container.Id;

            var clrOrder = new MoveOrder("CLR-CODE-001", parentTask.Id);
            clrOrder.AddClearanceLine(container.Id, loc1.Id, buf1.Id);
            clrOrder.Start();
            await db.MoveOrders.AddAsync(clrOrder);

            var clrTask = new TransferTask(
                "TSK-CLR-901",
                TransferTaskType.Clearance,
                80,
                loc1.Code,
                buf1.Code,
                clrOrder.OrderNo,
                parentTask.Id);
            await db.TransferTasks.AddAsync(clrTask);

            var rstOrder = new MoveOrder("RST-CODE-001", parentTask.Id);
            rstOrder.AddRestoreLine(container.Id, buf1.Id, loc1.Id);
            rstOrder.Start();
            await db.MoveOrders.AddAsync(rstOrder);

            var rstTask = new TransferTask(
                "TSK-RST-902",
                TransferTaskType.Restore,
                70,
                buf1.Code,
                loc1.Code,
                rstOrder.OrderNo,
                parentTask.Id);
            await db.TransferTasks.AddAsync(rstTask);

            container.StageTo(buf1.Id, loc1.Id, parentTask.Id);
            await db.InventoryTransactions.AddAsync(new InventoryTransaction(
                InventoryTransactionType.Clearance,
                item.Id,
                5,
                container.Id,
                fromLocationId: loc1.Id,
                toLocationId: null,
                orderNo: clrOrder.OrderNo,
                fromBufferId: null,
                toBufferId: buf1.Id));
            await db.SaveChangesAsync();

            clrOrderNo = clrOrder.OrderNo;
            rstOrderNo = rstOrder.OrderNo;
            clrTaskNo = clrTask.TaskNo;
        }

        // 1. 移库单列表与详情返回库位编码、缓冲位编码与真实父任务号
        var moveList = await ReadDataAsync<List<MoveOrderPayload>>(await client.GetAsync("/api/v1/move-orders"));
        var moveItem = Assert.Single(moveList, m => m.OrderNo == clrOrderNo);
        Assert.Equal(parentTaskNo, moveItem.ParentTaskNo);
        var moveLine = Assert.Single(moveItem.Lines);
        Assert.Equal(expectedSourceCode, moveLine.SourceLocationCode);
        Assert.Equal(expectedBufferCode, moveLine.TargetBufferCode);

        var rstItem = Assert.Single(moveList, m => m.OrderNo == rstOrderNo);
        Assert.Equal(parentTaskNo, rstItem.ParentTaskNo);
        var rstLine = Assert.Single(rstItem.Lines);
        Assert.Equal(expectedBufferCode, rstLine.SourceBufferCode);
        Assert.Equal(expectedSourceCode, rstLine.TargetLocationCode);

        // 2. 任务列表仅筛选 Clearance（父任务不在本次结果集内）及单条详情均返回 ParentTaskNo
        var clrTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await client.GetAsync("/api/v1/tasks?type=Clearance"));
        var listedClr = Assert.Single(clrTasks, t => t.TaskNo == clrTaskNo);
        Assert.Equal(parentTaskNo, listedClr.ParentTaskNo);

        var singleClr = await ReadDataAsync<TransferTaskPayload>(
            await client.GetAsync($"/api/v1/tasks/{clrTaskNo}"));
        Assert.Equal(parentTaskNo, singleClr.ParentTaskNo);

        // 3. 容器暂存视图返回暂存缓冲位编码、原库位编码与触发父任务号
        var containerView = await ReadDataAsync<ContainerView>(
            await client.GetAsync($"/api/v1/inventory/containers/{containerId}"));
        Assert.Equal(expectedBufferCode, containerView.StagingBufferCode);
        Assert.Equal(expectedSourceCode, containerView.OriginalLocationCode);
        Assert.Equal(parentTaskNo, containerView.StagedByTaskNo);

        // 4. 模拟布局重发清空并重建 Locations（旧 LocationId 不再存在）后，历史移库单与库存流水仍能回溯真实库位编码
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDemo.Infrastructure.Persistence.WcsDbContext>();
            db.Locations.RemoveRange(db.Locations.ToList());
            await db.SaveChangesAsync();
        }

        var moveAfterRebuild = await ReadDataAsync<MoveOrderPayload>(
            await client.GetAsync($"/api/v1/move-orders/{clrOrderNo}"));
        var rebuiltLine = Assert.Single(moveAfterRebuild.Lines);
        Assert.Equal(expectedSourceCode, rebuiltLine.SourceLocationCode);
        Assert.Equal(expectedBufferCode, rebuiltLine.TargetBufferCode);
        Assert.Equal(parentTaskNo, moveAfterRebuild.ParentTaskNo);

        var rstAfterRebuild = await ReadDataAsync<MoveOrderPayload>(
            await client.GetAsync($"/api/v1/move-orders/{rstOrderNo}"));
        var rebuiltRstLine = Assert.Single(rstAfterRebuild.Lines);
        Assert.Equal(expectedBufferCode, rebuiltRstLine.SourceBufferCode);
        Assert.Equal(expectedSourceCode, rebuiltRstLine.TargetLocationCode);
        Assert.Equal(parentTaskNo, rstAfterRebuild.ParentTaskNo);

        var txAfterRebuild = await ReadDataAsync<List<InventoryTransactionView>>(
            await client.GetAsync($"/api/v1/inventory/transactions?containerId={containerId}"));
        var clrTx = Assert.Single(txAfterRebuild);
        Assert.Equal(expectedSourceCode, clrTx.FromLocationCode);
        Assert.Equal(expectedBufferCode, clrTx.ToBufferCode);
    }
}
