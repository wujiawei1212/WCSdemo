using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Wms.Services;

namespace WcsDemoWebApi.Tests;

/// <summary>布局管理、模拟器布局导出、充电策略与仿真参数 WebApi 集成测试。</summary>
public sealed class LayoutsAndSettingsApiTests
{
    private sealed record ApiEnvelope<T>(bool Success, T? Data, string? Message);

    private sealed record ChargingPolicyPayload(
        long Id,
        string? DeviceId,
        double LowBatteryThreshold,
        double CriticalBatteryThreshold,
        double TargetChargeLevel,
        bool AllowChargeDuringTask,
        ChargingPriority ChargeTaskPriority,
        double ChargeInterruptibleThreshold = 50,
        double IdleChargeTriggerThreshold = 70,
        int IdleChargeDelayMinutes = 10);

    private sealed record SimulationSettingPayload(
        long Id,
        double TravelSecondsPerCell,
        double ForkSecondsPerOperation,
        double ConveyorSecondsPerSegment,
        double LiftSecondsPerLayer,
        double BatteryDrainPerCell,
        double ForkBatteryDrain,
        double ChargeRatePerSecond,
        double TargetChargeLevel,
        int StatusReportIntervalSeconds,
        double RandomFailureRate,
        int FailOnTaskNumber,
        int WaitTimeoutSeconds,
        int RerouteLimit,
        bool AutoConfirmOutboundPickup,
        double StandbyBatteryDrainPerMinute = 1.0);

    private static LayoutDraft CreateValidDraft(
        string warehouseName = "主仓库",
        int layers = 2)
    {
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= layers; layer++)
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

