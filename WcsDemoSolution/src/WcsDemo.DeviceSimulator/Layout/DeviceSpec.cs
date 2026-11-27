using System.Text.Json.Serialization;
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局中的单个设备定义。</summary>
public sealed record DeviceSpec(
    [property: JsonRequired] string DeviceId,
    [property: JsonRequired] DeviceType DeviceType,
    [property: JsonRequired] int Port,
    int Row = 1,
    int Column = 1,
    int Layer = 1,
    double InitialBattery = 100);
