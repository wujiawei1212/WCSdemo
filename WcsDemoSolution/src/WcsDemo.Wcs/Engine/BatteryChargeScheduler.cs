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
        if (shuttleState.State == DeviceRunState.Charging)
            return false;

        if (shuttleState.BatteryLevel is not double battery)
            return true;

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
        IReadOnlySet<string> activeChargeShuttleIds,
        IReadOnlySet<GridCoord>? reservedChargeTargetCoords = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var actions = new List<BatteryAction>();
        var claimedStationsThisTick = new HashSet<GridCoord>();
        var claimedStandbyThisTick = new HashSet<GridCoord>();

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
            var currentStation = topology.TryGetChargingStationAt(pos);
            var atStation = currentStation is not null;
            var policy = ResolvePolicy(shuttle.DeviceId, globalPolicy, perDevicePolicies);
            var priority = ToTaskPriority(policy.ChargeTaskPriority);

            // 1. 停靠在充电桩且已充满 -> 生成离桩移动任务至距离当前桩最近的待命格
            if (atStation && state.State == DeviceRunState.Idle && state.ChargingState == DeviceChargingState.FullyCharged)
            {
                var standbyCoord = SelectAvailableStandbyCoord(topology, pos, shuttle.DeviceId, claimedStandbyThisTick);
                if (standbyCoord.HasValue)
                {
                    claimedStandbyThisTick.Add(standbyCoord.Value);
                    var standbyCode = WcsGridTopology.FormatLocationCode(
                        standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
                    actions.Add(new CreateLeaveChargerTaskAction(
                        shuttle.DeviceId, priority, currentStation!.Code, standbyCode));
                }
                else
                {
                    actions.Add(new StandbyUnavailableAction(
                        shuttle.DeviceId, pos.Layer, $"第 {pos.Layer} 层暂无可用离桩待命格，原地等待重试"));
                }
                continue;
            }

            // 2. 空闲且不在充电桩上且电量低于阈值 -> 选择同层最近且未被占用/预约的空闲充电桩
            if (!atStation
                && state.State == DeviceRunState.Idle
                && state.BatteryLevel is double level
                && level < policy.LowBatteryThreshold)
            {
                var targetStation = SelectAvailableChargingStation(
                    topology, pos, shuttle.DeviceId, reservedChargeTargetCoords, claimedStationsThisTick);
                if (targetStation is not null)
                {
                    var targetCoord = new GridCoord(targetStation.Layer, targetStation.Row, targetStation.Column);
                    claimedStationsThisTick.Add(targetCoord);
                    var sourceCode = WcsGridTopology.FormatLocationCode(pos.Row, pos.Column, pos.Layer);
                    actions.Add(new CreateChargeTaskAction(
                        shuttle.DeviceId, priority, sourceCode, targetStation.Code));
                }
            }
        }

        return actions;
    }

    private ChargingStation? SelectAvailableChargingStation(
        WcsGridTopology topology,
        GridCoord shuttlePos,
        string shuttleId,
        IReadOnlySet<GridCoord>? reservedChargeTargetCoords,
        HashSet<GridCoord> claimedStationsThisTick)
    {
        ChargingStation? best = null;
        var bestDistance = int.MaxValue;

        foreach (var station in topology.GetChargingStations(shuttlePos.Layer))
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (_reservations.IsChargingStationOccupiedByOther(coord, shuttleId))
                continue;
            if (reservedChargeTargetCoords is not null && reservedChargeTargetCoords.Contains(coord))
                continue;
            if (claimedStationsThisTick.Contains(coord))
                continue;

            var distance = Math.Abs(coord.Row - shuttlePos.Row) + Math.Abs(coord.Column - shuttlePos.Column);
            if (best is null
                || distance < bestDistance
                || (distance == bestDistance
                    && string.Compare(station.Code, best.Code, StringComparison.Ordinal) < 0))
            {
                best = station;
                bestDistance = distance;
            }
        }

        return best;
    }

    private GridCoord? SelectAvailableStandbyCoord(
        WcsGridTopology topology,
        GridCoord fromCoord,
        string shuttleId,
        HashSet<GridCoord> claimedStandbyThisTick)
    {
        var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
        foreach (var candidate in topology.FindStandbyCells(fromCoord.Layer, fromCoord))
        {
            if (!occupiedByOthers.Contains(candidate) && !claimedStandbyThisTick.Contains(candidate))
                return candidate;
        }
        return null;
    }
}
