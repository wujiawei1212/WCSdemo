using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 线程安全的内存空间预约管理器：管理 7 类空间资源（含精确多充电桩与输送线口独占锁）、
/// 当前格 + 前方 2 格滑动窗口、相向冲突禁止与提升机跨层原子预留。
/// </summary>
public sealed class SpaceReservationManager
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<ReservationResourceKey, ReservationEntry> _reservations = new();

    /// <summary>初始化空间预约管理器。</summary>
    public SpaceReservationManager(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// 登记设备当前实际占用的物理格，并清理该设备残留的其他 <see cref="ReservationKind.Physical"/> 物理格。
    /// </summary>
    public void RegisterPhysicalCell(string deviceId, GridCoord coord, long? taskId = null)
    {
        var key = ReservationResourceKey.Cell(coord);
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            // 清理该设备残留的其他 Physical 物理格，避免超时迟到/状态跳转产生永久幽灵障碍
            var stalePhysicalKeys = _reservations
                .Where(kv => kv.Key.Type == ReservationResourceType.Cell
                    && kv.Key != key
                    && kv.Value.Kind == ReservationKind.Physical
                    && string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var stale in stalePhysicalKeys)
                _reservations.Remove(stale);

            if (_reservations.TryGetValue(key, out var existing))
            {
                // 若目标格当前已被他车预约/占用，不强行覆盖，由状态上报或调度避让继续跟踪
                if (!string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                    return;

                _reservations[key] = existing with
                {
                    Kind = ReservationKind.Physical,
                    TaskId = taskId ?? existing.TaskId,
                    AcquiredAt = now,
                };
                return;
            }

            _reservations[key] = new ReservationEntry(
                key, deviceId, taskId, ReservationKind.Physical, StepDirection.None, now);
        }
    }

    /// <summary>
    /// 原子申请“当前格（Physical）+ 前方 N 格（Window）”移动滑动窗口；任一格冲突或相向对冲即全量回退失败。
    /// </summary>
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
                var stationKey = ReservationResourceKey.ChargingStation(coord);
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

            // 先完整预检全窗口并暂存待写入项，确保任意一格冲突时不留下半截局部窗口锁
            foreach (var (key, kind, dir) in planned)
            {
                _reservations[key] = new ReservationEntry(key, deviceId, taskId, kind, dir, now);
            }

            return true;
        }
    }

    /// <summary>单步移动推进后释放离开的上一格，并将当前格晋升为 <see cref="ReservationKind.Physical"/> 物理占用。</summary>
    public void AdvanceMoveWindow(string deviceId, GridCoord previousCoord, GridCoord currentCoord, bool clearDirection = false)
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
                    Direction = clearDirection ? StepDirection.None : currEntry.Direction,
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

    /// <summary>释放设备名下除当前物理格之外的所有多余前瞻窗口格（用于改道、让步等待或异常收尾）。</summary>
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

    /// <summary>尝试为穿梭车独占锁定提升机轿厢（用于进梯前防他车争抢）。</summary>
    public bool TryAcquireHoistCabin(
        string shuttleId,
        long taskId,
        string hoistId,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(cabinKey, shuttleId))
            {
                conflictResourceKey = cabinKey.ToKeyString();
                return false;
            }

            _reservations[cabinKey] = new ReservationEntry(
                cabinKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            return true;
        }
    }

    /// <summary>释放由指定穿梭车持有的提升机轿厢独占锁。</summary>
    public void ReleaseHoistCabin(string shuttleId, string hoistId)
    {
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        lock (_gate)
        {
            if (_reservations.TryGetValue(cabinKey, out var entry)
                && string.Equals(entry.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(cabinKey);
            }
        }
    }

    /// <summary>原子切换提升机独占占用：先校验并锁定新提升机，成功后再释放旧提升机，失败时不丢失旧锁。</summary>
    public bool TrySwitchHoistCabin(
        string shuttleId,
        long taskId,
        string oldHoistId,
        string newHoistId,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var oldKey = ReservationResourceKey.HoistCabin(oldHoistId);
        var newKey = ReservationResourceKey.HoistCabin(newHoistId);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(newKey, shuttleId))
            {
                conflictResourceKey = newKey.ToKeyString();
                return false;
            }

            _reservations[newKey] = new ReservationEntry(
                newKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);

            if (oldKey != newKey
                && _reservations.TryGetValue(oldKey, out var oldEntry)
                && string.Equals(oldEntry.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(oldKey);
            }

            return true;
        }
    }

    /// <summary>释放指定穿梭车持有的全部轿厢独占锁（用于车已实报不在轿厢内时清理残留锁）。</summary>
    public void ReleaseHoistCabinsForShuttle(string shuttleId)
    {
        if (string.IsNullOrWhiteSpace(shuttleId))
            return;

        lock (_gate)
        {
            var keys = _reservations
                .Where(kv => kv.Key.Type == ReservationResourceType.HoistCabin
                    && string.Equals(kv.Value.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    /// <summary>提升机换层原子预留：轿厢 + 目标层井道口 + 目标层外侧出梯格。</summary>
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

    /// <summary>
    /// 申请提升机井道独占锁（用于空箱呼梯或载车跨层升降），同步校验轿厢与目标层井道口未被非预期车辆占用。
    /// </summary>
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

            // 校验轿厢归属：空箱呼梯时必须为空或属于指定穿梭车，载车升降时必须属于当前乘梯穿梭车
            if (_reservations.TryGetValue(cabinKey, out var cabinHolder)
                && (allowedShuttleInCabin is null
                    || !string.Equals(cabinHolder.DeviceId, allowedShuttleInCabin, StringComparison.OrdinalIgnoreCase)))
            {
                conflictResourceKey = cabinKey.ToKeyString();
                return false;
            }

            // 校验目标层井道口：不允许其他穿梭车抢占目标层出口，防止载车/空箱到达后无法对接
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

    /// <summary>释放指定提升机的井道锁；指定 <paramref name="expectedTaskId"/> 时仅归属匹配才释放，防止旧任务误释新任务井道锁。</summary>
    public void ReleaseHoistShaft(string hoistId, long? expectedTaskId = null)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
        {
            if (_reservations.TryGetValue(shaftKey, out var entry)
                && string.Equals(entry.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase)
                && (!expectedTaskId.HasValue || entry.TaskId == expectedTaskId.Value))
            {
                _reservations.Remove(shaftKey);
            }
        }
    }

    /// <summary>释放提升机目标层井道口锁与未使用的外侧出梯格窗口（保留轿厢独占锁，避免井道繁忙期间长占目标层资源）。</summary>
    public void ReleaseHoistTargetExit(string shuttleId, string hoistId, int targetLayer, GridCoord targetExitCoord)
    {
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        var cellKey = ReservationResourceKey.Cell(targetExitCoord);
        lock (_gate)
        {
            if (_reservations.TryGetValue(accessKey, out var access)
                && string.Equals(access.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(accessKey);
            }

            if (_reservations.TryGetValue(cellKey, out var cell)
                && cell.Kind == ReservationKind.Window
                && string.Equals(cell.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(cellKey);
            }
        }
    }

    /// <summary>释放跨层接驳锁（轿厢 + 目标层井道口），并可在出梯格同步登记穿梭车新的物理占位。</summary>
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

    /// <summary>释放指定提升机的全部井道、轿厢及各层井道口预约资源。</summary>
    public void ReleaseHoistAll(string hoistId)
    {
        if (string.IsNullOrWhiteSpace(hoistId))
            return;

        var normalizedHoistId = hoistId.Trim().ToUpperInvariant();
        var shaftKey = ReservationResourceKey.HoistShaft(normalizedHoistId);
        var cabinKey = ReservationResourceKey.HoistCabin(normalizedHoistId);
        lock (_gate)
        {
            _reservations.Remove(shaftKey);
            _reservations.Remove(cabinKey);

            var accessKeys = _reservations.Keys
                .Where(k => k.Type == ReservationResourceType.HoistAccess
                    && string.Equals(k.HoistId, normalizedHoistId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in accessKeys)
                _reservations.Remove(key);
        }
    }

    /// <summary>按精确充电桩坐标 (Layer, Row, Column) 获取独占预约。</summary>
    public bool TryAcquireChargingStation(string deviceId, long? taskId, GridCoord stationCoord, out string? conflictKey)
    {
        conflictKey = null;
        var key = ReservationResourceKey.ChargingStation(stationCoord);

        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var existing)
                && !string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                conflictKey = key.ToKeyString();
                return false;
            }

            _reservations[key] = new ReservationEntry(
                key, deviceId, taskId, ReservationKind.Exclusive, StepDirection.None, _timeProvider.GetUtcNow());
            return true;
        }
    }

    /// <summary>释放指定设备在精确充电桩坐标上的独占预约。</summary>
    public void ReleaseChargingStation(string deviceId, GridCoord stationCoord)
    {
        var key = ReservationResourceKey.ChargingStation(stationCoord);
        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var entry)
                && string.Equals(entry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(key);
            }
        }
    }

    /// <summary>释放指定设备持有的全部充电桩独占预约。</summary>
    public void ReleaseChargingStationsForDevice(string deviceId)
    {
        ReleaseChargingStationsExcept(deviceId, keepCoord: null);
    }

    /// <summary>释放指定设备除 keepCoord 之外的全部充电桩独占预约。</summary>
    public void ReleaseChargingStationsExcept(string deviceId, GridCoord? keepCoord)
    {
        ReservationResourceKey? keepKey = keepCoord.HasValue
            ? ReservationResourceKey.ChargingStation(keepCoord.Value)
            : null;
        lock (_gate)
        {
            var keys = _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.ChargingStation
                    && string.Equals(e.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                    && (!keepKey.HasValue || e.Resource != keepKey.Value))
                .Select(e => e.Resource)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    /// <summary>检查精确充电桩坐标是否正被其他设备占用。</summary>
    public bool IsChargingStationOccupiedByOther(GridCoord stationCoord, string excludeDeviceId)
    {
        var key = ReservationResourceKey.ChargingStation(stationCoord);
        lock (_gate)
        {
            return _reservations.TryGetValue(key, out var entry)
                && !string.Equals(entry.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>获取指定输送线口的独占锁（同一任务可重入，不同任务互斥）。</summary>
    public bool TryAcquireConveyorPort(string conveyorId, string ownerDeviceId, long taskId, out string? conflictKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conveyorId);
        conflictKey = null;
        var key = ReservationResourceKey.ConveyorPort(conveyorId);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var existing))
            {
                if (existing.TaskId == taskId)
                {
                    _reservations[key] = existing with
                    {
                        DeviceId = ownerDeviceId,
                        AcquiredAt = now,
                    };
                    return true;
                }

                conflictKey = key.ToKeyString();
                return false;
            }

            _reservations[key] = new ReservationEntry(
                key, ownerDeviceId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            return true;
        }
    }

    /// <summary>释放指定输送线口独占锁；指定 expectedTaskId 时仅归属匹配才释放。</summary>
    public void ReleaseConveyorPort(string conveyorId, long? expectedTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(conveyorId))
            return;

        var key = ReservationResourceKey.ConveyorPort(conveyorId);
        lock (_gate)
        {
            if (!_reservations.TryGetValue(key, out var entry))
                return;

            if (expectedTaskId.HasValue && entry.TaskId != expectedTaskId.Value)
                return;

            _reservations.Remove(key);
        }
    }

    /// <summary>检查指定输送线口是否正被占用（可排除指定任务本身）。</summary>
    public bool IsConveyorPortOccupied(string conveyorId, long? excludeTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(conveyorId))
            return false;

        var key = ReservationResourceKey.ConveyorPort(conveyorId);
        lock (_gate)
        {
            if (!_reservations.TryGetValue(key, out var entry))
                return false;

            if (excludeTaskId.HasValue && entry.TaskId == excludeTaskId.Value)
                return false;

            return true;
        }
    }

    /// <summary>获取当前被占用的输送线接驳格坐标集合（可排除指定任务自身占用的输送线口）。</summary>
    public HashSet<GridCoord> GetOccupiedConveyorCoords(WcsGridTopology topology, long? excludeTaskId = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var result = new HashSet<GridCoord>();
        lock (_gate)
        {
            foreach (var entry in _reservations.Values)
            {
                if (entry.Resource.Type != ReservationResourceType.ConveyorPort)
                    continue;
                if (excludeTaskId.HasValue && entry.TaskId == excludeTaskId.Value)
                    continue;
                if (!string.IsNullOrWhiteSpace(entry.Resource.HoistId)
                    && topology.TryGetConveyorCoord(entry.Resource.HoistId, out var coord))
                {
                    result.Add(coord);
                }
            }
        }

        return result;
    }

    /// <summary>返回除指定设备自身外，当前被占用的精确充电桩坐标集合（供寻路避让）。</summary>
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

    /// <summary>返回其他设备当前持有的全部单元格坐标集合（含物理格与前瞻窗口格）。</summary>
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

    /// <summary>仅返回其他设备当前实际占用的物理格坐标集合（不含滑动窗口前瞻格）。</summary>
    public HashSet<GridCoord> GetPhysicalCellsByOthers(string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.Cell
                    && e.Kind == ReservationKind.Physical
                    && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(e => new GridCoord(e.Resource.Layer, e.Resource.Row, e.Resource.Column))
                .ToHashSet();
        }
    }

    /// <summary>查询当前占用或前瞻预约指定格坐标的设备编号（无占用返回 false）。</summary>
    public bool TryGetCellHolder(GridCoord coord, out string? deviceId)
    {
        var key = ReservationResourceKey.Cell(coord);
        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var entry))
            {
                deviceId = entry.DeviceId;
                return true;
            }

            deviceId = null;
            return false;
        }
    }

    /// <summary>判断指定设备当前是否持有移动前瞻窗口（Window）预约。</summary>
    public bool HasWindowReservation(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        lock (_gate)
        {
            return _reservations.Values.Any(e =>
                e.Resource.Type == ReservationResourceType.Cell
                && e.Kind == ReservationKind.Window
                && string.Equals(e.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>检查提升机轿厢是否空闲（或恰好被允许的指定设备预留）。</summary>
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

    /// <summary>检查指定提升机井道当前是否空闲（无任务持有井道锁）。</summary>
    public bool IsHoistShaftFree(string hoistId)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
            return !_reservations.ContainsKey(shaftKey);
    }

    /// <summary>释放指定设备持有的全部单元格占位与移动窗口预约。</summary>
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

    /// <summary>释放指定设备持有的非输送线口预约（如断线清理时保留 <see cref="ReservationResourceType.ConveyorPort"/> 业务锁）。</summary>
    public void ReleaseAllForDevice(string deviceId)
    {
        lock (_gate)
        {
            // ConveyorPort 独占锁归属业务生命周期（取货/确认搬离/任务失败/布局清空），不因输送线瞬断误清
            var keys = _reservations
                .Where(kv => kv.Key.Type != ReservationResourceType.ConveyorPort
                    && string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    /// <summary>清空全部内存空间预约（用于布局切换或全量重置）。</summary>
    public void ClearAll()
    {
        lock (_gate)
            _reservations.Clear();
    }

    /// <summary>导出当前活动空间预约的稳定排序只读快照。</summary>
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
