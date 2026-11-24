using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局中的单个设备定义。</summary>
public sealed record DeviceSpec(
    string DeviceId,
    DeviceType DeviceType,
    int Port,
    int Row = 1,
    int Column = 1,
    int Layer = 1,
    double InitialBattery = 100);
