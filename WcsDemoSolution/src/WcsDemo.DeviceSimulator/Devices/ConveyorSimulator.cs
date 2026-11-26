using System.Text.Json;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>输送线：命令 Transfer，耗时按跨过的段数计算。</summary>
public sealed class ConveyorSimulator : SimulatedDeviceBase
{
    public ConveyorSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "Transfer", StringComparison.OrdinalIgnoreCase))
            return null;

        var from = args.GetProperty("from").GetInt32();
        var to = args.GetProperty("to").GetInt32();
        if (from < 1 || to < 1)
            throw new CommandRejectedException("INVALID_SEGMENT", $"输送线段号必须大于 0：from={from}, to={to}");

        var segments = Math.Abs(to - from);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(segments * Parameters.ConveyorSecondsPerSegment),
            0,
            null);
    }
}
