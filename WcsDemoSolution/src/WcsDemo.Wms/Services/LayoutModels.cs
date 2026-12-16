using WcsDemo.Domain.Layout;

namespace WcsDemo.Wms.Services;

/// <summary>布局网格单元草稿。</summary>
public sealed record LayoutCellDraft(
    int Layer,
    int Row,
    int Column,
    GridCellKind Kind,
    GridDirection Connectivity);

/// <summary>布局设备实例草稿。</summary>
/// <param name="DeviceId">设备唯一编号。</param>
/// <param name="Kind">设备类型。</param>
/// <param name="Port">模拟器监听 TCP 端口号。</param>
/// <param name="Row">初始排坐标（1 基）。</param>
/// <param name="Column">初始列坐标（1 基）。</param>
/// <param name="Layer">初始层坐标（1 基）。</param>
/// <param name="InitialBattery">初始电量（%）；穿梭车未指定时校验阶段默认归一化为 100。</param>
public sealed record LayoutDeviceDraft(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    int Row,
    int Column,
    int Layer,
    double? InitialBattery);

/// <summary>布局充电桩草稿。</summary>
public sealed record LayoutChargingStationDraft(
    string Code,
    int Layer,
    int Row,
    int Column);

/// <summary>布局缓冲位草稿（发布草稿时 <paramref name="Id"/> 为空，已发布视图会填充持久化主键 <c>BufferPosition.Id</c>）。</summary>
public sealed record LayoutBufferDraft(
    string Code,
    int Layer,
    int Row,
    int Column,
    int Capacity,
    long? Id = null);

/// <summary>布局发布草稿。</summary>
public sealed record LayoutDraft(
    string WarehouseName,
    int Rows,
    int Columns,
    int Layers,
    IReadOnlyList<LayoutCellDraft> Cells,
    IReadOnlyList<LayoutDeviceDraft> Devices,
    IReadOnlyList<LayoutChargingStationDraft>? ChargingStations = null,
    IReadOnlyList<LayoutBufferDraft>? Buffers = null);

/// <summary>布局版本摘要。</summary>
public sealed record LayoutVersionSummary(
    long Id,
    int VersionNumber,
    DateTime PublishedAt);

/// <summary>已发布布局视图。</summary>
public sealed record PublishedLayoutView(
    long WarehouseId,
    string WarehouseName,
    int Rows,
    int Columns,
    int Layers,
    int CurrentVersionNumber,
    DateTime PublishedAt,
    IReadOnlyList<LayoutCellDraft> Cells,
    IReadOnlyList<LayoutDeviceDraft> Devices,
    IReadOnlyList<LayoutChargingStationDraft> ChargingStations,
    IReadOnlyList<LayoutBufferDraft> Buffers);

/// <summary>导出至模拟器的仓库尺寸。</summary>
public sealed record SimulatorWarehouseDto(int Rows, int Columns, int Layers);

/// <summary>导出至模拟器的网格单元配置。</summary>
public sealed record SimulatorGridCellDto(
    int Layer,
    int Row,
    int Column,
    string Type,
    IReadOnlyList<string> Connectivity);

/// <summary>导出至模拟器的网格整体配置。</summary>
public sealed record SimulatorGridDto(
    string DefaultType,
    IReadOnlyList<string> DefaultConnectivity,
    IReadOnlyList<SimulatorGridCellDto> Cells);

/// <summary>导出至模拟器的设备配置。</summary>
public sealed record SimulatorDeviceDto(
    string DeviceId,
    string DeviceType,
    int Port,
    int Row,
    int Column,
    int Layer,
    double InitialBattery);

/// <summary>导出至模拟器的充电桩坐标（注意字段顺序为 Layer, Column, Row 以匹配模拟器 JSON 契约）。</summary>
public sealed record SimulatorChargingStationDto(int Layer, int Column, int Row);

/// <summary>导出至模拟器的故障注入参数。</summary>
public sealed record SimulatorFaultInjectionDto(double RandomFailureRate, int FailOnTaskNumber);

/// <summary>导出至模拟器的仿真参数。</summary>
public sealed record SimulatorSimulationDto(
    double TravelSecondsPerCell,
    double ForkSecondsPerOperation,
    double ConveyorSecondsPerSegment,
    double LiftSecondsPerLayer,
    double BatteryDrainPerCell,
    double ForkBatteryDrain,
    double ChargeRatePerSecond,
    double TargetChargeLevel,
    int StatusReportIntervalSeconds,
    SimulatorFaultInjectionDto FaultInjection,
    double StandbyBatteryDrainPerMinute = 1.0);

/// <summary>导出至模拟器的完整布局契约（对齐 SimulatorLayout JSON）。</summary>
public sealed record SimulatorLayoutExportDto(
    int Version,
    SimulatorWarehouseDto Warehouse,
    SimulatorGridDto Grid,
    IReadOnlyList<SimulatorDeviceDto> Devices,
    IReadOnlyList<SimulatorChargingStationDto> ChargingStations,
    SimulatorSimulationDto Simulation);