        return new LayoutDraft(warehouseName, 3, 4, layers, cells, devices);
    }

    [Fact]
    public async Task AuthorizationMatrix_EnforcesRolesAcrossLayoutAndSettingsEndpoints()
    {
        using var factory = new WcsWebApiFactory();
        var opUser = $"op_{Guid.NewGuid():N}"[..16];
        var viewerUser = $"vw_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(opUser, "Oper@123", AppRoles.Operator);
        await factory.SeedUserAsync(viewerUser, "View@123", AppRoles.Viewer);

        using var anonClient = factory.CreateClient();
        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerUser, "View@123");
        using var operatorClient = await factory.CreateAuthenticatedClientAsync(opUser, "Oper@123");
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 匿名访问受保护接口返回 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/layouts/current")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/settings/simulation")).StatusCode);

        // Operator 调用仅管理员接口返回 403
        var opPublishResp = await operatorClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, opPublishResp.StatusCode);

        var opRollbackResp = await operatorClient.PostAsync("/api/v1/layouts/rollback/1", content: null);
        Assert.Equal(HttpStatusCode.Forbidden, opRollbackResp.StatusCode);

        var opSimResp = await operatorClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.2,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 90.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, opSimResp.StatusCode);

        var opGlobalPolicyResp = await operatorClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 20.0,
                criticalBatteryThreshold = 10.0,
                targetChargeLevel = 90.0,
                allowChargeDuringTask = false,
                chargeTaskPriority = ChargingPriority.High,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, opGlobalPolicyResp.StatusCode);

        var opDevicePolicyResp = await operatorClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policies/SHUTTLE-01",
            new
            {
                lowBatteryThreshold = 25.0,
                criticalBatteryThreshold = 12.0,
                targetChargeLevel = 92.0,
                allowChargeDuringTask = true,
                chargeTaskPriority = ChargingPriority.Normal,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, opDevicePolicyResp.StatusCode);

        // Admin 发布布局与更新仿真参数均返回 200
        var adminPublishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminPublishResp.StatusCode);

        var adminSimResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.2,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 90.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminSimResp.StatusCode);

        // Viewer 读取布局与设置均返回 200
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/v1/layouts/current")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/v1/layouts/versions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/v1/layouts/versions/1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/v1/settings/charging-policies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/v1/settings/simulation")).StatusCode);
    }

    [Fact]
    public async Task UninitializedWarehouse_CurrentAndSimulatorReturn404ProblemDetails()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var anonClient = factory.CreateClient();

        var currentResp = await adminClient.GetAsync("/api/v1/layouts/current");
        Assert.Equal(HttpStatusCode.NotFound, currentResp.StatusCode);
        var currentProblem = await currentResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(currentProblem);
        Assert.Equal(404, currentProblem!.Status);

        var simResp = await anonClient.GetAsync("/api/v1/layouts/simulator");
        Assert.Equal(HttpStatusCode.NotFound, simResp.StatusCode);
        var simProblem = await simResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(simProblem);
        Assert.Equal(404, simProblem!.Status);
    }

    [Fact]
    public async Task PublishLayout_ThenQueryCurrentVersionsRollbackAndSimulatorExport_Succeeds()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var anonClient = factory.CreateClient();

        // 发布第 1 版 3×4×2 布局
        var publishV1 = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft("主仓库-V1"),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishV1.StatusCode);

        var currentResp = await adminClient.GetAsync("/api/v1/layouts/current");
        Assert.Equal(HttpStatusCode.OK, currentResp.StatusCode);
        var currentEnvelope = await currentResp.Content.ReadFromJsonAsync<ApiEnvelope<PublishedLayoutView>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(currentEnvelope);
        Assert.True(currentEnvelope!.Success);
        Assert.NotNull(currentEnvelope.Data);
        Assert.Equal(1, currentEnvelope.Data!.CurrentVersionNumber);
        Assert.Equal("主仓库-V1", currentEnvelope.Data.WarehouseName);
        Assert.Equal(3, currentEnvelope.Data.Rows);
        Assert.Equal(4, currentEnvelope.Data.Columns);
        Assert.Equal(2, currentEnvelope.Data.Layers);
        Assert.Equal(24, currentEnvelope.Data.Cells.Count);
        Assert.Equal(4, currentEnvelope.Data.Devices.Count);

        // 匿名拉取裸 SimulatorLayoutExportDto JSON
        var simResp = await anonClient.GetAsync("/api/v1/layouts/simulator");
        Assert.Equal(HttpStatusCode.OK, simResp.StatusCode);
        var simExport = await simResp.Content.ReadFromJsonAsync<SimulatorLayoutExportDto>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(simExport);
        Assert.Equal(1, simExport!.Version);
        Assert.Equal(3, simExport.Warehouse.Rows);
        Assert.Equal(4, simExport.Warehouse.Columns);
        Assert.Equal(2, simExport.Warehouse.Layers);
        Assert.Equal(24, simExport.Grid.Cells.Count);
        Assert.Equal(4, simExport.Devices.Count);
        Assert.Equal(2, simExport.ChargingStations.Count);
        Assert.Equal(90, simExport.Simulation.TargetChargeLevel);

        // 发布第 2 版（1 层，12 格）并回滚至第 1 版（2 层，24 格）
        var publishV2 = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft("主仓库-V2", layers: 1),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishV2.StatusCode);
        var v2Envelope = await publishV2.Content.ReadFromJsonAsync<ApiEnvelope<PublishedLayoutView>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(2, v2Envelope?.Data?.CurrentVersionNumber);
        Assert.Equal(1, v2Envelope?.Data?.Layers);
        Assert.Equal(12, v2Envelope?.Data?.Cells.Count);

        var versionsResp = await adminClient.GetAsync("/api/v1/layouts/versions");
        Assert.Equal(HttpStatusCode.OK, versionsResp.StatusCode);
        var versionsEnvelope = await versionsResp.Content.ReadFromJsonAsync<ApiEnvelope<IReadOnlyList<LayoutVersionSummary>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(versionsEnvelope?.Data);
        Assert.Equal(2, versionsEnvelope!.Data!.Count);

        var v1DetailResp = await adminClient.GetAsync("/api/v1/layouts/versions/1");
        Assert.Equal(HttpStatusCode.OK, v1DetailResp.StatusCode);
        var v1Detail = await v1DetailResp.Content.ReadFromJsonAsync<ApiEnvelope<PublishedLayoutView>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(1, v1Detail?.Data?.CurrentVersionNumber);
        Assert.Equal(2, v1Detail?.Data?.Layers);
        Assert.Equal(24, v1Detail?.Data?.Cells.Count);

        var rollbackResp = await adminClient.PostAsync("/api/v1/layouts/rollback/1", content: null);
        Assert.Equal(HttpStatusCode.OK, rollbackResp.StatusCode);
        var rollbackEnvelope = await rollbackResp.Content.ReadFromJsonAsync<ApiEnvelope<PublishedLayoutView>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(1, rollbackEnvelope?.Data?.CurrentVersionNumber);
        Assert.Equal(2, rollbackEnvelope?.Data?.Layers);
        Assert.Equal(24, rollbackEnvelope?.Data?.Cells.Count);

        var afterRollbackCurrent = await (await adminClient.GetAsync("/api/v1/layouts/current"))
            .Content.ReadFromJsonAsync<ApiEnvelope<PublishedLayoutView>>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(1, afterRollbackCurrent?.Data?.CurrentVersionNumber);
        Assert.Equal(2, afterRollbackCurrent?.Data?.Layers);
    }

    [Fact]
    public async Task SimulatorEndpoint_WithConfiguredApiKey_RequiresValidXSimulatorKeyHeader()
    {
        using var baseFactory = new WcsWebApiFactory();
        using var keyFactory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SimulatorAuth:ApiKey"] = "sim-secret",
                })));

        using var adminClient = await CreateAuthenticatedClientAsync(keyFactory, "admin", "Admin@123");
        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        using var anonClient = keyFactory.CreateClient();

        // 无头返回 401
        var missingKeyResp = await anonClient.GetAsync("/api/v1/layouts/simulator");
        Assert.Equal(HttpStatusCode.Unauthorized, missingKeyResp.StatusCode);
        var missingProblem = await missingKeyResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(missingProblem);
        Assert.Equal(401, missingProblem!.Status);

        // 错误密钥返回 401
        using var wrongReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/layouts/simulator");
        wrongReq.Headers.Add("X-Simulator-Key", "wrong-secret");
        var wrongKeyResp = await anonClient.SendAsync(wrongReq);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKeyResp.StatusCode);

        // 正确密钥返回 200
        using var validReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/layouts/simulator");
        validReq.Headers.Add("X-Simulator-Key", "sim-secret");
        var okResp = await anonClient.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var simExport = await okResp.Content.ReadFromJsonAsync<SimulatorLayoutExportDto>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(simExport);
        Assert.Equal(1, simExport!.Version);
    }

    [Fact]
    public async Task PublishInvalidLayout_Returns400_AndPublishWithActiveContainer_Returns409()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 1. 连通不对称的非法布局 → 400 ProblemDetails
        var invalidDraft = CreateValidDraft(layers: 1);
        var cells = invalidDraft.Cells.ToList();
        var idx = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 2);
        cells[idx] = cells[idx] with { Connectivity = GridDirection.East | GridDirection.South };
        var asymmetricDraft = invalidDraft with { Cells = cells };

        var invalidResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            asymmetricDraft,
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);
        var badProblem = await invalidResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(badProblem);
        Assert.Equal(400, badProblem!.Status);

        // 2. 先发布合法布局，再在库内写入容器，再次发布 → 409 ProblemDetails
        var okResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemRepository>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var item = new Item("SKU-API-01", "API 测试物料");
            await items.AddAsync(item);
            await uow.SaveChangesAsync();

            var loc = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            loc.Occupy();
            await containers.AddAsync(new Container("CTN-API-01", item.Id, 1, loc.Id));
            await uow.SaveChangesAsync();
        }

        var conflictResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft("主仓库-冲突"),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        var conflictProblem = await conflictResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(conflictProblem);
        Assert.Equal(409, conflictProblem!.Status);
    }

    [Fact]
    public async Task Settings_TargetChargeLevelSynchronizesBidirectionallyWithSimulatorExport()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var anonClient = factory.CreateClient();

        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        // 更新全局充电策略 TargetChargeLevel = 85
        var policyUpdateResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 22.0,
                criticalBatteryThreshold = 10.0,
                targetChargeLevel = 85.0,
                allowChargeDuringTask = true,
                chargeTaskPriority = ChargingPriority.High,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, policyUpdateResp.StatusCode);

        var simGetResp = await adminClient.GetAsync("/api/v1/settings/simulation");
        Assert.Equal(HttpStatusCode.OK, simGetResp.StatusCode);
        var simEnvelope = await simGetResp.Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(85.0, simEnvelope?.Data?.TargetChargeLevel);

        var simExportResp = await anonClient.GetAsync("/api/v1/layouts/simulator");
        Assert.Equal(HttpStatusCode.OK, simExportResp.StatusCode);
        var simExport = await simExportResp.Content.ReadFromJsonAsync<SimulatorLayoutExportDto>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(85.0, simExport?.Simulation.TargetChargeLevel);

        // 更新单车充电策略
        var devicePolicyResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policies/SHUTTLE-01",
            new
            {
                lowBatteryThreshold = 25.0,
                criticalBatteryThreshold = 12.0,
                targetChargeLevel = 95.0,
                allowChargeDuringTask = false,
                chargeTaskPriority = ChargingPriority.Normal,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, devicePolicyResp.StatusCode);

        var policiesResp = await adminClient.GetAsync("/api/v1/settings/charging-policies");
        Assert.Equal(HttpStatusCode.OK, policiesResp.StatusCode);
        var policiesEnvelope = await policiesResp.Content.ReadFromJsonAsync<ApiEnvelope<IReadOnlyList<ChargingPolicyPayload>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(policiesEnvelope?.Data);
        Assert.Equal(2, policiesEnvelope!.Data!.Count);
        Assert.Contains(policiesEnvelope.Data, p => p.DeviceId == null && p.TargetChargeLevel == 85.0);
        Assert.Contains(policiesEnvelope.Data, p => p.DeviceId == "SHUTTLE-01" && p.TargetChargeLevel == 95.0);

        // 反向通过仿真参数更新 TargetChargeLevel = 88，验证同步回全局充电策略与模拟器导出
        var simPutResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.5,
                forkSecondsPerOperation = 2.5,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.25,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.6,
                targetChargeLevel = 88.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.02,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 2,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, simPutResp.StatusCode);

        var syncedPoliciesResp = await adminClient.GetAsync("/api/v1/settings/charging-policies");
        var syncedPolicies = await syncedPoliciesResp.Content.ReadFromJsonAsync<ApiEnvelope<IReadOnlyList<ChargingPolicyPayload>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Contains(syncedPolicies!.Data!, p => p.DeviceId == null && p.TargetChargeLevel == 88.0);

        var syncedExport = await (await anonClient.GetAsync("/api/v1/layouts/simulator"))
            .Content.ReadFromJsonAsync<SimulatorLayoutExportDto>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(88.0, syncedExport?.Simulation.TargetChargeLevel);
        Assert.Equal(1.5, syncedExport?.Simulation.TravelSecondsPerCell);
    }

    [Fact]
    public async Task InvalidSettingsAndMissingVersion_Return400And404ProblemDetails_AndWritesAuditLog()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 非法充电策略（紧急电量 > 低电量）返回 400 ProblemDetails
        var badPolicyResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 15.0,
                criticalBatteryThreshold = 25.0,
                targetChargeLevel = 90.0,
                allowChargeDuringTask = false,
                chargeTaskPriority = ChargingPriority.High,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, badPolicyResp.StatusCode);
        var badProblem = await badPolicyResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, badProblem?.Status);

        // 查询/回滚不存在的布局版本返回 404 ProblemDetails
        var missingVerResp = await adminClient.GetAsync("/api/v1/layouts/versions/999");
        Assert.Equal(HttpStatusCode.NotFound, missingVerResp.StatusCode);
        var missingRollbackResp = await adminClient.PostAsync("/api/v1/layouts/rollback/999", content: null);
        Assert.Equal(HttpStatusCode.NotFound, missingRollbackResp.StatusCode);

        // 有效发布后写入操作审计日志（包含操作人 admin）
        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        var logsResp = await adminClient.GetAsync("/api/v1/operation-logs?take=20");
        Assert.Equal(HttpStatusCode.OK, logsResp.StatusCode);
        var logsBody = await logsResp.Content.ReadAsStringAsync();
        Assert.Contains("Layout", logsBody);
        Assert.Contains("admin", logsBody);
    }

    [Fact]
    public async Task Settings_AutoConfirmOutboundPickup_RoundTripsThroughHttpEndpoints()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 1. 默认读取应为 true
        var initialEnvelope = await (await adminClient.GetAsync("/api/v1/settings/simulation"))
            .Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(initialEnvelope?.Data);
        Assert.True(initialEnvelope!.Data!.AutoConfirmOutboundPickup);

        // 2. PUT 关闭 autoConfirmOutboundPickup = false
        var disableResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.0,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 90.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
                autoConfirmOutboundPickup = false,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, disableResp.StatusCode);
        var disabledEnvelope = await disableResp.Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.False(disabledEnvelope!.Data!.AutoConfirmOutboundPickup);

        var getAfterDisable = await (await adminClient.GetAsync("/api/v1/settings/simulation"))
            .Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(WcsWebApiFactory.JsonOptions);
        Assert.False(getAfterDisable!.Data!.AutoConfirmOutboundPickup);

        // 3. 更新充电策略不应误覆盖 autoConfirmOutboundPickup
        var policyResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 20.0,
                criticalBatteryThreshold = 10.0,
                targetChargeLevel = 86.0,
                allowChargeDuringTask = false,
                chargeTaskPriority = ChargingPriority.High,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, policyResp.StatusCode);

        var getAfterPolicy = await (await adminClient.GetAsync("/api/v1/settings/simulation"))
            .Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(86.0, getAfterPolicy!.Data!.TargetChargeLevel);
        Assert.False(getAfterPolicy.Data.AutoConfirmOutboundPickup);

        // 4. PUT 省略 autoConfirmOutboundPickup 时默认回落为 true（与旧请求向后兼容）
        var defaultResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.0,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 86.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, defaultResp.StatusCode);
        var defaultEnvelope = await defaultResp.Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.True(defaultEnvelope!.Data!.AutoConfirmOutboundPickup);
    }

    [Fact]
    public async Task Settings_StandbyDrainAndIdleChargingFields_RoundTripAndExportToSimulatorJson()
    {
        using var factory = new WcsWebApiFactory();
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        using var anonClient = factory.CreateClient();

        var publishResp = await adminClient.PostAsJsonAsync(
            "/api/v1/layouts/publish",
            CreateValidDraft(),
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, publishResp.StatusCode);

        // 1. 更新全局充电策略，含 3 个闲时/可中断新字段
        var policyResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 20.0,
                criticalBatteryThreshold = 10.0,
                targetChargeLevel = 92.0,
                allowChargeDuringTask = true,
                chargeTaskPriority = ChargingPriority.High,
                chargeInterruptibleThreshold = 48.0,
                idleChargeTriggerThreshold = 76.0,
                idleChargeDelayMinutes = 12,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, policyResp.StatusCode);
        var updatedPolicy = (await policyResp.Content.ReadFromJsonAsync<ApiEnvelope<ChargingPolicyPayload>>(
            WcsWebApiFactory.JsonOptions))!.Data!;
        Assert.Equal(48.0, updatedPolicy.ChargeInterruptibleThreshold);
        Assert.Equal(76.0, updatedPolicy.IdleChargeTriggerThreshold);
        Assert.Equal(12, updatedPolicy.IdleChargeDelayMinutes);

        // 2. 更新仿真参数，含 standbyBatteryDrainPerMinute = 1.8，目标电量调整为 88
        var simResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.0,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 88.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
                autoConfirmOutboundPickup = true,
                standbyBatteryDrainPerMinute = 1.8,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, simResp.StatusCode);
        var updatedSim = (await simResp.Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(
            WcsWebApiFactory.JsonOptions))!.Data!;
        Assert.Equal(1.8, updatedSim.StandbyBatteryDrainPerMinute);

        // 全局充电策略应保留 48/76/12 且同步 TargetChargeLevel = 88
        var policiesAfterSim = (await (await adminClient.GetAsync("/api/v1/settings/charging-policies"))
            .Content.ReadFromJsonAsync<ApiEnvelope<IReadOnlyList<ChargingPolicyPayload>>>(WcsWebApiFactory.JsonOptions))!.Data!;
        var globalAfterSim = Assert.Single(policiesAfterSim, p => p.DeviceId == null);
        Assert.Equal(88.0, globalAfterSim.TargetChargeLevel);
        Assert.Equal(48.0, globalAfterSim.ChargeInterruptibleThreshold);
        Assert.Equal(76.0, globalAfterSim.IdleChargeTriggerThreshold);
        Assert.Equal(12, globalAfterSim.IdleChargeDelayMinutes);

        // 3. 再次更新充电策略时，standbyBatteryDrainPerMinute 保持 1.8 不被重置
        var policyResp2 = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/charging-policy",
            new
            {
                lowBatteryThreshold = 20.0,
                criticalBatteryThreshold = 10.0,
                targetChargeLevel = 90.0,
                allowChargeDuringTask = true,
                chargeTaskPriority = ChargingPriority.High,
                chargeInterruptibleThreshold = 48.0,
                idleChargeTriggerThreshold = 76.0,
                idleChargeDelayMinutes = 12,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.OK, policyResp2.StatusCode);

        var simAfterPolicy = (await (await adminClient.GetAsync("/api/v1/settings/simulation"))
            .Content.ReadFromJsonAsync<ApiEnvelope<SimulationSettingPayload>>(WcsWebApiFactory.JsonOptions))!.Data!;
        Assert.Equal(1.8, simAfterPolicy.StandbyBatteryDrainPerMinute);

        // 4. /api/v1/layouts/simulator 裸 JSON 导出包含 standbyBatteryDrainPerMinute
        var exportResp = await anonClient.GetAsync("/api/v1/layouts/simulator");
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        var exportJson = await exportResp.Content.ReadAsStringAsync();
        Assert.Contains("\"standbyBatteryDrainPerMinute\":1.8", exportJson);
        var exportDto = System.Text.Json.JsonSerializer.Deserialize<SimulatorLayoutExportDto>(
            exportJson, WcsWebApiFactory.JsonOptions);
        Assert.Equal(1.8, exportDto!.Simulation.StandbyBatteryDrainPerMinute);

        // 5. TargetChargeLevel < IdleChargeTriggerThreshold (70 < 76) 返回 400 ProblemDetails
        var invalidSimResp = await adminClient.PutAsJsonAsync(
            "/api/v1/settings/simulation",
            new
            {
                travelSecondsPerCell = 1.0,
                forkSecondsPerOperation = 2.0,
                conveyorSecondsPerSegment = 1.5,
                liftSecondsPerLayer = 4.0,
                batteryDrainPerCell = 0.2,
                forkBatteryDrain = 0.5,
                chargeRatePerSecond = 0.5,
                targetChargeLevel = 70.0,
                statusReportIntervalSeconds = 5,
                randomFailureRate = 0.01,
                failOnTaskNumber = 0,
                waitTimeoutSeconds = 60,
                rerouteLimit = 1,
                autoConfirmOutboundPickup = true,
                standbyBatteryDrainPerMinute = 1.8,
            },
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidSimResp.StatusCode);
        var problem = await invalidSimResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, problem?.Status);
    }

    private static async Task<HttpClient> CreateAuthenticatedClientAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        string userName,
        string password)
    {
        var client = factory.CreateClient();
        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName, password });
        loginResp.EnsureSuccessStatusCode();

        using var doc = await System.Text.Json.JsonDocument.ParseAsync(await loginResp.Content.ReadAsStreamAsync());
        var token = doc.RootElement
            .GetProperty("data")
            .GetProperty("token")
            .GetString();

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
