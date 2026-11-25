namespace WcsDemo.Domain.Layout;

/// <summary>设备种类（布局/快照使用，与 TCP 契约的 DeviceType 分离）。</summary>
public enum DeviceKind
{
    Shuttle,
    Conveyor,
    Lift,
}
