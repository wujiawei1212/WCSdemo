using System.Text.RegularExpressions;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Topology;

/// <summary>三维网格坐标（层、排、列，从 1 开始）。</summary>
public readonly record struct GridCoord(int Layer, int Row, int Column)
{
    /// <summary>格式化为易读的三维坐标字符串（如 <c>L1-R2-C03</c>）。</summary>
    public override string ToString() => $"L{Layer}-R{Row}-C{Column}";
}

/// <summary>单步移动方向。</summary>
public enum StepDirection
{
    /// <summary>无方向或跨层位移。</summary>
    None = 0,
    /// <summary>向北（Row 减 1）。</summary>
    North = 1,
    /// <summary>向东（Column 加 1）。</summary>
    East = 2,
    /// <summary>向南（Row 加 1）。</summary>
    South = 3,
    /// <summary>向西（Column 减 1）。</summary>
    West = 4,
}

/// <summary>移动方向辅助扩展方法。</summary>
public static class StepDirectionExtensions
{
    /// <summary>返回相反方向，用于空间预约中的迎面相向冲突检测。</summary>
    public static StepDirection Opposite(this StepDirection direction) => direction switch
    {
        StepDirection.North => StepDirection.South,
        StepDirection.South => StepDirection.North,
        StepDirection.East => StepDirection.West,
        StepDirection.West => StepDirection.East,
        _ => StepDirection.None,
    };
}

/// <summary>WCS 运行时只读网格拓扑快照（布局版本、四向联通、设备与特殊格索引）。</summary>
public sealed partial class WcsGridTopology
{
    private readonly Dictionary<GridCoord, GridCell> _cells;
    private readonly Dictionary<string, GridCoord> _codeToCoord;
    private readonly Dictionary<(string HoistId, int Layer), GridCoord> _hoistAccessByHoistLayer;
    private readonly Dictionary<GridCoord, string> _coordToHoistId;
    private readonly Dictionary<int, List<ChargingStation>> _chargingStationsByLayer;
    private readonly Dictionary<GridCoord, ChargingStation> _chargingStationByCoord;
    private readonly Dictionary<string, GridCoord> _conveyorIdToCoord;
    private readonly Dictionary<GridCoord, DeviceInstance> _coordToConveyor;
    private readonly Dictionary<int, List<BufferPosition>> _buffersByLayer;
    private readonly IReadOnlyList<DeviceInstance> _devices;

    private WcsGridTopology(
        long layoutVersionId,
        int layoutVersionNumber,
        int rows,
        int columns,
        int layers,
        Dictionary<GridCoord, GridCell> cells,
        Dictionary<string, GridCoord> codeToCoord,
        Dictionary<(string HoistId, int Layer), GridCoord> hoistAccessByHoistLayer,
        Dictionary<GridCoord, string> coordToHoistId,
        Dictionary<int, List<ChargingStation>> chargingStationsByLayer,
        Dictionary<GridCoord, ChargingStation> chargingStationByCoord,
        Dictionary<string, GridCoord> conveyorIdToCoord,
        Dictionary<GridCoord, DeviceInstance> coordToConveyor,
        Dictionary<int, List<BufferPosition>> buffersByLayer,
        IReadOnlyList<DeviceInstance> devices)
    {
        LayoutVersionId = layoutVersionId;
        LayoutVersionNumber = layoutVersionNumber;
        Rows = rows;
        Columns = columns;
        Layers = layers;
        _cells = cells;
        _codeToCoord = codeToCoord;
        _hoistAccessByHoistLayer = hoistAccessByHoistLayer;
        _coordToHoistId = coordToHoistId;
        _chargingStationsByLayer = chargingStationsByLayer;
        _chargingStationByCoord = chargingStationByCoord;
        _conveyorIdToCoord = conveyorIdToCoord;
        _coordToConveyor = coordToConveyor;
        _buffersByLayer = buffersByLayer;
        _devices = devices;
    }

    /// <summary>当前布局版本主键。</summary>
    public long LayoutVersionId { get; }

    /// <summary>当前布局版本号。</summary>
    public int LayoutVersionNumber { get; }

    /// <summary>仓库网格总排数。</summary>
    public int Rows { get; }

    /// <summary>仓库网格总列数。</summary>
    public int Columns { get; }

    /// <summary>仓库网格总层数。</summary>
    public int Layers { get; }

    /// <summary>从持久化仓库与布局实体构建运行时只读拓扑索引。</summary>
    public static WcsGridTopology Build(
        Warehouse warehouse,
        LayoutVersion version,
        IEnumerable<GridCell> cells,
        IEnumerable<DeviceInstance> devices,
        IEnumerable<ChargingStation> chargingStations,
        IEnumerable<BufferPosition> buffers)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(chargingStations);
        ArgumentNullException.ThrowIfNull(buffers);

