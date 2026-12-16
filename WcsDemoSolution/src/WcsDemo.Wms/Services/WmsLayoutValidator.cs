using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Grid;

namespace WcsDemo.Wms.Services;

/// <summary>校验并归一化后的布局数据。</summary>
public sealed record ValidatedLayout(
    LayoutDraft NormalizedDraft,
    IReadOnlyList<LayoutCellDraft> Cells,
    IReadOnlyList<LayoutDeviceDraft> Devices,
    IReadOnlyList<LayoutChargingStationDraft> ChargingStations,
    IReadOnlyList<LayoutBufferDraft> Buffers);

/// <summary>仓库布局拓扑与设备一致性校验器。</summary>
public static class WmsLayoutValidator
{
    private const GridDirection AllDirections =
        GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West;

    private static readonly (GridDirection Direction, GridDirection Opposite, int RowOffset, int ColumnOffset)[]
        DirectionRules =
        [
            (GridDirection.North, GridDirection.South, -1, 0),
            (GridDirection.East, GridDirection.West, 0, 1),
            (GridDirection.South, GridDirection.North, 1, 0),
            (GridDirection.West, GridDirection.East, 0, -1),
        ];

    /// <summary>校验布局草稿的尺寸、双向联通对称性、特殊格约束、设备一致性与库位可达性，并返回归一化结果。</summary>
    /// <param name="draft">待校验的仓库布局草稿。</param>
    /// <returns>按坐标与端口归一化排序后的合法布局数据。</returns>
    public static ValidatedLayout Validate(LayoutDraft draft)
    {
        if (draft is null)
            throw new DomainException("布局草稿不能为空");

        if (string.IsNullOrWhiteSpace(draft.WarehouseName))
            throw new DomainException("仓库名称不能为空");

        var warehouseName = draft.WarehouseName.Trim();
        if (warehouseName.Length > 64)
            throw new DomainException("仓库名称长度不能超过 64");

        if (draft.Rows < 1 || draft.Columns < 1 || draft.Layers < 1)
            throw new DomainException("仓库排/列/层必须大于 0");

        var cellMap = ValidateAndBuildCellMap(draft);
        ValidateSymmetry(draft, cellMap);
        ValidateSpecialCells(draft, cellMap);

        var normalizedStations = ValidateAndNormalizeStations(draft, cellMap);
        var normalizedBuffers = ValidateAndNormalizeBuffers(draft, cellMap);
        var normalizedDevices = ValidateAndNormalizeDevices(draft);
        ValidateHoistAccess(draft, cellMap, normalizedDevices);
        ValidateConveyors(draft, cellMap, normalizedDevices);

        var orderedCells = cellMap.Values
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToList();

        ValidateReachability(warehouseName, draft, orderedCells, normalizedDevices);

        var normalizedDraft = new LayoutDraft(
            warehouseName,
            draft.Rows,
            draft.Columns,
            draft.Layers,
            orderedCells,
            normalizedDevices,
            normalizedStations,
            normalizedBuffers);

        return new ValidatedLayout(
            normalizedDraft,
            orderedCells,
            normalizedDevices,
            normalizedStations,
            normalizedBuffers);
    }

