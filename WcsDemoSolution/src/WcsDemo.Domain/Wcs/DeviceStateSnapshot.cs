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

    public bool IsLoaded { get; private set; }

    public bool InHoist { get; private set; }

    public string? HoistId { get; private set; }

    public DateTime UpdatedAt { get; private set; }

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
        HoistId = inHoist ? hoistId : null;
        UpdatedAt = BeijingTime.Now;
    }
}
