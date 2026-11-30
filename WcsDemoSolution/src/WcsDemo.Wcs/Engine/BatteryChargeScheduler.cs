using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

public abstract record BatteryAction(string DeviceId);

public sealed record CreateChargeTaskAction(
    string DeviceId,
    int Priority,
    string SourceCode,
    string TargetStationCode) : BatteryAction(DeviceId);

public sealed record CreateLeaveChargerTaskAction(
    string DeviceId,
    int Priority,
    string SourceStationCode,
    string TargetStandbyCode) : BatteryAction(DeviceId);

public sealed record StandbyUnavailableAction(
    string DeviceId,
    int Layer,
    string Reason) : BatteryAction(DeviceId);

/// <summary>穿梭车电量门禁、自动充电与充满离桩调度策略。</summary>
public sealed class BatteryChargeScheduler
{
    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;

    public BatteryChargeScheduler(
        DeviceStateStore stateStore,
        SpaceReservationManager reservations)
    {
        _stateStore = stateStore;
        _reservations = reservations;
    }

    public ChargingPolicy ResolvePolicy(
        string deviceId,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies) =>
        perDevicePolicies.TryGetValue(deviceId, out var overridePolicy)
            ? overridePolicy
            : globalPolicy;

    public bool CanAcceptNewWork(DeviceRuntimeState shuttleState, ChargingPolicy policy)
    {
        if (shuttleState.BatteryLevel is not double battery)
            return true;

        if (shuttleState.State == DeviceRunState.Charging)
            return false;

        // 低于紧急或低电量阈值均不接新搬运任务（符合设计 5.5）
        return battery >= policy.LowBatteryThreshold
            && battery >= policy.CriticalBatteryThreshold;
    }

    public int ToTaskPriority(ChargingPriority priority) => priority switch
    {
        ChargingPriority.Low => 40,
        ChargingPriority.Normal => 65,
        ChargingPriority.High => 95,
        _ => 95,
    };

    public IReadOnlyList<BatteryAction> EvaluateShuttles(
        WcsGridTopology topology,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<string> activeChargeShuttleIds)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var actions = new List<BatteryAction>();

        foreach (var shuttle in topology.GetShuttles())
        {
            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.InHoist || state.IsLoaded)
                continue;

            if (busyShuttleIds.Contains(shuttle.DeviceId) || activeChargeShuttleIds.Contains(shuttle.DeviceId))
                continue;

            var pos = state.Position.Value;
            var station = topology.GetChargingStation(pos.Layer);
            var atStation = station is not null && station.Row == pos.Row && station.Column == pos.Column;
            var policy = ResolvePolicy(shuttle.DeviceId, globalPolicy, perDevicePolicies);
            var priority = ToTaskPriority(policy.ChargeTaskPriority);

            // 1. 停靠在充电桩且已充满 -> 生成离桩移动任务至待命格
            if (atStation && state.State == DeviceRunState.Idle && state.ChargingState == DeviceChargingState.FullyCharged)
            {
                var standbyCoord = SelectAvailableStandbyCoord(topology, pos.Layer, shuttle.DeviceId);
                if (standbyCoord.HasValue)
                {
                    var standbyCode = WcsGridTopology.FormatLocationCode(
                        standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
                    actions.Add(new CreateLeaveChargerTaskAction(
                        shuttle.DeviceId, priority, station!.Code, standbyCode));
                }
                else
                {
                    actions.Add(new StandbyUnavailableAction(
                        shuttle.DeviceId, pos.Layer, $"第 {pos.Layer} 层暂无可用离桩待命格，原地等待重试"));
                }
                continue;
            }

            // 2. 空闲且不在充电桩上且电量低于阈值 -> 自动生成 Charge 任务
            if (!atStation
                && state.State == DeviceRunState.Idle
                && state.BatteryLevel is double level
                && level < policy.LowBatteryThreshold
                && station is not null
                && !_reservations.IsChargingStationOccupiedByOther(pos.Layer, shuttle.DeviceId))
            {
                var sourceCode = WcsGridTopology.FormatLocationCode(pos.Row, pos.Column, pos.Layer);
                actions.Add(new CreateChargeTaskAction(
                    shuttle.DeviceId, priority, sourceCode, station.Code));
            }
        }

        return actions;
    }

    private GridCoord? SelectAvailableStandbyCoord(WcsGridTopology topology, int layer, string shuttleId)
    {
        var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
        foreach (var candidate in topology.FindStandbyCells(layer))
        {
            if (!occupiedByOthers.Contains(candidate))
                return candidate;
        }
        return null;
    }
}
