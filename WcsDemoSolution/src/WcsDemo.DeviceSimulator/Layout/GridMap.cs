using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>展开后的网格图：单元类型、四向联通与同层 BFS 寻路。</summary>
public sealed class GridMap
{
    private readonly IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> _cells;

    /// <summary>使用已校验并展开的网格单元构建运行时只读网格图。</summary>
    public GridMap(
        int rows,
        int columns,
        int layers,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells)
    {
        Rows = rows;
        Columns = columns;
        Layers = layers;
        _cells = cells;
        ChargingStations = _cells.Values
            .Where(c => c.Type == GridCellType.ChargingStation)
            .Select(c => new ChargingStationSpec(c.Position.Layer, c.Position.Column, c.Position.Row))
            .OrderBy(s => s.Layer).ThenBy(s => s.Row).ThenBy(s => s.Column)
            .ToArray();
        ConveyorCells = _cells.Values
            .Where(c => c.Type == GridCellType.Conveyor)
            .Select(c => c.Position)
            .OrderBy(p => p.Layer).ThenBy(p => p.Row).ThenBy(p => p.Column)
            .ToArray();
    }

    /// <summary>总排数。</summary>
    public int Rows { get; }

    /// <summary>总列数。</summary>
    public int Columns { get; }

    /// <summary>总层数。</summary>
    public int Layers { get; }

    /// <summary>全部充电桩坐标（按层、排、列升序）。</summary>
    public IReadOnlyList<ChargingStationSpec> ChargingStations { get; }

    /// <summary>全部输送线格坐标（按层、排、列升序）。</summary>
    public IReadOnlyList<Position> ConveyorCells { get; }

    /// <summary>判断指定 1-based 坐标是否在网格内。</summary>
    public bool Contains(int layer, int row, int column) =>
        _cells.ContainsKey((layer, row, column));

    /// <summary>获取指定坐标的网格单元。</summary>
    public GridCell Get(int layer, int row, int column) => _cells[(layer, row, column)];

    /// <summary>枚举网格中全部单元。</summary>
    public IEnumerable<GridCell> EnumerateCells() => _cells.Values;

    /// <summary>判断指定坐标是否为货架库位格。</summary>
    public bool IsLocation(int layer, int row, int column) =>
        Get(layer, row, column).Type == GridCellType.Location;

    /// <summary>判断指定坐标是否为提升机井道口格。</summary>
    public bool IsHoistAccess(int layer, int row, int column) =>
        Get(layer, row, column).Type == GridCellType.HoistAccess;

    /// <summary>判断指定坐标是否在网且为输送线格。</summary>
    public bool IsConveyor(Position position) =>
        Contains(position.Layer, position.Row, position.Column)
        && Get(position.Layer, position.Row, position.Column).Type == GridCellType.Conveyor;

    /// <summary>判断两格是否同层且联通（双向校验已在布局阶段完成）。</summary>
    public bool CanMove(Position from, Position to)
    {
        if (from.Layer != to.Layer || !Contains(from.Layer, from.Row, from.Column)
            || !Contains(to.Layer, to.Row, to.Column))
            return false;

        var (direction, opposite) = DirectionTo(from, to);
        return direction is not null
               && Get(from.Layer, from.Row, from.Column).Connections
                   .HasFlag(ToConnection(direction.Value))
               && Get(to.Layer, to.Row, to.Column).Connections
                   .HasFlag(ToConnection(opposite!.Value));
    }

