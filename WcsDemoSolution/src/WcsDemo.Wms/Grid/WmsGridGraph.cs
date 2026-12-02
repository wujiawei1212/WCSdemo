using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Grid;

/// <summary>统一库位编码定义。</summary>
public static class LocationCode
{
    public static string Format(int row, int column, int layer) =>
        $"R{row}-C{column:D2}-L{layer:D2}";
}

/// <summary>三维网格坐标（层、排、列）。</summary>
public readonly record struct GridCoord(int Layer, int Row, int Column);

/// <summary>WMS 侧内存网格拓扑：用于可达性校验与 0-1 BFS 清障规划。</summary>
public sealed class WmsGridGraph
{
    private readonly Dictionary<GridCoord, GridCell> _cells;
    private readonly Dictionary<GridCoord, long> _locationIdByCoord;
    private readonly Dictionary<GridCoord, long> _bufferIdByCoord;
    private readonly Dictionary<int, List<GridCoord>> _hoistAccessByLayer;
    private readonly Dictionary<int, List<GridCoord>> _conveyorByLayer;
    private readonly List<GridCoord> _allConveyors;
    private readonly HashSet<GridCoord> _conveyorSet;

    private WmsGridGraph(
        int rows,
        int columns,
        int layers,
        Dictionary<GridCoord, GridCell> cells,
        Dictionary<GridCoord, long> locationIdByCoord,
        Dictionary<GridCoord, long> bufferIdByCoord,
        Dictionary<int, List<GridCoord>> hoistAccessByLayer,
        Dictionary<int, List<GridCoord>> conveyorByLayer,
        List<GridCoord> allConveyors,
        HashSet<GridCoord> conveyorSet)
    {
        Rows = rows;
        Columns = columns;
        Layers = layers;
        _cells = cells;
        _locationIdByCoord = locationIdByCoord;
        _bufferIdByCoord = bufferIdByCoord;
        _hoistAccessByLayer = hoistAccessByLayer;
        _conveyorByLayer = conveyorByLayer;
        _allConveyors = allConveyors;
        _conveyorSet = conveyorSet;
    }

    public int Rows { get; }

    public int Columns { get; }

    public int Layers { get; }

    /// <summary>从仓库、网格单元、库位与缓冲位集合构建内存拓扑图。</summary>
    public static WmsGridGraph Build(
        Warehouse warehouse,
        IEnumerable<GridCell> cells,
        IEnumerable<Location> locations,
        IEnumerable<BufferPosition> buffers)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(buffers);

        var cellMap = cells.ToDictionary(c => new GridCoord(c.Layer, c.Row, c.Column));
        var locMap = locations.ToDictionary(l => new GridCoord(l.Layer, l.Row, l.Column), l => l.Id);
        var bufMap = buffers.ToDictionary(b => new GridCoord(b.Layer, b.Row, b.Column), b => b.Id);
        var hoistMap = cellMap.Values
            .Where(c => c.Kind == GridCellKind.HoistAccess)
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .GroupBy(c => c.Layer)
            .ToDictionary(
                g => g.Key,
                g => g.Select(c => new GridCoord(c.Layer, c.Row, c.Column)).ToList());

