namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>
/// 充电桩位置：兼容模式（布局无 grid）下按 (Layer, Column) 覆盖该层所有排，各排共用；
/// Row 仅在带 grid 的布局及未来场景中有意义，缺省为 1 以兼容旧布局。
/// </summary>
public sealed record ChargingStationSpec(int Layer, int Column, int Row = 1);
