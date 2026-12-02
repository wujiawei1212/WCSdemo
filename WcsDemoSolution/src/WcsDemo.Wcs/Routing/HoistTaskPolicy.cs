using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;

namespace WcsDemo.Wcs.Routing;

/// <summary>提升机三类任务前置安全条件判定策略（空箱升降、载车升降、载货升降预留）。</summary>
public static class HoistTaskPolicy
{
    /// <summary>
    /// 校验提升机是否满足指定任务类型的发车前置条件。
    /// </summary>
    public static bool CanDispatchLiftMove(
        LiftTaskKind kind,
        string hoistId,
        string? expectedShuttleId,
        DeviceStateStore stateStore,
        SpaceReservationManager reservations,
        out string? waitReason)
    {
        ArgumentNullException.ThrowIfNull(stateStore);
        ArgumentNullException.ThrowIfNull(reservations);

        if (string.IsNullOrWhiteSpace(hoistId))
        {
            waitReason = "HoistInvalid";
            return false;
        }

        var lift = stateStore.TryGet(hoistId);
        if (lift is null || !lift.IsConnected || lift.State is DeviceRunState.Fault or DeviceRunState.Offline)
        {
            waitReason = $"HoistUnavailable({hoistId})";
            return false;
        }

        if (lift.State != DeviceRunState.Idle)
        {
            waitReason = $"HoistBusy({hoistId})";
            return false;
        }

        var shuttlesInHoist = stateStore.ListAll()
            .Where(d => d.Kind == DeviceKind.Shuttle
                && d.InHoist
                && string.Equals(d.HoistId, hoistId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        switch (kind)
        {
            case LiftTaskKind.EmptyMove:
            {
                if (shuttlesInHoist.Count > 0)
                {
                    waitReason = $"HoistOccupiedByShuttle({hoistId})";
                    return false;
                }

                if (lift.IsLoaded)
                {
                    waitReason = $"HoistLoaded({hoistId})";
                    return false;
                }

                var allowedHolder = string.IsNullOrWhiteSpace(expectedShuttleId) ? string.Empty : expectedShuttleId;
                if (!reservations.IsHoistCabinFree(hoistId, allowedHolder))
                {
                    waitReason = ReservationResourceKey.HoistCabin(hoistId).ToKeyString();
                    return false;
                }

                waitReason = null;
                return true;
            }

            case LiftTaskKind.CarryShuttle:
            {
                if (string.IsNullOrWhiteSpace(expectedShuttleId))
                {
                    waitReason = $"HoistExpectedShuttleMissing({hoistId})";
                    return false;
                }

                if (lift.IsLoaded)
                {
                    waitReason = $"HoistLoaded({hoistId})";
                    return false;
                }

                var shuttle = stateStore.TryGet(expectedShuttleId);
                if (shuttle is null
                    || !shuttle.IsConnected
                    || !shuttle.InHoist
                    || !string.Equals(shuttle.HoistId, hoistId, StringComparison.OrdinalIgnoreCase)
                    || shuttle.State != DeviceRunState.Idle)
                {
                    waitReason = $"ShuttleNotReadyInHoist({expectedShuttleId}@{hoistId})";
                    return false;
                }

                if (shuttlesInHoist.Any(s => !string.Equals(s.DeviceId, expectedShuttleId, StringComparison.OrdinalIgnoreCase)))
                {
                    waitReason = $"HoistOccupiedByOtherShuttle({hoistId})";
                    return false;
                }

                if (!reservations.IsHoistCabinFree(hoistId, expectedShuttleId))
                {
                    waitReason = ReservationResourceKey.HoistCabin(hoistId).ToKeyString();
                    return false;
                }

                waitReason = null;
                return true;
            }

            case LiftTaskKind.CarryCargo:
            {
                if (!lift.IsLoaded)
                {
                    waitReason = $"HoistNoCargo({hoistId})";
                    return false;
                }

                if (shuttlesInHoist.Count > 0)
                {
                    waitReason = $"HoistOccupiedByShuttle({hoistId})";
                    return false;
                }

                if (!reservations.IsHoistCabinFree(hoistId, string.Empty))
                {
                    waitReason = ReservationResourceKey.HoistCabin(hoistId).ToKeyString();
                    return false;
                }

                waitReason = null;
                return true;
            }

            default:
                waitReason = $"UnsupportedLiftTaskKind({kind})";
                return false;
        }
    }
}