        var allConveyors = cellMap.Values
            .Where(c => c.Kind == GridCellKind.Conveyor)
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column))
            .ToList();
        var conveyorByLayer = allConveyors
            .GroupBy(c => c.Layer)
            .ToDictionary(g => g.Key, g => g.ToList());
        var conveyorSet = allConveyors.ToHashSet();

        return new WmsGridGraph(
            warehouse.Rows,
            warehouse.Columns,
            warehouse.Layers,
            cellMap,
            locMap,
            bufMap,
            hoistMap,
            conveyorByLayer,
            allConveyors,
            conveyorSet);
    }

    public IReadOnlyList<GridCoord> GetHoistAccessCoords(int layer) =>
        _hoistAccessByLayer.TryGetValue(layer, out var list) ? list : [];

    /// <summary>获取指定层的输送线格坐标列表。</summary>
    public IReadOnlyList<GridCoord> GetConveyorCoords(int layer) =>
        _conveyorByLayer.TryGetValue(layer, out var list) ? list : [];

    /// <summary>获取全仓所有输送线格坐标列表。</summary>
    public IReadOnlyList<GridCoord> GetAllConveyorCoords() => _allConveyors;

    /// <summary>判断指定坐标是否为输送线格。</summary>
    public bool IsConveyorCell(GridCoord coord) => _conveyorSet.Contains(coord);

    /// <summary>判断指定坐标是否为提升机井道口格。</summary>
    public bool IsHoistAccess(GridCoord coord) =>
        _cells.TryGetValue(coord, out var cell) && cell.Kind == GridCellKind.HoistAccess;

    public bool TryGetLocationId(GridCoord coord, out long locationId) =>
        _locationIdByCoord.TryGetValue(coord, out locationId);

    public bool TryGetBufferId(GridCoord coord, out long bufferId) =>
        _bufferIdByCoord.TryGetValue(coord, out bufferId);

    public IEnumerable<GridCoord> GetNeighbors(GridCoord coord)
    {
        if (!_cells.TryGetValue(coord, out var cell))
            yield break;

        if (cell.Connectivity.HasFlag(GridDirection.North))
        {
            var n = coord with { Row = coord.Row - 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.East))
        {
            var n = coord with { Column = coord.Column + 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.South))
        {
            var n = coord with { Row = coord.Row + 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.West))
        {
            var n = coord with { Column = coord.Column - 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
    }

    /// <summary>空车视角（不避让有货库位）BFS 寻路，用于布局可达校验与清障车前往阻挡格校验；永不借道同层 HoistAccess。</summary>
    public bool CanEmptyShuttleReach(
        IReadOnlyList<GridCoord> starts,
        GridCoord target,
        bool allowHoistAccessGoal = false)
    {
        if (starts.Count == 0 || !_cells.ContainsKey(target))
            return false;
        if (!allowHoistAccessGoal && IsHoistAccess(target))
            return false;

        var visited = new HashSet<GridCoord>();
        var queue = new Queue<GridCoord>();
        foreach (var start in starts)
        {
            if (!_cells.ContainsKey(start))
                continue;
            if (start == target)
                return true;
            if (visited.Add(start))
                queue.Enqueue(start);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in GetNeighbors(current))
            {
                if (next != target && IsHoistAccess(next))
                    continue;
                if (next == target && !allowHoistAccessGoal && IsHoistAccess(next))
                    continue;
                if (next == target)
                    return true;
                if (visited.Add(next))
                    queue.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>空车视角（不避让有货库位）同层 BFS 最短步数；坐标不存在或不可达时返回 null；永不借道同层 HoistAccess。</summary>
    public int? FindEmptyShuttleDistance(
        GridCoord start,
        GridCoord target,
        bool allowHoistAccessGoal = false)
    {
        if (start.Layer != target.Layer || !_cells.ContainsKey(start) || !_cells.ContainsKey(target))
            return null;
        if (!allowHoistAccessGoal && IsHoistAccess(target))
            return null;
        if (start == target)
            return 0;

        var visited = new HashSet<GridCoord> { start };
        var queue = new Queue<(GridCoord Coord, int Dist)>();
        queue.Enqueue((start, 0));

        while (queue.Count > 0)
        {
            var (current, dist) = queue.Dequeue();
            var nextDist = dist + 1;
            foreach (var next in GetNeighbors(current))
            {
                if (next != target && IsHoistAccess(next))
                    continue;
                if (next == target && !allowHoistAccessGoal && IsHoistAccess(next))
                    continue;
                if (next == target)
                    return nextDist;
                if (visited.Add(next))
                    queue.Enqueue((next, nextDist));
            }
        }

        return null;
    }

    /// <summary>
    /// 空车视角跨层 BFS（经 HoistAccess 跨层跳跃）：返回从 <paramref name="starts"/> 出发可到达的全部网格坐标集合。
    /// 同层移动进入 HoistAccess 后仅允许垂直跃迁至其他层配对井道口，禁止同层横向借道穿出；
    /// 垂直跃迁落至目标层 HoistAccess 后方可走出至目标层非 HoistAccess 邻格。
    /// </summary>
    public HashSet<GridCoord> GetEmptyShuttleReachableAcrossLayers(IReadOnlyList<GridCoord> starts)
    {
        var visited = new HashSet<GridCoord>();
        if (starts.Count == 0)
            return visited;

        var queue = new Queue<(GridCoord Coord, bool CanExitHorizontally)>();
        foreach (var start in starts)
        {
            if (_cells.ContainsKey(start) && visited.Add(start))
                queue.Enqueue((start, true));
        }

        while (queue.Count > 0)
        {
            var (current, canExitHorizontally) = queue.Dequeue();
            var currentIsHoist = IsHoistAccess(current);

            if (canExitHorizontally)
            {
                foreach (var next in GetNeighbors(current))
                {
                    var nextIsHoist = IsHoistAccess(next);
                    if (currentIsHoist && nextIsHoist)
                        continue;

                    if (visited.Add(next))
                        queue.Enqueue((next, !nextIsHoist));
                }
            }

            if (currentIsHoist)
            {
                for (var layer = 1; layer <= Layers; layer++)
                {
                    if (layer == current.Layer)
                        continue;

                    var liftTarget = new GridCoord(layer, current.Row, current.Column);
                    if (IsHoistAccess(liftTarget) && visited.Add(liftTarget))
                    {
                        queue.Enqueue((liftTarget, true));
                    }
                }
            }
        }

        return visited;
    }

    /// <summary>
    /// 0-1 BFS：计算载货穿梭车从 <paramref name="starts"/> 到 <paramref name="target"/>
    /// 最少需要清除的阻挡库位（按从起点到终点顺序返回 LocationId）。
    /// 起点与终点自身不计为阻挡；有货缓冲位作为中间格时不可穿越；同层永不借道 HoistAccess；返回 null 表示拓扑不可达。
    /// </summary>
    public IReadOnlyList<long>? FindMinBlockerChain(
        IReadOnlyList<GridCoord> starts,
        GridCoord target,
        IReadOnlySet<long> blockedLocationIds,
        IReadOnlySet<long> blockedBufferIds,
        bool allowHoistAccessGoal = false)
    {
        if (starts.Count == 0 || !_cells.ContainsKey(target))
            return null;
        if (!allowHoistAccessGoal && IsHoistAccess(target))
            return null;

        var dist = new Dictionary<GridCoord, int>();
        var parent = new Dictionary<GridCoord, GridCoord>();
        var deque = new LinkedList<GridCoord>();

        foreach (var start in starts)
        {
            if (!_cells.ContainsKey(start) || dist.ContainsKey(start))
                continue;
            if (start != target && blockedBufferIds.Contains(GetBufferOrZero(start)))
                continue;

            dist[start] = 0;
            deque.AddFirst(start);
        }

        while (deque.Count > 0)
        {
            var current = deque.First!.Value;
            deque.RemoveFirst();
            var currentDist = dist[current];

            if (current == target)
                return ReconstructBlockers(target, parent, blockedLocationIds);

            foreach (var next in GetNeighbors(current))
            {
                if (next != target && IsHoistAccess(next))
                    continue;
                if (next == target && !allowHoistAccessGoal && IsHoistAccess(next))
                    continue;
                if (next != target && blockedBufferIds.Contains(GetBufferOrZero(next)))
                    continue;

                var stepCost = next != target && IsBlockedLocation(next, blockedLocationIds) ? 1 : 0;
                var candidate = currentDist + stepCost;
                if (dist.TryGetValue(next, out var prevDist) && prevDist <= candidate)
                    continue;

                dist[next] = candidate;
                parent[next] = current;
                if (stepCost == 0)
                    deque.AddFirst(next);
                else
                    deque.AddLast(next);
            }
        }

        return null;
    }

    private long GetBufferOrZero(GridCoord coord) =>
        _bufferIdByCoord.TryGetValue(coord, out var id) ? id : 0;

    private bool IsBlockedLocation(GridCoord coord, IReadOnlySet<long> blockedLocationIds) =>
        _locationIdByCoord.TryGetValue(coord, out var locId) && blockedLocationIds.Contains(locId);

    private IReadOnlyList<long> ReconstructBlockers(
        GridCoord target,
        IReadOnlyDictionary<GridCoord, GridCoord> parent,
        IReadOnlySet<long> blockedLocationIds)
    {
        var path = new List<GridCoord>();
        var cursor = target;
        path.Add(cursor);
        while (parent.TryGetValue(cursor, out var prev))
        {
            cursor = prev;
            path.Add(cursor);
        }

        path.Reverse();

        var blockers = new List<long>();
        // 跳过起点 (i == 0) 与终点 (coord == target)，仅统计中间经过的阻挡库位
        for (var i = 1; i < path.Count; i++)
        {
            var coord = path[i];
            if (coord == target)
                continue;
            if (_locationIdByCoord.TryGetValue(coord, out var locId) && blockedLocationIds.Contains(locId))
                blockers.Add(locId);
        }

        return blockers;
    }
}
