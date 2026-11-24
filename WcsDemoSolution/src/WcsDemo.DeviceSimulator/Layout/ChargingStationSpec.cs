namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>充电桩位置：每层一个，各排共用。</summary>
public sealed record ChargingStationSpec(int Layer, int Column);
