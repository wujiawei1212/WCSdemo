namespace WcsDemo.Contracts.Devices;

/// <summary>库位/设备坐标：排、列、层，从 1 开始。</summary>
/// <param name="Row">排号（从 1 开始）。</param>
/// <param name="Column">列号（从 1 开始）。</param>
/// <param name="Layer">层号（从 1 开始）。</param>
public sealed record Position(int Row, int Column, int Layer);
