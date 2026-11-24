using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备对一条命令的执行计划：耗时、耗电、完成后的位置。</summary>
public sealed record DeviceCommandPlan(
    string Command,
    TimeSpan Duration,
    double BatteryCost,
    Position? TargetPosition);
