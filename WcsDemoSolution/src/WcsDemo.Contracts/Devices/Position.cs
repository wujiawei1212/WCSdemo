namespace WcsDemo.Contracts.Devices;

/// <summary>库位/设备坐标：排、列、层，从 1 开始。</summary>
public sealed record Position(int Row, int Column, int Layer);
