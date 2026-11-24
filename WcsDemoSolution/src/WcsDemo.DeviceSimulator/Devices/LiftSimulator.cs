using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>提升机：命令 MoveTo，耗时按层差计算。</summary>
public sealed class LiftSimulator : SimulatedDeviceBase
{
    public LiftSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase))
            return null;

        var layer = args.GetProperty("layer").GetInt32();
        var floors = Math.Abs(layer - CurrentPosition.Layer);
        var target = new Position(CurrentPosition.Row, CurrentPosition.Column, layer);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(floors * Parameters.LiftSecondsPerLayer),
            0,
            target);
    }
}
