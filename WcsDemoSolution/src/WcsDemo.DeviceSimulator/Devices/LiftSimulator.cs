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

    /// <summary>初始化提升机仿真实例。</summary>
    public LiftSimulator(
        DeviceSpec spec,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _world = world;
    }

    /// <summary>提升机独立载货标记（与轿厢内是否载有穿梭车分离；上报快照时映射至 <c>IsLoaded</c>）。</summary>
    public bool HasCargo
    {
        get
        {
            lock (_gate)
                return _hasCargo;
        }
    }

    /// <summary>设置提升机独立载货标记。</summary>
    public void SetCargo(bool hasCargo)
    {
        lock (_gate)
            _hasCargo = hasCargo;
    }

    /// <summary>复位提升机并解绑原轿厢内的穿梭车，由穿梭车在各自端口推送脱离后的状态。</summary>
    public override void ResetToDefault()
    {
        base.ResetToDefault();
        // 先完成自身复位并释放设备锁，再通知 SimulationWorld 脱离原轿厢内穿梭车，维持一机一端口隔离与锁序安全
        _world?.UnbindByHoist(DeviceId);
    }

    /// <inheritdoc />
    protected override void OnResetToDefault()
    {
        lock (_gate)
            _hasCargo = false;
    }

    /// <summary>校验并规划 <c>MoveTo</c> 升降指令，执行井道预留与轿厢穿梭车静止互锁。</summary>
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

    /// <inheritdoc />
    protected override void OnCommandFinished(List<DeviceEvent> events, bool succeeded)
    {
        // 仅成功移动才同步轿厢内穿梭车的层，故障时保持原层并等待清障
        if (!succeeded)
            return;

        var shuttle = _world?.FindLoadedShuttle(DeviceId);
        if (shuttle is null)
            return;

        _world!.UpdateLoadedShuttleLayer(DeviceId, CurrentPosition.Layer);
        // 附带穿梭车 DeviceStatusChangedEvent，由宿主按事件自身 DeviceId 路由到穿梭车所属端口
        events.Add(new DeviceStatusChangedEvent(shuttle.Snapshot()));
    }

    /// <inheritdoc />
    protected override DeviceStatus SnapshotCore() =>
        // 协议层复用 IsLoaded 表达提升机独立载货状态，避免与穿梭车轿厢绑定语义混淆
        new(DeviceId, DeviceType, State, CurrentPosition, null, ChargingState.NotCharging,
            IsLoaded: HasCargo);

    /// <summary>从持久化快照恢复提升机层位、状态与独立载货标记（Busy 规范化为 Idle，层号越界回退初始层）。</summary>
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

    /// <inheritdoc />
    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition, HasCargo: HasCargo);
}
