namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>充电桩位置：每层一个，各排共用；Row 缺省为 1 以兼容旧布局。</summary>
public sealed record ChargingStationSpec(int Layer, int Column, int Row = 1);
