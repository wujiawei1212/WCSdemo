using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 线程安全的内存空间预约管理器：管理 6 类空间资源、当前格 + 前方 2 格滑动窗口、
/// 相向冲突禁止与提升机跨层原子预留。
/// </summary>
public sealed class SpaceReservationManager
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<ReservationResourceKey, ReservationEntry> _reservations = new();

    public SpaceReservationManager(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void RegisterPhysicalCell(string deviceId, GridCoord coord, long? taskId = null)
    {
        var key = ReservationResourceKey.Cell(coord);
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var existing)
                && !string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _reservations[key] = new ReservationEntry(
                key, deviceId, taskId, ReservationKind.Physical, StepDirection.None, now);
        }
    }

    public bool TryAcquireMoveWindow(
        string deviceId,
        long taskId,
        IReadOnlyList<GridCoord> remainingPath,
        int windowAhead,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        if (remainingPath.Count == 0)
            return true;

        var takeCount = Math.Min(remainingPath.Count, Math.Max(1, windowAhead) + 1);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            var planned = new List<(ReservationResourceKey Key, ReservationKind Kind, StepDirection Dir)>(takeCount);
            for (var i = 0; i < takeCount; i++)
            {
                var coord = remainingPath[i];
                var key = ReservationResourceKey.Cell(coord);
                var kind = i == 0 ? ReservationKind.Physical : ReservationKind.Window;
                var dir = i + 1 < remainingPath.Count
                    ? WcsGridTopology.GetDirection(coord, remainingPath[i + 1])
                    : (i > 0 ? WcsGridTopology.GetDirection(remainingPath[i - 1], coord) : StepDirection.None);

                // 充电桩若正在被他车充电占用，其他车不可进入该格
                var stationKey = new ReservationResourceKey(
                    ReservationResourceType.ChargingStation,
                    coord.Layer,
                    coord.Row,
                    coord.Column,
                    null);
                if (_reservations.TryGetValue(stationKey, out var stationHolder)
                    && !string.Equals(stationHolder.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    conflictResourceKey = stationKey.ToKeyString();
                    return false;
                }

                if (_reservations.TryGetValue(key, out var existing)
                    && !string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    // 任何他车物理占用/窗口预约或相向通行均阻止进入
                    conflictResourceKey = key.ToKeyString();
                    return false;
                }

                // 若同层相邻前方格上有他车正迎面驶来（即该邻居的下一步指向本路径格）也阻断相向
                if (dir != StepDirection.None && i + 1 < takeCount)
                {
                    var nextKey = ReservationResourceKey.Cell(remainingPath[i + 1]);
                    if (_reservations.TryGetValue(nextKey, out var nextExisting)
                        && !string.Equals(nextExisting.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                        && nextExisting.Direction == dir.Opposite())
                    {
                        conflictResourceKey = nextKey.ToKeyString();
                        return false;
                    }
                }

                planned.Add((key, kind, dir));
            }

            foreach (var (key, kind, dir) in planned)
            {
                _reservations[key] = new ReservationEntry(key, deviceId, taskId, kind, dir, now);
            }

            return true;
        }
    }

    public void AdvanceMoveWindow(string deviceId, GridCoord previousCoord, GridCoord currentCoord)
    {
        var prevKey = ReservationResourceKey.Cell(previousCoord);
        var currKey = ReservationResourceKey.Cell(currentCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (previousCoord != currentCoord
                && _reservations.TryGetValue(prevKey, out var prevEntry)
                && string.Equals(prevEntry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(prevKey);
            }

            if (_reservations.TryGetValue(currKey, out var currEntry)
                && string.Equals(currEntry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations[currKey] = currEntry with
                {
                    Kind = ReservationKind.Physical,
                    AcquiredAt = now,
                };
            }
            else if (!_reservations.ContainsKey(currKey))
            {
                _reservations[currKey] = new ReservationEntry(
                    currKey, deviceId, null, ReservationKind.Physical, StepDirection.None, now);
            }
        }
    }

    public void ReleaseUnusedWindow(string deviceId, GridCoord keepPhysicalCoord)
    {
        var keepKey = ReservationResourceKey.Cell(keepPhysicalCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            var toRemove = _reservations
                .Where(kv => string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                    && kv.Key.Type == ReservationResourceType.Cell
                    && kv.Key != keepKey)
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in toRemove)
                _reservations.Remove(key);

            if (_reservations.TryGetValue(keepKey, out var current)
                && string.Equals(current.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations[keepKey] = current with
                {
                    Kind = ReservationKind.Physical,
                    Direction = StepDirection.None,
                    AcquiredAt = now,
                };
            }
            else if (!_reservations.ContainsKey(keepKey))
            {
                _reservations[keepKey] = new ReservationEntry(
                    keepKey, deviceId, null, ReservationKind.Physical, StepDirection.None, now);
            }
        }
    }

    /// <summary>提升机换层原子预留：轿厢 + 目标层井道口 + 目标层井道口物理格。</summary>
    public bool TryAcquireHoistTransfer(
        string shuttleId,
        long taskId,
        string hoistId,
        int targetLayer,
        GridCoord targetAccessCoord,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        var cellKey = ReservationResourceKey.Cell(targetAccessCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(cabinKey, shuttleId))
            {
                conflictResourceKey = cabinKey.ToKeyString();
                return false;
            }
            if (IsOccupiedByOther(accessKey, shuttleId))
            {
                conflictResourceKey = accessKey.ToKeyString();
                return false;
            }
            if (IsOccupiedByOther(cellKey, shuttleId))
            {
                conflictResourceKey = cellKey.ToKeyString();
                return false;
            }

            _reservations[cabinKey] = new ReservationEntry(
                cabinKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            _reservations[accessKey] = new ReservationEntry(
                accessKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            _reservations[cellKey] = new ReservationEntry(
                cellKey, shuttleId, taskId, ReservationKind.Window, StepDirection.None, now);
            return true;
        }
    }

    /// <summary>登记或保留穿梭车在提升机轿厢内的独占占位（如异常、离线或重启恢复期间防他车抢占）。</summary>
    public void ReserveHoistCabin(string shuttleId, string hoistId, long? taskId = null)
    {
        if (string.IsNullOrWhiteSpace(shuttleId) || string.IsNullOrWhiteSpace(hoistId))
            return;

        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_reservations.TryGetValue(cabinKey, out var existing)
                && !string.Equals(existing.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var effectiveTaskId = taskId ?? existing?.TaskId;
            _reservations[cabinKey] = new ReservationEntry(
                cabinKey, shuttleId, effectiveTaskId, ReservationKind.Exclusive, StepDirection.None, now);
        }
    }

    public bool TryAcquireHoistShaft(
        string hoistId,
        long taskId,
        int targetLayer,
        string? allowedShuttleAtTargetAccess,
        out string? conflictResourceKey,
        string? allowedShuttleInCabin = null)
    {
        conflictResourceKey = null;
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(shaftKey, hoistId))
            {
                conflictResourceKey = shaftKey.ToKeyString();
                return false;
            }

            if (_reservations.TryGetValue(cabinKey, out var cabinHolder)
                && (allowedShuttleInCabin is null
                    || !string.Equals(cabinHolder.DeviceId, allowedShuttleInCabin, StringComparison.OrdinalIgnoreCase)))
            {
                conflictResourceKey = cabinKey.ToKeyString();
                return false;
            }

            if (_reservations.TryGetValue(accessKey, out var accessHolder)
                && !string.Equals(accessHolder.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase)
                && (allowedShuttleAtTargetAccess is null
                    || !string.Equals(accessHolder.DeviceId, allowedShuttleAtTargetAccess, StringComparison.OrdinalIgnoreCase)))
            {
                conflictResourceKey = accessKey.ToKeyString();
                return false;
            }

            _reservations[shaftKey] = new ReservationEntry(
                shaftKey, hoistId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            return true;
        }
    }

    public void ReleaseHoistShaft(string hoistId)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
        {
            if (_reservations.TryGetValue(shaftKey, out var entry)
                && string.Equals(entry.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(shaftKey);
            }
        }
    }

    public void ReleaseHoistTransfer(string shuttleId, string hoistId, int targetLayer, GridCoord? keepPhysicalCoord = null)
    {
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        lock (_gate)
        {
            if (_reservations.TryGetValue(cabinKey, out var c)
                && string.Equals(c.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(cabinKey);
            }
            if (_reservations.TryGetValue(accessKey, out var a)
                && string.Equals(a.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(accessKey);
            }

            if (keepPhysicalCoord.HasValue)
            {
                var cellKey = ReservationResourceKey.Cell(keepPhysicalCoord.Value);
                _reservations[cellKey] = new ReservationEntry(
                    cellKey, shuttleId, null, ReservationKind.Physical, StepDirection.None, _timeProvider.GetUtcNow());
            }
        }
    }

    public bool TryAcquireChargingStation(string shuttleId, long? taskId, GridCoord stationCoord, out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var key = new ReservationResourceKey(
            ReservationResourceType.ChargingStation,
            stationCoord.Layer,
            stationCoord.Row,
            stationCoord.Column,
            null);

        lock (_gate)
        {
            // 按 Layer 唯一索引查找充电桩占用
            var existing = _reservations.Values.FirstOrDefault(e =>
                e.Resource.Type == ReservationResourceType.ChargingStation
                && e.Resource.Layer == stationCoord.Layer);

            if (existing is not null && !string.Equals(existing.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                conflictResourceKey = existing.Resource.ToKeyString();
                return false;
            }

            if (existing is not null)
                _reservations.Remove(existing.Resource);

            _reservations[key] = new ReservationEntry(
                key, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, _timeProvider.GetUtcNow());
            return true;
        }
    }

    public void ReleaseChargingStation(string shuttleId, int layer)
    {
        lock (_gate)
        {
            var keys = _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.ChargingStation
                    && e.Resource.Layer == layer
                    && string.Equals(e.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Resource)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public bool IsChargingStationOccupiedByOther(int layer, string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values.Any(e =>
                e.Resource.Type == ReservationResourceType.ChargingStation
                && e.Resource.Layer == layer
                && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public HashSet<GridCoord> GetOccupiedChargingStationCoords(string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.ChargingStation
                    && e.Resource.Row > 0
                    && e.Resource.Column > 0
                    && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(e => new GridCoord(e.Resource.Layer, e.Resource.Row, e.Resource.Column))
                .ToHashSet();
        }
    }

    public HashSet<GridCoord> GetOccupiedCellsByOthers(string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.Cell
                    && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(e => new GridCoord(e.Resource.Layer, e.Resource.Row, e.Resource.Column))
                .ToHashSet();
        }
    }

    public bool IsHoistCabinFree(string hoistId, string? allowedDeviceId = null)
    {
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        lock (_gate)
        {
            return !_reservations.TryGetValue(cabinKey, out var entry)
                || (allowedDeviceId is not null
                    && string.Equals(entry.DeviceId, allowedDeviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void ReleasePhysicalCell(string deviceId)
    {
        lock (_gate)
        {
            var keys = _reservations
                .Where(kv => kv.Key.Type == ReservationResourceType.Cell
                    && string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public void ReleaseAllForDevice(string deviceId)
    {
        lock (_gate)
        {
            var keys = _reservations
                .Where(kv => string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public void ClearAll()
    {
        lock (_gate)
            _reservations.Clear();
    }

    public IReadOnlyList<ReservationEntry> GetSnapshot()
    {
        lock (_gate)
            return _reservations.Values
                .OrderBy(e => e.Resource.ToKeyString(), StringComparer.Ordinal)
                .ToArray();
    }

    private bool IsOccupiedByOther(ReservationResourceKey key, string deviceId) =>
        _reservations.TryGetValue(key, out var entry)
        && !string.Equals(entry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
}
