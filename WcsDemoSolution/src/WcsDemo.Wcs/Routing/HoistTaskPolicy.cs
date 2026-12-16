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
    /// <param name="kind">提升机任务类型。</param>
    /// <param name="hoistId">提升机设备编号。</param>
    /// <param name="expectedShuttleId">预期乘梯或预留该提升机的穿梭车编号（空箱呼梯可传空）。</param>
    /// <param name="stateStore">内存设备实时状态存储。</param>
    /// <param name="reservations">内存空间预约管理器。</param>
    /// <param name="waitReason">不满足条件时输出的具体等待资源键或阻塞原因。</param>
    /// <returns>满足发车前置条件返回 <c>true</c>，否则返回 <c>false</c>。</returns>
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

                // 空箱呼梯允许由尚未入梯但已预先锁定轿厢的 expectedShuttleId 发起，防止被自身锁拦截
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

                // 载车升降必须确保轿厢内仅存在预期穿梭车且双方均已空闲就绪，避免错车或半途移动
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
