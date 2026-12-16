using System.Text.Json.Serialization;
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局中的单个设备定义。</summary>
/// <param name="DeviceId">设备唯一编号。</param>
/// <param name="DeviceType">设备类型（穿梭车 / 输送线 / 提升机）。</param>
/// <param name="Port">该设备独占的 TCP 监听端口（1–65535）。</param>
/// <param name="Row">初始排坐标（1-based）。</param>
/// <param name="Column">初始列坐标（1-based）。</param>
/// <param name="Layer">初始层坐标（1-based）。</param>
/// <param name="InitialBattery">初始电量百分比（0–100，仅穿梭车使用）。</param>
public sealed record DeviceSpec(
    [property: JsonRequired] string DeviceId,
    [property: JsonRequired] DeviceType DeviceType,
    [property: JsonRequired] int Port,
    int Row = 1,
    int Column = 1,
    int Layer = 1,
    double InitialBattery = 100);
