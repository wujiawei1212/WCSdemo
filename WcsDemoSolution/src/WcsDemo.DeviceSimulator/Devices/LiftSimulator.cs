using System.Text.Json;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>提升机：命令 MoveTo，轿厢可载一台穿梭车或独立载货。</summary>
public sealed class LiftSimulator : SimulatedDeviceBase
{
    private readonly SimulationWorld? _world;
    private readonly object _gate = new();
    private bool _hasCargo;

    public LiftSimulator(
        DeviceSpec spec,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _world = world;
    }

    public bool HasCargo
    {
        get
        {
            lock (_gate)
                return _hasCargo;
        }
    }

    public void SetCargo(bool hasCargo)
    {
        lock (_gate)
            _hasCargo = hasCargo;
    }

    public override void ResetToDefault()
    {
        base.ResetToDefault();
        _world?.UnbindByHoist(DeviceId);
    }

    protected override void OnResetToDefault()
    {
        lock (_gate)
            _hasCargo = false;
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
        if (_world?.FindLoadedShuttle(DeviceId) is { State: not DeviceState.Idle })
            throw new CommandRejectedException("SHUTTLE_BUSY_IN_HOIST", "轿厢内穿梭车正在作业，禁止升降");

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
            IsLoaded: HasCargo);

    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, GridMap grid, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            int layer;
            if (snapshot.Position is null)
            {
                logger?.LogWarning(
                    "提升机 {DeviceId} 持久化坐标缺失，已回退至初始层 {InitialLayer}",
                    DeviceId, InitialPosition.Layer);
                layer = InitialPosition.Layer;
            }
            else
            {
                layer = snapshot.Position.Layer;
                if (layer < 1 || layer > grid.Layers)
                {
                    logger?.LogWarning(
                        "提升机 {DeviceId} 持久化层位 {Layer} 越界（有效范围 1..{MaxLayer}），已回退至初始层 {InitialLayer}",
                        DeviceId, layer, grid.Layers, InitialPosition.Layer);
                    layer = InitialPosition.Layer;
                }
            }

            var state = snapshot.State == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(state, new Position(InitialPosition.Row, InitialPosition.Column, layer));
            lock (_gate)
                _hasCargo = snapshot.HasCargo;
        });
    }

    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition, HasCargo: HasCargo);
}
