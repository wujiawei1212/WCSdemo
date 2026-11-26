using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>提升机：命令 MoveTo，轿厢可载一台穿梭车。</summary>
public sealed class LiftSimulator : SimulatedDeviceBase
{
    private readonly SimulationWorld? _world;

    public LiftSimulator(
        DeviceSpec spec,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _world = world;
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase))
            return null;

        var layer = args.GetProperty("layer").GetInt32();
        if (layer < 1 || (_world is not null && layer > _world.Grid.Layers))
            throw new CommandRejectedException("INVALID_LAYER", $"目标层越界：{layer}");
        if (_world is not null && _world.IsReserved(DeviceId))
            throw new CommandRejectedException("HOIST_RESERVED", "穿梭车正在进入轿厢，提升机不可移动");

        var floors = Math.Abs(layer - CurrentPosition.Layer);
        var target = new Position(CurrentPosition.Row, CurrentPosition.Column, layer);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(floors * Parameters.LiftSecondsPerLayer),
            0,
            target);
    }

    protected override void OnCommandFinished(List<DeviceEvent> events, bool succeeded)
    {
        // 仅成功移动才同步轿厢内穿梭车的层，故障时保持原层并等待清障
        if (!succeeded)
            return;

        var shuttle = _world?.FindLoadedShuttle(DeviceId);
        if (shuttle is null)
            return;

        _world!.UpdateLoadedShuttleLayer(DeviceId, CurrentPosition.Layer);
        events.Add(new DeviceStatusChangedEvent(shuttle.Snapshot()));
    }

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, null, ChargingState.NotCharging,
            IsLoaded: _world?.FindLoadedShuttle(DeviceId) is not null);
}