    /// <summary>同层 BFS 最短路；返回包含起终点的格序列，无路返回 null。</summary>
    public IReadOnlyList<Position>? FindPath(
        Position from,
        Position to,
        Func<Position, bool>? blocked = null)
    {
        if (from.Layer != to.Layer
            || !Contains(from.Layer, from.Row, from.Column)
            || !Contains(to.Layer, to.Row, to.Column))
            return null;
        if (from == to)
            return new[] { from };

        var queue = new Queue<Position>();
        var visited = new HashSet<Position> { from };
        var parent = new Dictionary<Position, Position>();
        queue.Enqueue(from);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in Neighbors(current))
            {
                if (visited.Contains(next) || blocked?.Invoke(next) == true)
                    continue;

                visited.Add(next);
                parent[next] = current;

                if (next == to)
                {
                    var path = new List<Position> { next };
                    while (path[^1] != from)
                        path.Add(parent[path[^1]]);
                    path.Reverse();
                    return path;
                }

                queue.Enqueue(next);
            }
        }

        return null;
    }

    /// <summary>
    /// 空车视角跨层 BFS（经同一井道 HoistAccess 跨层连通）：返回从起点集合出发可达的所有位置。
    /// 同层移动进入 HoistAccess 后仅允许垂直跃迁至其他层配对井道口，禁止同层横向借道穿出；
    /// 垂直跃迁落至目标层 HoistAccess 后方可走出至目标层非 HoistAccess 邻格。
    /// </summary>
    internal HashSet<Position> GetReachableAcrossLayers(IReadOnlyList<Position> starts)
    {
        var visited = new HashSet<Position>();
        if (starts.Count == 0)
            return visited;

        var queue = new Queue<(Position Pos, bool CanExitHorizontally)>();
        foreach (var start in starts)
        {
            if (Contains(start.Layer, start.Row, start.Column) && visited.Add(start))
                queue.Enqueue((start, true));
        }

        while (queue.Count > 0)
        {
            var (current, canExitHorizontally) = queue.Dequeue();
            var currentIsHoist = IsHoistAccess(current.Layer, current.Row, current.Column);

            if (canExitHorizontally)
            {
                foreach (var next in Neighbors(current))
                {
                    var nextIsHoist = IsHoistAccess(next.Layer, next.Row, next.Column);
                    // 刚垂直到达某层井道口时，禁止再同层横向跨入相邻井道口，防止未进梯即横向穿过双井道
                    if (currentIsHoist && nextIsHoist)
                        continue;

                    // 若本步横向驶入井道口（nextIsHoist=true），标记 CanExitHorizontally=false 禁止继续同层借道穿出，必须走垂直跃迁
                    if (visited.Add(next))
                        queue.Enqueue((next, !nextIsHoist));
                }
            }

            if (currentIsHoist)
            {
                for (var otherLayer = 1; otherLayer <= Layers; otherLayer++)
                {
                    if (otherLayer == current.Layer)
                        continue;

                    var liftTarget = new Position(current.Row, current.Column, otherLayer);
                    if (Contains(otherLayer, current.Row, current.Column)
                        && IsHoistAccess(otherLayer, current.Row, current.Column)
                        && visited.Add(liftTarget))
                    {
                        // 垂直跃迁到达目标层井道口后，允许向目标层非井道口邻格驶出
                        queue.Enqueue((liftTarget, true));
                    }
                }
            }
        }

        return visited;
    }

    private IEnumerable<Position> Neighbors(Position position)
    {
        var cell = Get(position.Layer, position.Row, position.Column);
        foreach (var (direction, rowOffset, columnOffset) in Offsets)
        {
            if (!cell.Connections.HasFlag(ToConnection(direction)))
                continue;

            var row = position.Row + rowOffset;
            var column = position.Column + columnOffset;
            if (Contains(position.Layer, row, column))
                yield return new Position(row, column, position.Layer);
        }
    }

    /// <summary>四向网格邻接偏移表（与网格行/列坐标系一致）。</summary>
    internal static readonly (GridDirection Direction, int RowOffset, int ColumnOffset)[] Offsets =
    [
        (GridDirection.North, -1, 0),
        (GridDirection.East, 0, 1),
        (GridDirection.South, 1, 0),
        (GridDirection.West, 0, -1),
    ];

    /// <summary>单个方向转为联通标志位。</summary>
    internal static GridConnection ToConnection(GridDirection direction) => direction switch
    {
        GridDirection.North => GridConnection.North,
        GridDirection.East => GridConnection.East,
        GridDirection.South => GridConnection.South,
        GridDirection.West => GridConnection.West,
        _ => GridConnection.None,
    };

    /// <summary>计算相邻两格间的正向与反向方向；非四向紧邻格时返回 <c>(null, null)</c>。</summary>
    internal static (GridDirection? Direction, GridDirection? Opposite) DirectionTo(Position from, Position to)
    {
        if (to.Row == from.Row - 1 && to.Column == from.Column)
            return (GridDirection.North, GridDirection.South);
        if (to.Row == from.Row + 1 && to.Column == from.Column)
            return (GridDirection.South, GridDirection.North);
        if (to.Column == from.Column + 1 && to.Row == from.Row)
            return (GridDirection.East, GridDirection.West);
        if (to.Column == from.Column - 1 && to.Row == from.Row)
            return (GridDirection.West, GridDirection.East);
        return (null, null);
    }
}
