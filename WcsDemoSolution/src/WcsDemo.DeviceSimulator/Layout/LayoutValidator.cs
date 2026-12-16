using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局结构校验与默认值归一化。</summary>
public static class LayoutValidator
{
    /// <summary>归一化空集合与默认仿真参数，执行布局校验并构建运行时网格图。</summary>
    public static SimulatorLayout NormalizeAndValidate(SimulatorLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var simulation = layout.Simulation ?? new SimulationParameters();
        if (simulation.FaultInjection is null)
            simulation = simulation with { FaultInjection = new FaultInjectionOptions() };

        var normalized = layout with
        {
            ChargingStations = layout.ChargingStations ?? Array.Empty<ChargingStationSpec>(),
            Simulation = simulation,
        };

        var gridMap = Validate(normalized);
        return normalized with { GridMap = gridMap };
    }

    /// <summary>校验布局版本号、仓库尺寸、设备坐标与唯一端口、充电桩、仿真参数并构建 <see cref="GridMap"/>。</summary>
    public static GridMap Validate(SimulatorLayout layout)
    {
        if (layout.Version <= 0)
            throw new InvalidDataException("布局版本号必须大于 0");

        var warehouse = layout.Warehouse
            ?? throw new InvalidDataException("缺少仓库尺寸");
        if (warehouse.Rows <= 0 || warehouse.Columns <= 0 || warehouse.Layers <= 0)
            throw new InvalidDataException("仓库排/列/层必须大于 0");

        if (layout.Devices is null || layout.Devices.Count == 0)
            throw new InvalidDataException("布局未包含任何设备");

        var deviceIds = new HashSet<string>(StringComparer.Ordinal);
        var usedPorts = new HashSet<int>();
        foreach (var device in layout.Devices)
        {
            if (device is null)
                throw new InvalidDataException("设备清单包含空条目");
            if (string.IsNullOrWhiteSpace(device.DeviceId))
                throw new InvalidDataException("设备编号不能为空");
            if (!deviceIds.Add(device.DeviceId))
                throw new InvalidDataException($"设备编号重复：{device.DeviceId}");
            if (device.Port is < 1 or > 65535)
                throw new InvalidDataException($"设备 {device.DeviceId} 的端口非法：{device.Port}");
            if (!usedPorts.Add(device.Port))
                throw new InvalidDataException($"端口 {device.Port} 被多台设备占用（要求每台设备独立端口）");
            if (device.Row < 1 || device.Row > warehouse.Rows
                || device.Column < 1 || device.Column > warehouse.Columns
                || device.Layer < 1 || device.Layer > warehouse.Layers)
                throw new InvalidDataException(
                    $"设备 {device.DeviceId} 的初始坐标越界：L{device.Layer}-R{device.Row}-C{device.Column}");
            if (device.DeviceType == DeviceType.Shuttle && (device.InitialBattery is < 0 or > 100))
                throw new InvalidDataException($"穿梭车 {device.DeviceId} 的初始电量必须在 0–100 之间");
        }

        var stationCoords = new HashSet<(int Layer, int Row, int Column)>();
        foreach (var station in layout.ChargingStations ?? Array.Empty<ChargingStationSpec>())
        {
            if (station is null)
                throw new InvalidDataException("充电桩清单包含空条目");
            if (station.Layer < 1 || station.Layer > warehouse.Layers)
                throw new InvalidDataException($"充电桩层号越界：{station.Layer}");
            if (station.Row < 1 || station.Row > warehouse.Rows)
                throw new InvalidDataException($"充电桩排号越界：{station.Row}");
            if (station.Column < 1 || station.Column > warehouse.Columns)
                throw new InvalidDataException($"充电桩列号越界：{station.Column}");
            if (!stationCoords.Add((station.Layer, station.Row, station.Column)))
                throw new InvalidDataException(
                    $"充电桩坐标重复：L{station.Layer}-R{station.Row}-C{station.Column}");
        }

        ValidateParameters(layout.Simulation ?? new SimulationParameters());
        return GridMapBuilder.Build(layout);
    }

    private static void ValidateParameters(SimulationParameters parameters)
    {
        if (parameters.FaultInjection is null)
            throw new InvalidDataException("faultInjection 不能为 null");

        if (parameters.TravelSecondsPerCell <= 0)
            throw new InvalidDataException("TravelSecondsPerCell 必须大于 0");
        if (parameters.ForkSecondsPerOperation < 0)
            throw new InvalidDataException("ForkSecondsPerOperation 不能为负");
        if (parameters.ConveyorSecondsPerSegment <= 0)
            throw new InvalidDataException("ConveyorSecondsPerSegment 必须大于 0");
        if (parameters.LiftSecondsPerLayer <= 0)
            throw new InvalidDataException("LiftSecondsPerLayer 必须大于 0");
        if (parameters.BatteryDrainPerCell < 0 || parameters.ForkBatteryDrain < 0)
            throw new InvalidDataException("耗电参数不能为负");
        // 显式排除 NaN/Infinity（仅判 < 0 无法拦截 NaN），防止待机扣电把电量染成 NaN
        if (!double.IsFinite(parameters.StandbyBatteryDrainPerMinute) || parameters.StandbyBatteryDrainPerMinute < 0)
            throw new InvalidDataException("StandbyBatteryDrainPerMinute 必须为非负有限数值");
        if (parameters.ChargeRatePerSecond <= 0)
            throw new InvalidDataException("ChargeRatePerSecond 必须大于 0");
        if (parameters.TargetChargeLevel is < 0 or > 100)
            throw new InvalidDataException("TargetChargeLevel 必须在 0–100 之间");
        if (parameters.StatusReportIntervalSeconds <= 0)
            throw new InvalidDataException("StatusReportIntervalSeconds 必须大于 0");
        if (parameters.FaultInjection.RandomFailureRate is < 0 or > 1)
            throw new InvalidDataException("RandomFailureRate 必须在 0–1 之间");
        if (parameters.FaultInjection.FailOnTaskNumber < 0)
            throw new InvalidDataException("FailOnTaskNumber 不能为负");
    }
}
