using System.Text.Json;
using System.Text.Json.Serialization;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>仓库布局管理服务：发布、版本查询、回滚与模拟器布局导出。</summary>
public interface ILayoutService
{
    /// <summary>获取当前生效的已发布布局视图；尚未发布过布局时返回 <see langword="null"/>。</summary>
    Task<PublishedLayoutView?> GetCurrentLayoutAsync(CancellationToken ct = default);

    /// <summary>列出默认仓库的全部历史布局版本摘要。</summary>
    Task<IReadOnlyList<LayoutVersionSummary>> ListVersionsAsync(CancellationToken ct = default);

    /// <summary>按版本号查询指定布局快照的详细视图。</summary>
    Task<PublishedLayoutView?> GetVersionAsync(int versionNumber, CancellationToken ct = default);

    /// <summary>校验草稿、生成新布局版本并重建库位/设备/充电桩/缓冲位实例。</summary>
    Task<PublishedLayoutView> PublishAsync(
        LayoutDraft draft,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>将当前生效布局回滚至指定历史版本，并按该版本快照重建库位实例。</summary>
    Task<PublishedLayoutView> RollbackAsync(
        int versionNumber,
        string? operatorName = null,
        CancellationToken ct = default);

    /// <summary>导出当前生效布局与仿真/全局充电参数，供设备模拟器初始化或热加载使用。</summary>
    Task<SimulatorLayoutExportDto?> ExportForSimulatorAsync(CancellationToken ct = default);
}

/// <summary>仓库布局管理服务实现。</summary>
public sealed class LayoutService(
    ILayoutRepository layouts,
    ILocationRepository locations,
    IContainerRepository containers,
    ITransferTaskRepository tasks,
    IChargingPolicyRepository chargingPolicies,
    ISimulationSettingRepository simulationSettings,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : ILayoutService
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = CreateSnapshotJsonOptions();

    private static readonly (GridDirection Flag, string Name)[] DirectionNames =
    [
        (GridDirection.North, nameof(GridDirection.North)),
        (GridDirection.East, nameof(GridDirection.East)),
        (GridDirection.South, nameof(GridDirection.South)),
        (GridDirection.West, nameof(GridDirection.West)),
    ];

    public async Task<PublishedLayoutView?> GetCurrentLayoutAsync(CancellationToken ct = default)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return null;

        var version = await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        return version is null ? null : await LoadPublishedViewAsync(warehouse, version, ct);
    }

