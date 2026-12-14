using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;

namespace WcsDemo.Wms.Tests;

/// <summary>仓库布局发布、版本回滚、校验器与充电/仿真参数服务测试。</summary>
public sealed class LayoutAndSettingsServiceTests
{
    private static LayoutService CreateLayoutService(InMemoryWmsTestContext ctx) =>
        new(
            ctx.Layouts,
            ctx.Locations,
            ctx.Containers,
            ctx.Tasks,
            ctx.ChargingPolicies,
            ctx.SimulationSettings,
            ctx.OperationLogs,
            ctx.UnitOfWork);

    private static SettingsService CreateSettingsService(InMemoryWmsTestContext ctx) =>
        new(
            ctx.ChargingPolicies,
            ctx.SimulationSettings,
            ctx.OperationLogs,
            ctx.UnitOfWork);

    /// <summary>构造 3×4×2 标准合法布局草稿（未显式传入充电桩与缓冲位以验证自动提取）。</summary>
    private static LayoutDraft CreateValidDraft(
        string warehouseName = "主仓库",
        int layers = 2,
        bool includeRow3Buffers = true)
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
            cells.Add(new LayoutCellDraft(layer, 3, 3, includeRow3Buffers ? GridCellKind.Buffer : GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, includeRow3Buffers ? GridCellKind.Buffer : GridCellKind.Aisle, GridDirection.North | GridDirection.West));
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
    public async Task PublishAsync_ValidLayout_GeneratesVersionLocationsAndOperationLog()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);
        var draft = CreateValidDraft();

        var published = await svc.PublishAsync(draft, "admin");

        Assert.Equal(1, published.CurrentVersionNumber);
        Assert.Equal("主仓库", published.WarehouseName);
        Assert.Equal(3, published.Rows);
        Assert.Equal(4, published.Columns);
        Assert.Equal(2, published.Layers);
        Assert.Equal(24, published.Cells.Count);
        Assert.Equal(4, published.Devices.Count);
        Assert.Equal(2, published.ChargingStations.Count);
        Assert.Contains(published.ChargingStations, s => s.Code == "CHG-L1-R1-C3" && s.Row == 1 && s.Column == 3);
        Assert.Contains(published.ChargingStations, s => s.Code == "CHG-L2-R1-C3" && s.Row == 1 && s.Column == 3);
        Assert.Equal(4, published.Buffers.Count);
        Assert.Contains(published.Buffers, b => b.Code == "BUF-L1-R3-C3" && b.Capacity == 1);

        var warehouse = await ctx.Layouts.GetDefaultWarehouseAsync();
        Assert.NotNull(warehouse);
        Assert.Equal(1, warehouse.CurrentVersionNumber);

        var locs = await ctx.Locations.ListAllAsync();
        Assert.Equal(8, locs.Count);
        Assert.Contains(locs, l => l.Code == "R2-C01-L01");
        Assert.Contains(locs, l => l.Code == "R2-C04-L02");

        var logs = await ctx.OperationLogs.ListRecentAsync(10);
        Assert.Contains(logs, l => l.Category == "Layout" && l.UserName == "admin");
    }

    [Fact]
    public async Task PublishAsync_WithActiveContainer_ThrowsInvalidOperationException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);
        await svc.PublishAsync(CreateValidDraft(), "admin");

        var item = new Item("SKU-1", "测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        loc.Occupy();
        await ctx.Containers.AddAsync(new Container("CTN-01", item.Id, 1, loc.Id));
        await ctx.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.PublishAsync(CreateValidDraft(), "admin"));
    }

    [Fact]
    public async Task PublishOrRollback_WithActiveTask_ThrowsInvalidOperationException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);
        await svc.PublishAsync(CreateValidDraft(), "admin");
        await svc.PublishAsync(CreateValidDraft("主仓库-V2"), "admin");

        await ctx.Tasks.AddAsync(new TransferTask(
            "TASK-001",
            TransferTaskType.Inbound,
            priority: 1,
            sourceCode: "CONVEYOR-01",
            targetCode: "R2-C01-L01"));
        await ctx.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.PublishAsync(CreateValidDraft("主仓库-V3"), "admin"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.RollbackAsync(1, "admin"));
    }

    [Fact]
    public void Validate_AsymmetricConnectivity_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);
        var cells = draft.Cells.ToList();
        var idx = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 2);
        // 去掉 (1,2) 向西连通，但 (1,1) 仍向东连通 → 不对称
        cells[idx] = cells[idx] with { Connectivity = GridDirection.East | GridDirection.South };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("不对称", ex.Message);
    }

    [Fact]
    public void Validate_MissingChargingStation_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);
        var cells = draft.Cells.ToList();
        var idx = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 3);
        cells[idx] = cells[idx] with { Kind = GridCellKind.Aisle };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("充电桩", ex.Message);
    }

    [Fact]
    public void Validate_SpecialCellWithNoConnectivity_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);
        var cells = draft.Cells.ToList();
        // 将 (3,3) Buffer 改为 None，同时断开邻接格指向 (3,3) 的方向以保持对称
        var idx33 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 3);
        cells[idx33] = cells[idx33] with { Connectivity = GridDirection.None };
        var idx23 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 3);
        cells[idx23] = cells[idx23] with { Connectivity = cells[idx23].Connectivity & ~GridDirection.South };
        var idx32 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 2);
        cells[idx32] = cells[idx32] with { Connectivity = cells[idx32].Connectivity & ~GridDirection.East };
        var idx34 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 4);
        cells[idx34] = cells[idx34] with { Connectivity = cells[idx34].Connectivity & ~GridDirection.West };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("特殊格", ex.Message);
    }

    [Fact]
    public void Validate_LiftHoistAccessMismatch_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 2);
        // 少配一台 LIFT-02，导致 (1,4) HoistAccess 没有对应 Lift
        var devices = draft.Devices.Where(d => d.DeviceId != "LIFT-02").ToList();

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = devices }));
        Assert.Contains("提升机", ex.Message);
    }

    [Fact]
    public void Validate_UnreachableLocation_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);
        var cells = draft.Cells.ToList();
        // 双向断开 (2,4) 与周围所有格的连通性，使其孤立
        var idx24 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 4);
        cells[idx24] = cells[idx24] with { Connectivity = GridDirection.None };
        var idx14 = cells.FindIndex(c => c.Layer == 1 && c.Row == 1 && c.Column == 4);
        cells[idx14] = cells[idx14] with { Connectivity = GridDirection.West };
        var idx23 = cells.FindIndex(c => c.Layer == 1 && c.Row == 2 && c.Column == 3);
        cells[idx23] = cells[idx23] with { Connectivity = GridDirection.North | GridDirection.South | GridDirection.West };
        var idx34 = cells.FindIndex(c => c.Layer == 1 && c.Row == 3 && c.Column == 4);
        cells[idx34] = cells[idx34] with { Connectivity = GridDirection.West };

        var ex = Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Cells = cells }));
        Assert.Contains("不可达", ex.Message);
    }

    [Fact]
    public void Validate_DuplicateDeviceIdOrPort_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);
        var dupPortDevices = new List<LayoutDeviceDraft>(draft.Devices)
        {
            new("SHUTTLE-02", DeviceKind.Shuttle, 5101, 1, 3, 1, 90),
        };

        Assert.Throws<DomainException>(() =>
            WmsLayoutValidator.Validate(draft with { Devices = dupPortDevices }));
    }

    [Fact]
    public async Task RollbackAsync_RestoresCurrentVersionAndLocations_WhileLatestRemainsHighest()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);

        // 版本 1：2 层，共 8 个库位
        await svc.PublishAsync(CreateValidDraft("仓库V1", layers: 2), "admin");

        // 版本 2：1 层，共 4 个库位
        await svc.PublishAsync(CreateValidDraft("仓库V2", layers: 1), "admin");
        Assert.Equal(4, (await ctx.Locations.ListAllAsync()).Count);

        // 回滚到版本 1
        var rolledBack = await svc.RollbackAsync(1, "ops");

        Assert.Equal(1, rolledBack.CurrentVersionNumber);
        Assert.Equal(2, rolledBack.Layers);

        var warehouse = (await ctx.Layouts.GetDefaultWarehouseAsync())!;
        Assert.Equal(1, warehouse.CurrentVersionNumber);
        Assert.Equal(2, warehouse.Layers);

        var current = await ctx.Layouts.GetCurrentVersionAsync(warehouse.Id);
        var latest = await ctx.Layouts.GetLatestVersionAsync(warehouse.Id);
        Assert.NotNull(current);
        Assert.NotNull(latest);
        Assert.Equal(1, current.VersionNumber);
        Assert.Equal(2, latest.VersionNumber);

        var rebuiltLocations = await ctx.Locations.ListAllAsync();
        Assert.Equal(8, rebuiltLocations.Count);
        Assert.Contains(rebuiltLocations, l => l.Code == "R2-C04-L02");

        var logs = await ctx.OperationLogs.ListRecentAsync(10);
        Assert.Contains(logs, l => l.Category == "Layout" && l.UserName == "ops" && l.Message.Contains("回滚"));
    }

    [Fact]
    public async Task RollbackAsync_NonExistentVersion_ThrowsKeyNotFoundException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);
        await svc.PublishAsync(CreateValidDraft(), "admin");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.RollbackAsync(99, "admin"));
    }

    [Fact]
    public async Task SettingsService_TargetChargeLevelBidirectionalSync_AndExportUsesGlobalPolicy()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var layoutSvc = CreateLayoutService(ctx);
        var settingsSvc = CreateSettingsService(ctx);

        await layoutSvc.PublishAsync(CreateValidDraft(layers: 1), "admin");

        // 1. 修改全局 ChargingPolicy.TargetChargeLevel = 88 → SimulationSetting 同步为 88
        var updatedPolicy = await settingsSvc.UpdateGlobalChargingPolicyAsync(
            new ChargingPolicyUpdate(
                LowBatteryThreshold: 25,
                CriticalBatteryThreshold: 12,
                TargetChargeLevel: 88,
                AllowChargeDuringTask: true,
                ChargeTaskPriority: ChargingPriority.Normal),
            "admin");

        Assert.Equal(88, updatedPolicy.TargetChargeLevel);
        var simAfterPolicy = await settingsSvc.GetSimulationSettingAsync();
        Assert.Equal(88, simAfterPolicy.TargetChargeLevel);

        var exported = await layoutSvc.ExportForSimulatorAsync();
        Assert.NotNull(exported);
        Assert.Equal(1, exported.Version);
        Assert.Equal(88, exported.Simulation.TargetChargeLevel);
        Assert.Equal(12, exported.Grid.Cells.Count);
        Assert.Contains(exported.Devices, d => d.DeviceId == "SHUTTLE-01" && d.DeviceType == "Shuttle" && d.InitialBattery == 85);
        Assert.Contains(exported.Devices, d => d.DeviceId == "LIFT-01" && d.DeviceType == "Lift");
        Assert.Contains(exported.ChargingStations, s => s.Layer == 1 && s.Column == 3 && s.Row == 1);

        // 2. 反向修改 SimulationSetting.TargetChargeLevel = 82 → 全局 ChargingPolicy 同步为 82
        var updatedSim = await settingsSvc.UpdateSimulationSettingAsync(
            new SimulationSettingUpdate(
                TravelSecondsPerCell: 1.2,
                ForkSecondsPerOperation: 2.0,
                ConveyorSecondsPerSegment: 1.5,
                LiftSecondsPerLayer: 4.0,
                BatteryDrainPerCell: 0.25,
                ForkBatteryDrain: 0.5,
                ChargeRatePerSecond: 0.8,
                TargetChargeLevel: 82,
                StatusReportIntervalSeconds: 3,
                RandomFailureRate: 0.02,
                FailOnTaskNumber: 0,
                WaitTimeoutSeconds: 45,
                RerouteLimit: 2),
            "admin");

        Assert.Equal(82, updatedSim.TargetChargeLevel);
        var policyAfterSim = await settingsSvc.GetGlobalChargingPolicyAsync();
        Assert.Equal(82, policyAfterSim.TargetChargeLevel);

        var exported2 = await layoutSvc.ExportForSimulatorAsync();
        Assert.NotNull(exported2);
        Assert.Equal(82, exported2.Simulation.TargetChargeLevel);
        Assert.Equal(1.2, exported2.Simulation.TravelSecondsPerCell);
        Assert.Equal(0.02, exported2.Simulation.FaultInjection.RandomFailureRate);

        // 3. 单车覆写策略不影响全局 SimulationSetting
        var devicePolicy = await settingsSvc.UpsertDeviceChargingPolicyAsync(
            "SHUTTLE-01",
            new ChargingPolicyUpdate(30, 15, 95, false, ChargingPriority.High),
            "admin");
        Assert.Equal("SHUTTLE-01", devicePolicy.DeviceId);
        Assert.Equal(95, devicePolicy.TargetChargeLevel);
        Assert.Equal(82, (await settingsSvc.GetSimulationSettingAsync()).TargetChargeLevel);

        // 4. SimulationSetting 目标电量低于全局 LowBatteryThreshold (25) 时抛 DomainException
        await Assert.ThrowsAsync<DomainException>(() =>
            settingsSvc.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 20, 5, 0.01, 0, 60, 1),
                "admin"));
    }

    [Fact]
    public void Validate_BufferOnLocationCell_OrMissingCell_ThrowsDomainException()
    {
        var draft = CreateValidDraft(layers: 1);

        // 缓冲位落在 Location 格 (2,1) 上应拒绝
        var badBufferDraft = draft with
        {
            Buffers =
            [
                new LayoutBufferDraft("BUF-1", 1, 2, 1, 1),
                new LayoutBufferDraft("BUF-2", 1, 3, 4, 1),
            ],
        };
        var bufferEx = Assert.Throws<DomainException>(() => WmsLayoutValidator.Validate(badBufferDraft));
        Assert.Contains("Location", bufferEx.Message);

        // 缺失一个网格单元应拒绝
        var missingCellDraft = draft with
        {
            Cells = draft.Cells.Take(draft.Cells.Count - 1).ToList(),
        };
        var cellEx = Assert.Throws<DomainException>(() => WmsLayoutValidator.Validate(missingCellDraft));
        Assert.Contains("完整覆盖", cellEx.Message);
    }

    [Fact]
    public async Task QueryAndExport_BeforePublishReturnsNull_AndListsPublishedVersions()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var svc = CreateLayoutService(ctx);

        Assert.Null(await svc.GetCurrentLayoutAsync());
        Assert.Null(await svc.ExportForSimulatorAsync());
        Assert.Empty(await svc.ListVersionsAsync());

        await svc.PublishAsync(CreateValidDraft("仓库A", layers: 1), "admin");
        await svc.PublishAsync(CreateValidDraft("仓库B", layers: 2), "admin");

        var versions = await svc.ListVersionsAsync();
        Assert.Equal(2, versions.Count);
        Assert.Equal(2, versions[0].VersionNumber);
        Assert.Equal(1, versions[1].VersionNumber);

        var v1 = await svc.GetVersionAsync(1);
        Assert.NotNull(v1);
        Assert.Equal(1, v1.Layers);
        Assert.Equal(1, v1.CurrentVersionNumber);
    }

    [Fact]
    public async Task SettingsService_AutoConfirmOutboundPickup_DefaultsTrue_PersistsFalse_AndSurvivesChargingPolicySync()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var settingsSvc = CreateSettingsService(ctx);

        // 默认值应为 true
        var initial = await settingsSvc.GetSimulationSettingAsync();
        Assert.True(initial.AutoConfirmOutboundPickup);

        // 更新为 false 并持久化
        var disabled = await settingsSvc.UpdateSimulationSettingAsync(
            new SimulationSettingUpdate(
                TravelSecondsPerCell: 1.0,
                ForkSecondsPerOperation: 2.0,
                ConveyorSecondsPerSegment: 1.5,
                LiftSecondsPerLayer: 4.0,
                BatteryDrainPerCell: 0.2,
                ForkBatteryDrain: 0.5,
                ChargeRatePerSecond: 0.5,
                TargetChargeLevel: 90,
                StatusReportIntervalSeconds: 5,
                RandomFailureRate: 0.01,
                FailOnTaskNumber: 0,
                WaitTimeoutSeconds: 60,
                RerouteLimit: 1,
                AutoConfirmOutboundPickup: false),
            "admin");
        Assert.False(disabled.AutoConfirmOutboundPickup);
        Assert.False((await settingsSvc.GetSimulationSettingAsync()).AutoConfirmOutboundPickup);

        // 更新全局充电策略时，不得把 AutoConfirmOutboundPickup 误重置回 true
        await settingsSvc.UpdateGlobalChargingPolicyAsync(
            new ChargingPolicyUpdate(22, 10, 88, true, ChargingPriority.Normal),
            "admin");
        var afterPolicySync = await settingsSvc.GetSimulationSettingAsync();
        Assert.Equal(88, afterPolicySync.TargetChargeLevel);
        Assert.False(afterPolicySync.AutoConfirmOutboundPickup);

        // 重新打开为 true
        var reenabled = await settingsSvc.UpdateSimulationSettingAsync(
            new SimulationSettingUpdate(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 88, 5, 0.01, 0, 60, 1, AutoConfirmOutboundPickup: true),
            "admin");
        Assert.True(reenabled.AutoConfirmOutboundPickup);
    }

    [Fact]
    public async Task SettingsService_StandbyBatteryDrainPerMinute_PersistsSurvivesChargingPolicySyncAndExportsToSimulator()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var layoutSvc = CreateLayoutService(ctx);
        var settingsSvc = CreateSettingsService(ctx);

        await layoutSvc.PublishAsync(CreateValidDraft(layers: 1), "admin");

        var initial = await settingsSvc.GetSimulationSettingAsync();
        Assert.Equal(1.0, initial.StandbyBatteryDrainPerMinute);

        var updated = await settingsSvc.UpdateSimulationSettingAsync(
            new SimulationSettingUpdate(
                1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 90, 5, 0.01, 0, 60, 1,
                AutoConfirmOutboundPickup: true,
                StandbyBatteryDrainPerMinute: 2.5),
            "admin");
        Assert.Equal(2.5, updated.StandbyBatteryDrainPerMinute);

        // 修改全局充电策略同步仿真参数时，不得将 StandbyBatteryDrainPerMinute 重置为默认值
        await settingsSvc.UpdateGlobalChargingPolicyAsync(
            new ChargingPolicyUpdate(22, 10, 88, false, ChargingPriority.High),
            "admin");
        var afterSync = await settingsSvc.GetSimulationSettingAsync();
        Assert.Equal(88, afterSync.TargetChargeLevel);
        Assert.Equal(2.5, afterSync.StandbyBatteryDrainPerMinute);

        var exported = await layoutSvc.ExportForSimulatorAsync();
        Assert.NotNull(exported);
        Assert.Equal(2.5, exported!.Simulation.StandbyBatteryDrainPerMinute);

        // 负待机耗电速率应抛出 DomainException
        await Assert.ThrowsAsync<DomainException>(() =>
            settingsSvc.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(
                    1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 88, 5, 0.01, 0, 60, 1,
                    AutoConfirmOutboundPickup: true,
                    StandbyBatteryDrainPerMinute: -0.5),
                "admin"));
    }

    [Fact]
    public async Task SettingsService_IdleChargingThresholds_PersistSurviveSimSyncAndValidateAgainstTargetChargeLevel()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var settingsSvc = CreateSettingsService(ctx);

        // 1. 持久化全局策略的 3 个新增字段
        var updatedGlobal = await settingsSvc.UpdateGlobalChargingPolicyAsync(
            new ChargingPolicyUpdate(
                LowBatteryThreshold: 22,
                CriticalBatteryThreshold: 12,
                TargetChargeLevel: 92,
                AllowChargeDuringTask: true,
                ChargeTaskPriority: ChargingPriority.Normal,
                ChargeInterruptibleThreshold: 45,
                IdleChargeTriggerThreshold: 75,
                IdleChargeDelayMinutes: 15),
            "admin");
        Assert.Equal(45, updatedGlobal.ChargeInterruptibleThreshold);
        Assert.Equal(75, updatedGlobal.IdleChargeTriggerThreshold);
        Assert.Equal(15, updatedGlobal.IdleChargeDelayMinutes);

        // 2. 单车覆写同样持久化新增字段
        var devicePolicy = await settingsSvc.UpsertDeviceChargingPolicyAsync(
            "SHUTTLE-01",
            new ChargingPolicyUpdate(25, 10, 95, false, ChargingPriority.High, 55, 80, 5),
            "admin");
        Assert.Equal(55, devicePolicy.ChargeInterruptibleThreshold);
        Assert.Equal(80, devicePolicy.IdleChargeTriggerThreshold);
        Assert.Equal(5, devicePolicy.IdleChargeDelayMinutes);

        // 3. 更新仿真参数 TargetChargeLevel=85 → 保留全局策略 3 个新增字段
        await settingsSvc.UpdateSimulationSettingAsync(
            new SimulationSettingUpdate(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 85, 5, 0.01, 0, 60, 1),
            "admin");
        var globalAfterSim = await settingsSvc.GetGlobalChargingPolicyAsync();
        Assert.Equal(85, globalAfterSim.TargetChargeLevel);
        Assert.Equal(45, globalAfterSim.ChargeInterruptibleThreshold);
        Assert.Equal(75, globalAfterSim.IdleChargeTriggerThreshold);
        Assert.Equal(15, globalAfterSim.IdleChargeDelayMinutes);

        // 4. SimulationSetting.TargetChargeLevel < IdleChargeTriggerThreshold (70 < 75) → 抛 DomainException
        await Assert.ThrowsAsync<DomainException>(() =>
            settingsSvc.UpdateSimulationSettingAsync(
                new SimulationSettingUpdate(1.0, 2.0, 1.5, 4.0, 0.2, 0.5, 0.5, 70, 5, 0.01, 0, 60, 1),
                "admin"));
        Assert.Equal(85, (await settingsSvc.GetGlobalChargingPolicyAsync()).TargetChargeLevel);
    }

    [Fact]
    public async Task PublishGetAndRollback_ReturnPersistedBufferIds()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var service = CreateLayoutService(ctx);

        var draft = CreateValidDraft(layers: 1) with
        {
            Buffers =
            [
                new LayoutBufferDraft("BUF-1", 1, 3, 3, 1),
                new LayoutBufferDraft("BUF-2", 1, 3, 4, 1),
            ],
        };

        var published = await service.PublishAsync(draft, "admin");
        var current = await service.GetCurrentLayoutAsync();
        var version1 = await service.GetVersionAsync(1);
        var rolledBack = await service.RollbackAsync(1, "admin");

        Assert.NotNull(current);
        Assert.NotNull(version1);
        foreach (var view in new[] { published, current!, version1!, rolledBack })
        {
            Assert.Equal(2, view.Buffers.Count);
            Assert.All(view.Buffers, b => Assert.True(b.Id is > 0));
            Assert.Equal(2, view.Buffers.Select(b => b.Id!.Value).Distinct().Count());
        }

        var dbBuffers = await ctx.Layouts.ListBufferPositionsAsync(
            (await ctx.Layouts.GetCurrentVersionAsync(published.WarehouseId))!.Id);
        var expectedByCode = dbBuffers.ToDictionary(b => b.Code, b => b.Id);
        Assert.Equal(expectedByCode["BUF-1"], current!.Buffers.Single(b => b.Code == "BUF-1").Id);
        Assert.Equal(expectedByCode["BUF-2"], current.Buffers.Single(b => b.Code == "BUF-2").Id);
    }
}
