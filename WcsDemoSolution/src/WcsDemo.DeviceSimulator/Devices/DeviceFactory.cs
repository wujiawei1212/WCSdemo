using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例，仿真参数取自布局。</summary>
public static class DeviceFactory
{
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector)
    {
        var parameters = layout.Simulation ?? new SimulationParameters();
        var bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);
        foreach (var spec in layout.Devices)
        {
            ISimulatedDevice device = spec.DeviceType switch
            {
                DeviceType.Shuttle => new ShuttleSimulator(spec, layout.ChargingStations, parameters, faultInjector),
                DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector),
                DeviceType.Lift => new LiftSimulator(spec, parameters, faultInjector),
                _ => throw new InvalidDataException($"不支持的设备类型：{spec.DeviceType}"),
            };
            bindings[device.DeviceId] = new DeviceBinding(device, spec.Port);
        }
        return bindings;
    }
}