    private static Dictionary<GridCoord, LayoutCellDraft> ValidateAndBuildCellMap(LayoutDraft draft)
    {
        if (draft.Cells is null || draft.Cells.Count == 0)
            throw new DomainException("布局网格不能为空");

        var cellMap = new Dictionary<GridCoord, LayoutCellDraft>(draft.Cells.Count);
        foreach (var cell in draft.Cells)
        {
            if (cell is null)
                throw new DomainException("网格配置包含空条目");
            if (!Enum.IsDefined(cell.Kind))
                throw new DomainException($"未知网格类型：{cell.Kind}");
            if ((cell.Connectivity & ~AllDirections) != 0)
                throw new DomainException($"网格联通方向非法：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
            if (cell.Layer < 1 || cell.Layer > draft.Layers
                || cell.Row < 1 || cell.Row > draft.Rows
                || cell.Column < 1 || cell.Column > draft.Columns)
                throw new DomainException($"网格坐标越界：L{cell.Layer}-R{cell.Row}-C{cell.Column}");

            var coord = new GridCoord(cell.Layer, cell.Row, cell.Column);
            if (!cellMap.TryAdd(coord, cell))
                throw new DomainException($"网格坐标重复：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
        }

        var expectedCount = (long)draft.Rows * draft.Columns * draft.Layers;
        if (cellMap.Count != expectedCount)
            throw new DomainException($"网格数量必须完整覆盖仓库全部单元格（期望 {expectedCount}，实际 {cellMap.Count}）");

        return cellMap;
    }

    private static void ValidateSymmetry(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap)
    {
        // 强制双向联通对称，防止穿梭车在拓扑中走入单向死胡同或跨出网格边界
        foreach (var cell in cellMap.Values)
        {
            foreach (var (direction, opposite, rowOffset, colOffset) in DirectionRules)
            {
                if (!cell.Connectivity.HasFlag(direction))
                    continue;

                var neighborRow = cell.Row + rowOffset;
                var neighborCol = cell.Column + colOffset;
                if (neighborRow < 1 || neighborRow > draft.Rows
                    || neighborCol < 1 || neighborCol > draft.Columns)
                {
                    throw new DomainException(
                        $"联通指向越界：L{cell.Layer}-R{cell.Row}-C{cell.Column} 的 {direction}");
                }

                var neighbor = cellMap[new GridCoord(cell.Layer, neighborRow, neighborCol)];
                if (!neighbor.Connectivity.HasFlag(opposite))
                {
                    throw new DomainException(
                        $"联通不对称：L{cell.Layer}-R{cell.Row}-C{cell.Column} 的 {direction} 未与邻接格双向互通");
                }
            }
        }
    }

    private static bool IsBoundaryCell(LayoutDraft draft, int row, int column) =>
        row == 1 || row == draft.Rows || column == 1 || column == draft.Columns;

    private static void ValidateSpecialCells(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap)
    {
        // 每层必须至少配置 1 个充电桩，保证穿梭车不会因跨层受限而耗尽电量无法补电
        for (var layer = 1; layer <= draft.Layers; layer++)
        {
            var stationCount = cellMap.Values.Count(c =>
                c.Layer == layer && c.Kind == GridCellKind.ChargingStation);
            if (stationCount < 1)
                throw new DomainException($"第 {layer} 层至少需要 1 个充电桩，实际 0 个");
        }

        foreach (var cell in cellMap.Values)
        {
            if (cell.Kind == GridCellKind.Conveyor)
            {
                // 输送线仅允许布设在 1 层外围边界，作为外部出入库接驳口
                if (cell.Layer != 1)
                {
                    throw new DomainException(
                        $"输送线格必须位于第一层：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
                }

                if (!IsBoundaryCell(draft, cell.Row, cell.Column))
                {
                    throw new DomainException(
                        $"输送线格必须位于第一层网格边界：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
                }
            }

            if (cell.Kind is GridCellKind.ChargingStation
                or GridCellKind.Buffer
                or GridCellKind.HoistAccess
                or GridCellKind.Conveyor
                && cell.Connectivity == GridDirection.None)
            {
                throw new DomainException(
                    $"特殊格必须至少有一个联通方向：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
            }
        }
    }

    private static List<LayoutChargingStationDraft> ValidateAndNormalizeStations(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap)
    {
        var stationCells = cellMap.Values
            .Where(c => c.Kind == GridCellKind.ChargingStation)
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToList();

        if (draft.ChargingStations is null || draft.ChargingStations.Count == 0)
        {
            return stationCells
                .Select(c => new LayoutChargingStationDraft(
                    $"CHG-L{c.Layer}-R{c.Row}-C{c.Column}",
                    c.Layer,
                    c.Row,
                    c.Column))
                .ToList();
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var coords = new HashSet<GridCoord>();
        var result = new List<LayoutChargingStationDraft>(draft.ChargingStations.Count);

        foreach (var station in draft.ChargingStations)
        {
            if (station is null)
                throw new DomainException("充电桩清单包含空条目");
            if (string.IsNullOrWhiteSpace(station.Code))
                throw new DomainException("充电桩编号不能为空");

            var code = station.Code.Trim();
            if (code.Length > 32)
                throw new DomainException($"充电桩编号长度不能超过 32：{code}");
            if (!codes.Add(code))
                throw new DomainException($"充电桩编号重复：{code}");

            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            if (!cellMap.TryGetValue(coord, out var cell))
                throw new DomainException($"充电桩坐标越界：L{station.Layer}-R{station.Row}-C{station.Column}");
            if (cell.Kind != GridCellKind.ChargingStation)
                throw new DomainException(
                    $"充电桩 {code} 所在格 L{station.Layer}-R{station.Row}-C{station.Column} 类型为 {cell.Kind}，不能放置充电桩");
            if (!coords.Add(coord))
                throw new DomainException($"充电桩坐标重复：L{station.Layer}-R{station.Row}-C{station.Column}");

            result.Add(new LayoutChargingStationDraft(code, station.Layer, station.Row, station.Column));
        }

        if (result.Count != stationCells.Count)
            throw new DomainException($"充电桩数量与网格中的充电桩格数量不一致（网格 {stationCells.Count}，配置 {result.Count}）");

        return result
            .OrderBy(s => s.Layer)
            .ThenBy(s => s.Row)
            .ThenBy(s => s.Column)
            .ToList();
    }

    private static List<LayoutBufferDraft> ValidateAndNormalizeBuffers(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap)
    {
        var bufferCells = cellMap.Values
            .Where(c => c.Kind == GridCellKind.Buffer)
            .OrderBy(c => c.Layer)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .ToList();

        if (draft.Buffers is null || draft.Buffers.Count == 0)
        {
            return bufferCells
                .Select(c => new LayoutBufferDraft(
                    $"BUF-L{c.Layer}-R{c.Row}-C{c.Column}",
                    c.Layer,
                    c.Row,
                    c.Column,
                    1))
                .ToList();
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var coords = new HashSet<GridCoord>();
        var result = new List<LayoutBufferDraft>(draft.Buffers.Count);

        foreach (var buffer in draft.Buffers)
        {
            if (buffer is null)
                throw new DomainException("缓冲位清单包含空条目");
            if (string.IsNullOrWhiteSpace(buffer.Code))
                throw new DomainException("缓冲位编号不能为空");

            var code = buffer.Code.Trim();
            if (code.Length > 32)
                throw new DomainException($"缓冲位编号长度不能超过 32：{code}");
            if (!codes.Add(code))
                throw new DomainException($"缓冲位编号重复：{code}");
            if (buffer.Capacity < 1)
                throw new DomainException($"缓冲位 {code} 容量必须大于 0");

            var coord = new GridCoord(buffer.Layer, buffer.Row, buffer.Column);
            if (!cellMap.TryGetValue(coord, out var cell))
                throw new DomainException($"缓冲位坐标越界：L{buffer.Layer}-R{buffer.Row}-C{buffer.Column}");
            if (cell.Kind != GridCellKind.Buffer)
                throw new DomainException(
                    $"缓冲位 {code} 所在格 L{buffer.Layer}-R{buffer.Row}-C{buffer.Column} 类型为 {cell.Kind}，不能放置缓冲位");
            if (!coords.Add(coord))
                throw new DomainException($"缓冲位坐标重复：L{buffer.Layer}-R{buffer.Row}-C{buffer.Column}");

            result.Add(new LayoutBufferDraft(code, buffer.Layer, buffer.Row, buffer.Column, buffer.Capacity));
        }

        if (result.Count != bufferCells.Count)
            throw new DomainException($"缓冲位数量与网格中的缓冲格数量不一致（网格 {bufferCells.Count}，配置 {result.Count}）");

        return result
            .OrderBy(b => b.Layer)
            .ThenBy(b => b.Row)
            .ThenBy(b => b.Column)
            .ToList();
    }

    private static List<LayoutDeviceDraft> ValidateAndNormalizeDevices(LayoutDraft draft)
    {
        if (draft.Devices is null || draft.Devices.Count == 0)
            throw new DomainException("布局未包含任何设备");

        var deviceIds = new HashSet<string>(StringComparer.Ordinal);
        var usedPorts = new HashSet<int>();
        var result = new List<LayoutDeviceDraft>(draft.Devices.Count);

        foreach (var device in draft.Devices)
        {
            if (device is null)
                throw new DomainException("设备清单包含空条目");
            if (string.IsNullOrWhiteSpace(device.DeviceId))
                throw new DomainException("设备编号不能为空");

            var deviceId = device.DeviceId.Trim();
            if (deviceId.Length > 32)
                throw new DomainException($"设备编号长度不能超过 32：{deviceId}");
            if (!deviceIds.Add(deviceId))
                throw new DomainException($"设备编号重复：{deviceId}");
            if (!Enum.IsDefined(device.Kind))
                throw new DomainException($"设备 {deviceId} 类型非法：{device.Kind}");
            if (device.Port is < 1 or > 65535)
                throw new DomainException($"设备 {deviceId} 端口非法：{device.Port}");
            if (!usedPorts.Add(device.Port))
                throw new DomainException($"端口 {device.Port} 被多台设备占用");
            if (device.Row < 1 || device.Row > draft.Rows
                || device.Column < 1 || device.Column > draft.Columns
                || device.Layer < 1 || device.Layer > draft.Layers)
            {
                throw new DomainException(
                    $"设备 {deviceId} 坐标越界：L{device.Layer}-R{device.Row}-C{device.Column}");
            }

            if (device.InitialBattery is double battery
                && (!double.IsFinite(battery) || battery is < 0 or > 100))
            {
                throw new DomainException($"设备 {deviceId} 初始电量必须在 0–100 之间");
            }

            var normalizedBattery = device.Kind == DeviceKind.Shuttle
                ? device.InitialBattery ?? 100
                : device.InitialBattery;

            result.Add(device with
            {
                DeviceId = deviceId,
                InitialBattery = normalizedBattery,
            });
        }

        return result.OrderBy(d => d.Port).ThenBy(d => d.DeviceId, StringComparer.Ordinal).ToList();
    }

    private static void ValidateHoistAccess(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap,
        IReadOnlyList<LayoutDeviceDraft> devices)
    {
        var lifts = devices.Where(d => d.Kind == DeviceKind.Lift).ToList();
        var liftCoords = new HashSet<(int Row, int Column)>();

        foreach (var lift in lifts)
        {
            if (!liftCoords.Add((lift.Row, lift.Column)))
                throw new DomainException($"提升机 {lift.DeviceId} 与其他提升机占用同一井道坐标 R{lift.Row}-C{lift.Column}");

            // 提升机井道必须从 1 层贯通至顶层，确保任意两层之间可通过同一 (Row, Column) 换层
            for (var layer = 1; layer <= draft.Layers; layer++)
            {
                var coord = new GridCoord(layer, lift.Row, lift.Column);
                if (!cellMap.TryGetValue(coord, out var cell) || cell.Kind != GridCellKind.HoistAccess)
                {
                    throw new DomainException(
                        $"提升机 {lift.DeviceId} 在 L{layer}-R{lift.Row}-C{lift.Column} 缺少井道口格");
                }
            }
        }

        foreach (var cell in cellMap.Values.Where(c => c.Kind == GridCellKind.HoistAccess))
        {
            if (!liftCoords.Contains((cell.Row, cell.Column)))
            {
                throw new DomainException(
                    $"井道口格 L{cell.Layer}-R{cell.Row}-C{cell.Column} 无对应提升机");
            }

            // 禁止孤立井道或仅联通其他井道口，保证穿梭车在每层都能进出井道
            if (!HasConnectedNonHoistNeighbor(cell, cellMap))
            {
                throw new DomainException(
                    $"井道口格 L{cell.Layer}-R{cell.Row}-C{cell.Column} 必须至少联通 1 个非井道口邻格");
            }
        }
    }

    private static bool HasConnectedNonHoistNeighbor(
        LayoutCellDraft cell,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap)
    {
        foreach (var (direction, _, dRow, dCol) in DirectionRules)
        {
            if (!cell.Connectivity.HasFlag(direction))
                continue;

            var neighborCoord = new GridCoord(cell.Layer, cell.Row + dRow, cell.Column + dCol);
            if (cellMap.TryGetValue(neighborCoord, out var neighbor)
                && neighbor.Kind != GridCellKind.HoistAccess)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateConveyors(
        LayoutDraft draft,
        IReadOnlyDictionary<GridCoord, LayoutCellDraft> cellMap,
        IReadOnlyList<LayoutDeviceDraft> devices)
    {
        var conveyors = devices.Where(d => d.Kind == DeviceKind.Conveyor).ToList();
        var conveyorCoords = new HashSet<GridCoord>();

        foreach (var conveyor in conveyors)
        {
            if (conveyor.Layer != 1)
            {
                throw new DomainException(
                    $"输送线设备 {conveyor.DeviceId} 必须位于第一层：L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column}");
            }

            if (!IsBoundaryCell(draft, conveyor.Row, conveyor.Column))
            {
                throw new DomainException(
                    $"输送线设备 {conveyor.DeviceId} 必须位于第一层网格边界：L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column}");
            }

            var coord = new GridCoord(conveyor.Layer, conveyor.Row, conveyor.Column);
            if (!conveyorCoords.Add(coord))
            {
                throw new DomainException(
                    $"输送线设备 {conveyor.DeviceId} 与其他输送线占用同一坐标 L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column}");
            }

            if (!cellMap.TryGetValue(coord, out var cell) || cell.Kind != GridCellKind.Conveyor)
            {
                throw new DomainException(
                    $"输送线设备 {conveyor.DeviceId} 所在格 L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column} 必须为输送线格（Conveyor）");
            }
        }

        foreach (var cell in cellMap.Values.Where(c => c.Kind == GridCellKind.Conveyor))
        {
            var coord = new GridCoord(cell.Layer, cell.Row, cell.Column);
            if (!conveyorCoords.Contains(coord))
            {
                throw new DomainException(
                    $"输送线格 L{cell.Layer}-R{cell.Row}-C{cell.Column} 无对应输送线设备");
            }
        }
    }

    private static void ValidateReachability(
        string warehouseName,
        LayoutDraft draft,
        IReadOnlyList<LayoutCellDraft> orderedCells,
        IReadOnlyList<LayoutDeviceDraft> devices)
    {
        var hasConveyors = devices.Any(d => d.Kind == DeviceKind.Conveyor);
        var hasLifts = devices.Any(d => d.Kind == DeviceKind.Lift);
        if (!hasConveyors && !hasLifts)
            return;

        var tempWarehouse = new Warehouse(warehouseName, draft.Rows, draft.Columns, draft.Layers);
        var tempCells = orderedCells
            .Select(c => new GridCell(1, c.Layer, c.Row, c.Column, c.Kind, c.Connectivity))
            .ToList();

        var graph = WmsGridGraph.Build(
            tempWarehouse,
            tempCells,
            Array.Empty<Location>(),
            Array.Empty<BufferPosition>());

        if (hasConveyors)
        {
            // 有输送线时必须保证从第 1 层输送线经水平过道与提升机井道可到达全仓所有库位
            var conveyorStarts = graph.GetConveyorCoords(1);
            var reachable = graph.GetEmptyShuttleReachableAcrossLayers(conveyorStarts);
            foreach (var locCell in orderedCells.Where(c => c.Kind == GridCellKind.Location))
            {
                var target = new GridCoord(locCell.Layer, locCell.Row, locCell.Column);
                if (!reachable.Contains(target))
                {
                    throw new DomainException(
                        $"库位不可达：L{locCell.Layer}-R{locCell.Row}-C{locCell.Column}");
                }
            }

            return;
        }

        // 无输送线但配置了提升机时，校验每层库位至少可从本层井道口出发到达
        for (var layer = 1; layer <= draft.Layers; layer++)
        {
            var hoistStarts = graph.GetHoistAccessCoords(layer);
            foreach (var locCell in orderedCells.Where(c => c.Layer == layer && c.Kind == GridCellKind.Location))
            {
                var target = new GridCoord(locCell.Layer, locCell.Row, locCell.Column);
                if (!graph.CanEmptyShuttleReach(hoistStarts, target))
                {
                    throw new DomainException(
                        $"库位不可达：L{locCell.Layer}-R{locCell.Row}-C{locCell.Column}");
                }
            }
        }
    }
}
