using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Tests;

/// <summary>测试替身：支持 Wait 命令，耗时由 WaitDuration 控制。</summary>
public sealed class FakeDevice : SimulatedDeviceBase
{
    public FakeDevice(FaultInjector faultInjector, SimulationParameters? parameters = null)
        : base(new DeviceSpec("FAKE-01", DeviceType.Lift, 5301), parameters ?? new SimulationParameters(), faultInjector)
    {
    }

    public TimeSpan WaitDuration { get; set; } = TimeSpan.FromSeconds(1);

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args) =>
        string.Equals(command, "Wait", StringComparison.OrdinalIgnoreCase)
            ? new DeviceCommandPlan(command, WaitDuration, 0, null)
            : null;
}
