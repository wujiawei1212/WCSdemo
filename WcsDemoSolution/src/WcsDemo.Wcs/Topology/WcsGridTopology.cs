using System.Text.RegularExpressions;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Topology;

/// <summary>三维网格坐标（层、排、列，从 1 开始）。</summary>
public readonly record struct GridCoord(int Layer, int Row, int Column)
{
    public override string ToString() => $"L{Layer}-R{Row}-C{Column}";
}

/// <summary>单步移动方向。</summary>
public enum StepDirection
{
    None = 0,
    North = 1,
    East = 2,
    South = 3,
    West = 4,
}

public static class StepDirectionExtensions
{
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
    private readonly Dictionary<int, ChargingStation> _chargingStationByLayer;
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
        Dictionary<int, ChargingStation> chargingStationByLayer,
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
        _chargingStationByLayer = chargingStationByLayer;
        _buffersByLayer = buffersByLayer;
        _devices = devices;
    }

    public long LayoutVersionId { get; }

    public int LayoutVersionNumber { get; }

    public int Rows { get; }

    public int Columns { get; }

    public int Layers { get; }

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

        var stationByLayer = new Dictionary<int, ChargingStation>();
        foreach (var station in stationList)
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            stationByLayer[station.Layer] = station;
            codeMap[station.Code] = coord;
        }

        // 若未单独提供 ChargingStations 记录，则从 GridCell 兜底构建
        foreach (var cell in cellMap.Values.Where(c => c.Kind == GridCellKind.ChargingStation))
        {
            if (!stationByLayer.ContainsKey(cell.Layer))
            {
                var fallbackCode = $"CHG-L{cell.Layer:D2}";
                var fallback = new ChargingStation(version.Id, fallbackCode, cell.Layer, cell.Row, cell.Column);
                stationByLayer[cell.Layer] = fallback;
                codeMap[fallbackCode] = new GridCoord(cell.Layer, cell.Row, cell.Column);
            }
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

        var hoistAccessMap = new Dictionary<(string HoistId, int Layer), GridCoord>();
        var coordToHoistId = new Dictionary<GridCoord, string>();
        var lifts = deviceList.Where(d => d.Kind == DeviceKind.Lift).ToList();
        foreach (var lift in lifts)
        {
            for (var layer = 1; layer <= warehouse.Layers; layer++)
            {
                var coord = new GridCoord(layer, lift.Row, lift.Column);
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
            stationByLayer,
            buffersByLayer,
            deviceList);
    }

    public static string FormatLocationCode(int row, int column, int layer) =>
        $"R{row}-C{column:D2}-L{layer:D2}";

    public bool Contains(GridCoord coord) => _cells.ContainsKey(coord);

    public bool TryGetCell(GridCoord coord, out GridCell cell) =>
        _cells.TryGetValue(coord, out cell!);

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

    public bool TryResolveCode(string code, out GridCoord coord)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            coord = default;
            return false;
        }

        if (_codeToCoord.TryGetValue(code.Trim(), out coord))
            return true;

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

    public GridCoord? GetHoistAccess(string hoistId, int layer) =>
        _hoistAccessByHoistLayer.TryGetValue((hoistId, layer), out var coord) ? coord : null;

    public bool TryGetHoistIdAt(GridCoord coord, out string hoistId) =>
        _coordToHoistId.TryGetValue(coord, out hoistId!);

    public IReadOnlyList<string> GetHoistIds() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).Select(d => d.DeviceId).ToArray();

    public ChargingStation? GetChargingStation(int layer) =>
        _chargingStationByLayer.TryGetValue(layer, out var station) ? station : null;

    public IReadOnlyList<BufferPosition> GetBuffersOnLayer(int layer) =>
        _buffersByLayer.TryGetValue(layer, out var list) ? list : [];

    public IReadOnlyList<DeviceInstance> GetDevices() => _devices;

    public IReadOnlyList<DeviceInstance> GetShuttles() =>
        _devices.Where(d => d.Kind == DeviceKind.Shuttle).ToArray();

    public IReadOnlyList<DeviceInstance> GetLifts() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).ToArray();

    public IReadOnlyList<DeviceInstance> GetConveyors() =>
        _devices.Where(d => d.Kind == DeviceKind.Conveyor).ToArray();

    /// <summary>选择本层适合充电完成后离桩停靠的待命格（优先缓冲位，其次过道格）。</summary>
    public IReadOnlyList<GridCoord> FindStandbyCells(int layer)
    {
        var station = GetChargingStation(layer);
        var stationCoord = station is null
            ? (GridCoord?)null
            : new GridCoord(station.Layer, station.Row, station.Column);

        var layerCells = _cells.Values.Where(c => c.Layer == layer).ToList();

        var buffers = layerCells
            .Where(c => c.Kind == GridCellKind.Buffer)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        var aisles = layerCells
            .Where(c => c.Kind == GridCellKind.Aisle)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        int Distance(GridCoord c) => stationCoord is null
            ? 0
            : Math.Abs(c.Row - stationCoord.Value.Row) + Math.Abs(c.Column - stationCoord.Value.Column);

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