    public async Task<IReadOnlyList<LayoutVersionSummary>> ListVersionsAsync(CancellationToken ct = default)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null)
            return [];

        var versions = await layouts.ListVersionsAsync(warehouse.Id, ct);
        return versions
            .Select(v => new LayoutVersionSummary(v.Id, v.VersionNumber, v.PublishedAt))
            .ToList();
    }

    public async Task<PublishedLayoutView?> GetVersionAsync(int versionNumber, CancellationToken ct = default)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null)
            return null;

        var version = await layouts.GetVersionAsync(warehouse.Id, versionNumber, ct);
        return version is null ? null : await LoadPublishedViewAsync(warehouse, version, ct);
    }

    public async Task<PublishedLayoutView> PublishAsync(
        LayoutDraft draft,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        await EnsureWarehouseIdleAsync("发布新布局", ct);

        var validated = WmsLayoutValidator.Validate(draft);
        var normalized = validated.NormalizedDraft;

        PublishedLayoutView? result = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var warehouse = await layouts.GetDefaultWarehouseAsync(innerCt);
            if (warehouse is null)
            {
                warehouse = new Warehouse(normalized.WarehouseName, normalized.Rows, normalized.Columns, normalized.Layers);
                await layouts.AddWarehouseAsync(warehouse, innerCt);
                await unitOfWork.SaveChangesAsync(innerCt);
            }

            var latest = await layouts.GetLatestVersionAsync(warehouse.Id, innerCt);
            var nextVersionNumber = (latest?.VersionNumber ?? 0) + 1;
            var snapshotJson = JsonSerializer.Serialize(normalized, SnapshotJsonOptions);
            var version = new LayoutVersion(warehouse.Id, nextVersionNumber, snapshotJson);
            await layouts.AddVersionAsync(version, innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);

            var gridCells = validated.Cells
                .Select(c => new GridCell(version.Id, c.Layer, c.Row, c.Column, c.Kind, c.Connectivity))
                .ToList();
            var devices = validated.Devices
                .Select(d => new DeviceInstance(
                    version.Id, d.DeviceId, d.Kind, d.Port, d.Row, d.Column, d.Layer, d.InitialBattery))
                .ToList();
            var stations = validated.ChargingStations
                .Select(s => new ChargingStation(version.Id, s.Code, s.Layer, s.Row, s.Column))
                .ToList();
            var buffers = validated.Buffers
                .Select(b => new BufferPosition(version.Id, b.Code, b.Layer, b.Row, b.Column, b.Capacity))
                .ToList();

            await layouts.AddGridCellsAsync(gridCells, innerCt);
            await layouts.AddDeviceInstancesAsync(devices, innerCt);
            await layouts.AddChargingStationsAsync(stations, innerCt);
            if (buffers.Count > 0)
                await layouts.AddBufferPositionsAsync(buffers, innerCt);

            var locationCount = await RebuildLocationsAsync(gridCells, innerCt);
            // 在 RebuildLocationsAsync 的 RemoveAllAsync + SaveChangesAsync 之后再更新 Warehouse，避免提前篡改仓库维度与版本号
            warehouse.UpdateDimensions(normalized.WarehouseName, normalized.Rows, normalized.Columns, normalized.Layers);
            warehouse.SetCurrentVersion(version.VersionNumber);

            await operationLogs.AddAsync(
                new OperationLog(
                    "Layout",
                    $"发布仓库布局版本 v{version.VersionNumber}（{warehouse.Rows}×{warehouse.Columns}×{warehouse.Layers}，库位 {locationCount} 个）",
                    operatorName),
                innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);

            // 必须先保存版本与缓冲位以获取持久化后的真实 BufferPosition.Id，再映射返回给前端
            result = new PublishedLayoutView(
                warehouse.Id,
                warehouse.Name,
                warehouse.Rows,
                warehouse.Columns,
                warehouse.Layers,
                version.VersionNumber,
                version.PublishedAt,
                validated.Cells,
                validated.Devices,
                validated.ChargingStations,
                buffers.Select(b => new LayoutBufferDraft(b.Code, b.Layer, b.Row, b.Column, b.Capacity, b.Id)).ToList());
        }, ct);

        return result!;
    }

    public async Task<PublishedLayoutView> RollbackAsync(
        int versionNumber,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        await EnsureWarehouseIdleAsync("回滚布局", ct);

        PublishedLayoutView? result = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var warehouse = await layouts.GetDefaultWarehouseAsync(innerCt);
            var version = warehouse is null
                ? null
                : await layouts.GetVersionAsync(warehouse.Id, versionNumber, innerCt);
            if (warehouse is null || version is null)
                throw new KeyNotFoundException($"布局版本 v{versionNumber} 不存在");

            var gridCells = await layouts.ListGridCellsAsync(version.Id, innerCt);
            var devices = await layouts.ListDeviceInstancesAsync(version.Id, innerCt);
            var stations = await layouts.ListChargingStationsAsync(version.Id, innerCt);
            var buffers = await layouts.ListBufferPositionsAsync(version.Id, innerCt);

            var locationCount = await RebuildLocationsAsync(gridCells, innerCt);
            var (rows, columns, layers) = ResolveDimensions(warehouse, gridCells);
            // 在 RebuildLocationsAsync 之后再更新 Warehouse 维度与当前版本号
            warehouse.UpdateDimensions(warehouse.Name, rows, columns, layers);
            warehouse.SetCurrentVersion(version.VersionNumber);

            await operationLogs.AddAsync(
                new OperationLog(
                    "Layout",
                    $"回滚仓库布局至版本 v{version.VersionNumber}（{rows}×{columns}×{layers}，库位 {locationCount} 个）",
                    operatorName),
                innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);

            result = BuildPublishedView(warehouse, version, gridCells, devices, stations, buffers);
        }, ct);

        return result!;
    }

    public async Task<SimulatorLayoutExportDto?> ExportForSimulatorAsync(CancellationToken ct = default)
    {
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return null;

        var version = await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (version is null)
            return null;

        var gridCells = await layouts.ListGridCellsAsync(version.Id, ct);
        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        var stations = await layouts.ListChargingStationsAsync(version.Id, ct);

        var simSetting = await simulationSettings.GetAsync(ct) ?? new SimulationSetting();
        var globalPolicy = await chargingPolicies.GetGlobalAsync(ct) ?? new ChargingPolicy();

        var simulatorCells = gridCells
            .Select(c => new SimulatorGridCellDto(
                c.Layer,
                c.Row,
                c.Column,
                c.Kind.ToString(),
                SplitConnectivity(c.Connectivity)))
            .ToList();

        var simulatorDevices = devices
            .Select(d => new SimulatorDeviceDto(
                d.DeviceId,
                d.Kind.ToString(),
                d.Port,
                d.Row,
                d.Column,
                d.Layer,
                d.InitialBattery ?? 100))
            .ToList();

        var simulatorStations = stations
            .Select(s => new SimulatorChargingStationDto(s.Layer, s.Column, s.Row))
            .ToList();

        // 目标电量始终以全局 ChargingPolicy 为唯一事实来源
        var simulation = new SimulatorSimulationDto(
            simSetting.TravelSecondsPerCell,
            simSetting.ForkSecondsPerOperation,
            simSetting.ConveyorSecondsPerSegment,
            simSetting.LiftSecondsPerLayer,
            simSetting.BatteryDrainPerCell,
            simSetting.ForkBatteryDrain,
            simSetting.ChargeRatePerSecond,
            globalPolicy.TargetChargeLevel,
            simSetting.StatusReportIntervalSeconds,
            new SimulatorFaultInjectionDto(
                simSetting.RandomFailureRate,
                simSetting.FailOnTaskNumber),
            simSetting.StandbyBatteryDrainPerMinute);

        return new SimulatorLayoutExportDto(
            version.VersionNumber,
            new SimulatorWarehouseDto(warehouse.Rows, warehouse.Columns, warehouse.Layers),
            new SimulatorGridDto(
                nameof(GridCellKind.Location),
                [nameof(GridDirection.East), nameof(GridDirection.West)],
                simulatorCells),
            simulatorDevices,
            simulatorStations,
            simulation);
    }

    private async Task EnsureWarehouseIdleAsync(string action, CancellationToken ct)
    {
        // 发布/回滚会重建 Locations 表并重置自增主键，存在在库/暂存容器或活跃任务时禁止操作以免外键失配
        if (await containers.AnyActiveAsync(ct) || await tasks.AnyActiveAsync(ct))
            throw new InvalidOperationException($"存在在库/暂存容器或未完成任务，禁止{action}");
    }

    private async Task<int> RebuildLocationsAsync(IReadOnlyList<GridCell> gridCells, CancellationToken ct)
    {
        // 先清空并 SaveChanges 提交删除，避免同编码（Code）新库位插入时触发唯一索引冲突
        await locations.RemoveAllAsync(ct);
        await unitOfWork.SaveChangesAsync(ct);

        var newLocations = gridCells
            .Where(c => c.Kind == GridCellKind.Location)
            .Select(c => new Location(LocationCode.Format(c.Row, c.Column, c.Layer), c.Row, c.Column, c.Layer))
            .ToList();

        if (newLocations.Count > 0)
            await locations.AddRangeAsync(newLocations, ct);

        return newLocations.Count;
    }

    private async Task<PublishedLayoutView> LoadPublishedViewAsync(
        Warehouse warehouse,
        LayoutVersion version,
        CancellationToken ct)
    {
        var gridCells = await layouts.ListGridCellsAsync(version.Id, ct);
        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        var stations = await layouts.ListChargingStationsAsync(version.Id, ct);
        var buffers = await layouts.ListBufferPositionsAsync(version.Id, ct);

        return BuildPublishedView(warehouse, version, gridCells, devices, stations, buffers);
    }

    private static PublishedLayoutView BuildPublishedView(
        Warehouse warehouse,
        LayoutVersion version,
        IReadOnlyList<GridCell> gridCells,
        IReadOnlyList<DeviceInstance> devices,
        IReadOnlyList<ChargingStation> stations,
        IReadOnlyList<BufferPosition> buffers)
    {
        var (rows, columns, layers) = ResolveDimensions(warehouse, gridCells);
        return new PublishedLayoutView(
            warehouse.Id,
            warehouse.Name,
            rows,
            columns,
            layers,
            version.VersionNumber,
            version.PublishedAt,
            gridCells.Select(c => new LayoutCellDraft(c.Layer, c.Row, c.Column, c.Kind, c.Connectivity)).ToList(),
            devices.Select(d => new LayoutDeviceDraft(d.DeviceId, d.Kind, d.Port, d.Row, d.Column, d.Layer, d.InitialBattery)).ToList(),
            stations.Select(s => new LayoutChargingStationDraft(s.Code, s.Layer, s.Row, s.Column)).ToList(),
            buffers.Select(b => new LayoutBufferDraft(b.Code, b.Layer, b.Row, b.Column, b.Capacity, b.Id)).ToList());
    }

    private static (int Rows, int Columns, int Layers) ResolveDimensions(
        Warehouse warehouse,
        IReadOnlyList<GridCell> gridCells) =>
        gridCells.Count > 0
            ? (gridCells.Max(c => c.Row), gridCells.Max(c => c.Column), gridCells.Max(c => c.Layer))
            : (warehouse.Rows, warehouse.Columns, warehouse.Layers);

    private static IReadOnlyList<string> SplitConnectivity(GridDirection connectivity) =>
        DirectionNames
            .Where(item => connectivity.HasFlag(item.Flag))
            .Select(item => item.Name)
            .ToList();

    private static JsonSerializerOptions CreateSnapshotJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
