using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的设备实例（穿梭车位置/提升机井道位置/输送线）。</summary>
public sealed class DeviceInstance : Entity
{
    private DeviceInstance()
    {
    }

    /// <summary>创建布局中的设备实例。</summary>
    public DeviceInstance(
        long layoutVersionId,
        string deviceId,
        DeviceKind kind,
        int port,
        int row,
        int column,
        int layer,
        double? initialBattery = null)
    {
        if (layoutVersionId < 1)
            throw new DomainException("设备实例必须关联布局版本");
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");
        if (port is < 1 or > 65535)
            throw new DomainException("设备端口非法");
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("设备坐标必须从 1 开始");
        if (initialBattery is < 0 or > 100)
            throw new DomainException("初始电量必须在 0–100 之间");

        LayoutVersionId = layoutVersionId;
        DeviceId = deviceId;
        Kind = kind;
        Port = port;
        Row = row;
        Column = column;
        Layer = layer;
        InitialBattery = initialBattery;
    }

    public long LayoutVersionId { get; private set; }

    public string DeviceId { get; private set; } = null!;

    public DeviceKind Kind { get; private set; }

    /// <summary>设备 TCP 通信监听端口（1–65535）。</summary>
    public int Port { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    public int Layer { get; private set; }

    /// <summary>初始电量百分比（0–100）；非电池设备为 <c>null</c>。</summary>
    public double? InitialBattery { get; private set; }

    /// <summary>更新设备在布局中的初始坐标。</summary>
    public void MoveTo(int row, int column, int layer)
    {
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("设备坐标必须从 1 开始");

        Row = row;
        Column = column;
        Layer = layer;
    }
}
