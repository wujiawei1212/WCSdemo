using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例与共享仿真世界，仿真参数取自布局。</summary>
public static class DeviceFactory
{
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector)
    {
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        var parameters = normalized.Simulation;
        var grid = normalized.GridMap!;
        var world = new SimulationWorld(grid);
        var bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);
        foreach (var spec in normalized.Devices)
        {
            ISimulatedDevice device = spec.DeviceType switch
            {
                DeviceType.Shuttle => new ShuttleSimulator(spec, grid, parameters, faultInjector, world),
                DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector, world),
                DeviceType.Lift => new LiftSimulator(spec, parameters, faultInjector, world),
                _ => throw new InvalidDataException($"不支持的设备类型：{spec.DeviceType}"),
            };
            world.Register(device);
            bindings[device.DeviceId] = new DeviceBinding(device, spec.Port);
        }
        return bindings;
    }
}
