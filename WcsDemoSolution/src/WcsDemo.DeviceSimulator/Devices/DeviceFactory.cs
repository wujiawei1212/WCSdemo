using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例与共享仿真世界，仿真参数取自布局；可选应用已持久化设备运行态。</summary>
public static class DeviceFactory
{
    /// <summary>根据布局构建全部设备及端口绑定，并在提供快照时执行两阶段运行态安全恢复。</summary>
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector,
        IReadOnlyList<DeviceRuntimeSnapshot>? restoredDevices = null,
        ILogger? logger = null)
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

        if (restoredDevices is { Count: > 0 })
            ApplyRestoredStates(bindings, grid, restoredDevices, logger);

        return bindings;
    }

    private static void ApplyRestoredStates(
        IReadOnlyDictionary<string, DeviceBinding> bindings,
        GridMap grid,
        IReadOnlyList<DeviceRuntimeSnapshot> restoredDevices,
        ILogger? logger)
    {
        var snapshotById = new Dictionary<string, DeviceRuntimeSnapshot>(StringComparer.Ordinal);
        foreach (var item in restoredDevices)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.DeviceId))
            {
                logger?.LogWarning("忽略缺少设备编号或为空的持久化设备快照条目");
                continue;
            }

            snapshotById[item.DeviceId] = item;
        }

        // Pass 1：先恢复提升机与输送线，确保穿梭车恢复轿厢绑定时提升机层位与载货状态已就绪
        foreach (var binding in bindings.Values)
        {
            if (!snapshotById.TryGetValue(binding.Device.DeviceId, out var snap)
                || snap.DeviceType != binding.Device.DeviceType)
            {
                continue;
            }

            switch (binding.Device)
            {
                case LiftSimulator lift:
                    lift.RestoreRuntimeState(snap, grid, logger);
                    break;
                case ConveyorSimulator conveyor:
                    conveyor.RestoreRuntimeState(snap, logger);
                    break;
            }
        }

        // Pass 2：再恢复穿梭车并按提升机状态重建 SimulationWorld 轿厢绑定
        foreach (var binding in bindings.Values)
        {
            if (binding.Device is ShuttleSimulator shuttle
                && snapshotById.TryGetValue(shuttle.DeviceId, out var snap)
                && snap.DeviceType == DeviceType.Shuttle)
            {
                shuttle.RestoreRuntimeState(snap, logger);
            }
        }
    }
}