        var cellMap = cells.ToDictionary(c => new GridCoord(c.Layer, c.Row, c.Column));
        var deviceList = devices.OrderBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase).ToList();
        var stationList = chargingStations.ToList();
        var bufferList = buffers.ToList();

        var codeMap = new Dictionary<string, GridCoord>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in cellMap.Values)
        {
            if (cell.Kind == GridCellKind.Location)
                codeMap[FormatLocationCode(cell.Row, cell.Column, cell.Layer)] = new GridCoord(cell.Layer, cell.Row, cell.Column);
        }

        var stationsByLayer = new Dictionary<int, List<ChargingStation>>();
        var stationByCoord = new Dictionary<GridCoord, ChargingStation>();
        foreach (var station in stationList
            .OrderBy(s => s.Layer)
            .ThenBy(s => s.Row)
            .ThenBy(s => s.Column)
            .ThenBy(s => s.Code, StringComparer.Ordinal))
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!stationByCoord.TryAdd(coord, station))
                continue;

            if (!stationsByLayer.TryGetValue(station.Layer, out var list))
            {
                list = [];
                stationsByLayer[station.Layer] = list;
            }
            list.Add(station);
            codeMap[station.Code] = coord;
        }

        // 若未单独提供全部 ChargingStations 记录，则从 GridCell 兜底补齐同层各充电桩
        foreach (var cell in cellMap.Values
            .Where(c => c.Kind == GridCellKind.ChargingStation)
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column))
        {
            var coord = new GridCoord(cell.Layer, cell.Row, cell.Column);
            if (!stationByCoord.ContainsKey(coord))
            {
                var fallbackCode = $"CHG-L{cell.Layer}-R{cell.Row}-C{cell.Column}";
                var fallback = new ChargingStation(version.Id, fallbackCode, cell.Layer, cell.Row, cell.Column);
                stationByCoord[coord] = fallback;
                if (!stationsByLayer.TryGetValue(cell.Layer, out var list))
                {
                    list = [];
                    stationsByLayer[cell.Layer] = list;
                }
                list.Add(fallback);
                codeMap[fallbackCode] = coord;
            }
        }

        foreach (var list in stationsByLayer.Values)
        {
            list.Sort((a, b) =>
            {
                var rowCmp = a.Row.CompareTo(b.Row);
                if (rowCmp != 0) return rowCmp;
                var colCmp = a.Column.CompareTo(b.Column);
                if (colCmp != 0) return colCmp;
                return string.Compare(a.Code, b.Code, StringComparison.Ordinal);
            });
        }

        var buffersByLayer = new Dictionary<int, List<BufferPosition>>();
        foreach (var buffer in bufferList)
        {
            var coord = new GridCoord(buffer.Layer, buffer.Row, buffer.Column);
            codeMap[buffer.Code] = coord;
            if (!buffersByLayer.TryGetValue(buffer.Layer, out var list))
            {
                list = [];
                buffersByLayer[buffer.Layer] = list;
            }
            list.Add(buffer);
        }

        var conveyorIdToCoord = new Dictionary<string, GridCoord>(StringComparer.OrdinalIgnoreCase);
        var coordToConveyor = new Dictionary<GridCoord, DeviceInstance>();
        foreach (var conveyor in deviceList.Where(d => d.Kind == DeviceKind.Conveyor))
        {
            var coord = new GridCoord(conveyor.Layer, conveyor.Row, conveyor.Column);
            if (!cellMap.ContainsKey(coord))
                continue;

            conveyorIdToCoord[conveyor.DeviceId] = coord;
            coordToConveyor[coord] = conveyor;
            codeMap[conveyor.DeviceId] = coord;
        }

        var hoistAccessMap = new Dictionary<(string HoistId, int Layer), GridCoord>();
        var coordToHoistId = new Dictionary<GridCoord, string>();
        var lifts = deviceList.Where(d => d.Kind == DeviceKind.Lift).ToList();
        foreach (var lift in lifts)
        {
            for (var layer = 1; layer <= warehouse.Layers; layer++)
            {
                var coord = new GridCoord(layer, lift.Row, lift.Column);
                // 仅登记格类型为 HoistAccess 的楼层，避免未开井道口的楼层被误当作可乘梯停靠层
                if (cellMap.TryGetValue(coord, out var cell) && cell.Kind == GridCellKind.HoistAccess)
                {
                    hoistAccessMap[(lift.DeviceId, layer)] = coord;
                    coordToHoistId[coord] = lift.DeviceId;
                }
            }
        }

        return new WcsGridTopology(
            version.Id,
            version.VersionNumber,
            warehouse.Rows,
            warehouse.Columns,
            warehouse.Layers,
            cellMap,
            codeMap,
            hoistAccessMap,
            coordToHoistId,
            stationsByLayer,
            stationByCoord,
            conveyorIdToCoord,
            coordToConveyor,
            buffersByLayer,
            deviceList);
    }

    /// <summary>按排、列、层格式化标准库位编码（<c>R{row}-C{col:D2}-L{layer:D2}</c>）。</summary>
    public static string FormatLocationCode(int row, int column, int layer) =>
        $"R{row}-C{column:D2}-L{layer:D2}";

    /// <summary>判断坐标是否在当前布局有效网格内。</summary>
    public bool Contains(GridCoord coord) => _cells.ContainsKey(coord);

    /// <summary>尝试按坐标读取网格单元定义。</summary>
    public bool TryGetCell(GridCoord coord, out GridCell cell) =>
        _cells.TryGetValue(coord, out cell!);

    /// <summary>按网格单元四向联通掩码返回同层直接相邻的可通行格。</summary>
    public IEnumerable<GridCoord> GetNeighbors(GridCoord coord)
    {
        if (!_cells.TryGetValue(coord, out var cell))
            yield break;

        if (cell.Connectivity.HasFlag(GridDirection.North))
        {
            var next = coord with { Row = coord.Row - 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.East))
        {
            var next = coord with { Column = coord.Column + 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.South))
        {
            var next = coord with { Row = coord.Row + 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.West))
        {
            var next = coord with { Column = coord.Column - 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
    }

    /// <summary>计算两个同层正交相邻格之间的单步方向；非相邻或跨层返回 <see cref="StepDirection.None"/>。</summary>
    public static StepDirection GetDirection(GridCoord from, GridCoord to)
    {
        if (from.Layer != to.Layer)
            return StepDirection.None;
        if (to.Row == from.Row - 1 && to.Column == from.Column)
            return StepDirection.North;
        if (to.Row == from.Row + 1 && to.Column == from.Column)
            return StepDirection.South;
        if (to.Column == from.Column + 1 && to.Row == from.Row)
            return StepDirection.East;
        if (to.Column == from.Column - 1 && to.Row == from.Row)
            return StepDirection.West;
        return StepDirection.None;
    }

    /// <summary>将库位、充电桩、缓冲位、输送线编号或标准坐标编码解析为三维网格坐标。</summary>
    public bool TryResolveCode(string code, out GridCoord coord)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            coord = default;
            return false;
        }

        if (_codeToCoord.TryGetValue(code.Trim(), out coord))
            return true;

        // 兜底按 R{row}-C{col}-L{layer} 正则解析（支持直接指定非库位格坐标，如待命格或让道格）
        var match = LocationCodeRegex().Match(code.Trim());
        if (match.Success
            && int.TryParse(match.Groups[1].Value, out var row)
            && int.TryParse(match.Groups[2].Value, out var col)
            && int.TryParse(match.Groups[3].Value, out var layer))
        {
            var parsed = new GridCoord(layer, row, col);
            if (_cells.ContainsKey(parsed))
            {
                coord = parsed;
                return true;
            }
        }

        coord = default;
        return false;
    }

    /// <summary>获取指定提升机在指定楼层的井道口坐标（无井道口返回 null）。</summary>
    public GridCoord? GetHoistAccess(string hoistId, int layer) =>
        _hoistAccessByHoistLayer.TryGetValue((hoistId, layer), out var coord) ? coord : null;

    /// <summary>判断指定网格坐标是否为提升机井道格。</summary>
    public bool IsHoistAccess(GridCoord coord) =>
        _cells.TryGetValue(coord, out var cell) && cell.Kind == GridCellKind.HoistAccess;

    /// <summary>返回指定提升机在指定层与井道格双向联通的全部非井道外侧等候/出梯格（按行列稳定排序）。</summary>
    public IReadOnlyList<GridCoord> GetHoistWaitingCells(string hoistId, int layer)
    {
        var access = GetHoistAccess(hoistId, layer);
        if (!access.HasValue)
            return [];

        var accessCoord = access.Value;
        // 要求井道格与外侧格之间双向联通，避免仅单向可达的邻居格导致进得去出不来或反之
        return GetNeighbors(accessCoord)
            .Where(n => !IsHoistAccess(n) && GetNeighbors(n).Contains(accessCoord))
            .OrderBy(n => n.Row)
            .ThenBy(n => n.Column)
            .ToArray();
    }

    /// <summary>尝试查询指定井道格坐标归属的提升机设备编号。</summary>
    public bool TryGetHoistIdAt(GridCoord coord, out string hoistId) =>
        _coordToHoistId.TryGetValue(coord, out hoistId!);

    /// <summary>返回当前布局下全部提升机设备编号列表。</summary>
    public IReadOnlyList<string> GetHoistIds() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).Select(d => d.DeviceId).ToArray();

    /// <summary>返回指定楼层的全部充电桩（已按排、列、编码稳定排序）。</summary>
    public IReadOnlyList<ChargingStation> GetChargingStations(int layer) =>
        _chargingStationsByLayer.TryGetValue(layer, out var stations) ? stations : [];

    /// <summary>返回全仓按层、排、列稳定排序的充电桩只读列表。</summary>
    public IReadOnlyList<ChargingStation> GetAllChargingStations() =>
        _chargingStationsByLayer
            .OrderBy(kv => kv.Key)
            .SelectMany(kv => kv.Value)
            .ToArray();

    /// <summary>返回指定楼层按排、列稳定排序的网格单元只读列表。</summary>
    public IReadOnlyList<GridCell> GetCellsOnLayer(int layer) =>
        _cells.Values
            .Where(c => c.Layer == layer)
            .OrderBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToArray();

    /// <summary>尝试按坐标获取充电桩定义。</summary>
    public ChargingStation? TryGetChargingStationAt(GridCoord coord) =>
        _chargingStationByCoord.TryGetValue(coord, out var station) ? station : null;

    /// <summary>判断指定坐标是否为充电桩。</summary>
    public bool IsChargingStation(GridCoord coord) =>
        _chargingStationByCoord.ContainsKey(coord);

    /// <summary>尝试根据输送线设备编号查询其所在网格坐标。</summary>
    public bool TryGetConveyorCoord(string deviceId, out GridCoord coord)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            coord = default;
            return false;
        }

        return _conveyorIdToCoord.TryGetValue(deviceId.Trim(), out coord);
    }

    /// <summary>尝试按坐标获取输送线设备实例。</summary>
    public DeviceInstance? TryGetConveyorAt(GridCoord coord) =>
        _coordToConveyor.TryGetValue(coord, out var conveyor) ? conveyor : null;

    /// <summary>返回指定楼层的全部暂存缓冲位。</summary>
    public IReadOnlyList<BufferPosition> GetBuffersOnLayer(int layer) =>
        _buffersByLayer.TryGetValue(layer, out var list) ? list : [];

    /// <summary>返回当前布局下按设备编号排序的全部设备定义。</summary>
    public IReadOnlyList<DeviceInstance> GetDevices() => _devices;

    /// <summary>返回当前布局下全部穿梭车设备定义。</summary>
    public IReadOnlyList<DeviceInstance> GetShuttles() =>
        _devices.Where(d => d.Kind == DeviceKind.Shuttle).ToArray();

    /// <summary>返回当前布局下全部提升机设备定义。</summary>
    public IReadOnlyList<DeviceInstance> GetLifts() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).ToArray();

    /// <summary>返回当前布局下全部输送线设备定义。</summary>
    public IReadOnlyList<DeviceInstance> GetConveyors() =>
        _devices.Where(d => d.Kind == DeviceKind.Conveyor).ToArray();

    /// <summary>选择本层适合充电完成后离桩停靠的待命格（优先缓冲位，其次过道格；可按参考坐标由近及远排序）。</summary>
    public IReadOnlyList<GridCoord> FindStandbyCells(int layer, GridCoord? fromCoord = null)
    {
        var anchorCoord = fromCoord;
        if (anchorCoord is null
            && _chargingStationsByLayer.TryGetValue(layer, out var stations)
            && stations.Count > 0)
        {
            var first = stations[0];
            anchorCoord = new GridCoord(first.Layer, first.Row, first.Column);
        }

        var layerCells = _cells.Values.Where(c => c.Layer == layer).ToList();

        var buffers = layerCells
            .Where(c => c.Kind == GridCellKind.Buffer)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        var aisles = layerCells
            .Where(c => c.Kind == GridCellKind.Aisle)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        int Distance(GridCoord c) => anchorCoord is null
            ? 0
            : Math.Abs(c.Row - anchorCoord.Value.Row) + Math.Abs(c.Column - anchorCoord.Value.Column);

        return buffers
            .OrderBy(Distance)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .Concat(aisles
                .OrderBy(Distance)
                .ThenBy(c => c.Row)
                .ThenBy(c => c.Column))
            .ToArray();
    }

    [GeneratedRegex(@"^R(\d+)-C(\d+)-L(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocationCodeRegex();
}
