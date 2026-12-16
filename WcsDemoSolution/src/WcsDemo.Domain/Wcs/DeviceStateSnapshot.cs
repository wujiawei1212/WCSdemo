using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Domain.Wcs;

/// <summary>设备最新状态快照（每台设备一行）。</summary>
public sealed class DeviceStateSnapshot
{
    private DeviceStateSnapshot()
    {
        DeviceId = null!;
    }

    /// <summary>初始化设备离线快照。</summary>
    public DeviceStateSnapshot(string deviceId, DeviceKind kind)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        DeviceId = deviceId;
        Kind = kind;
        State = DeviceRunState.Offline;
        UpdatedAt = BeijingTime.Now;
    }

    public string DeviceId { get; private set; }

    public DeviceKind Kind { get; private set; }

    public DeviceRunState State { get; private set; }

    public double? BatteryLevel { get; private set; }

    public DeviceChargingState ChargingState { get; private set; } = DeviceChargingState.NotCharging;

    public int? Row { get; private set; }

    public int? Column { get; private set; }

    public int? Layer { get; private set; }

    /// <summary>载货标志（穿梭车/输送线表示是否载有容器；提升机表示轿厢是否独立载货）。</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>穿梭车是否处于提升机轿厢内。</summary>
    public bool InHoist { get; private set; }

    /// <summary>所在提升机设备编号；仅在轿厢内时保留。</summary>
    public string? HoistId { get; private set; }

    /// <summary>最后一次状态更新时间（北京时间 UTC+8）。</summary>
    public DateTime UpdatedAt { get; private set; }

    /// <summary>使用最新上报或恢复状态覆写设备快照。</summary>
    public void Update(
        DeviceRunState state,
        double? batteryLevel,
        int? row,
        int? column,
        int? layer,
        bool isLoaded,
        bool inHoist,
        string? hoistId,
        DeviceChargingState chargingState = DeviceChargingState.NotCharging,
        DeviceKind? kind = null)
    {
        if (batteryLevel is double level && (!double.IsFinite(level) || level is < 0 or > 100))
            throw new DomainException("电量必须在 0–100 之间");
        if (row is < 1 || column is < 1 || layer is < 1)
            throw new DomainException("设备坐标必须从 1 开始");
        if (inHoist && string.IsNullOrWhiteSpace(hoistId))
            throw new DomainException("在轿厢内必须记录提升机编号");

        if (kind.HasValue)
            Kind = kind.Value;
        State = state;
        BatteryLevel = batteryLevel;
        ChargingState = chargingState;
        Row = row;
        Column = column;
        Layer = layer;
        IsLoaded = isLoaded;
        InHoist = inHoist;
        // 驶出轿厢后强制清空 HoistId，防止残留历史绑定信息。
        HoistId = inHoist ? hoistId : null;
        UpdatedAt = BeijingTime.Now;
    }
}
