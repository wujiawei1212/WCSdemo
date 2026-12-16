using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>把布局的网格配置展开为 GridMap，并做对称性、特殊格与可达性校验。</summary>
public static class GridMapBuilder
{
    /// <summary>根据布局定义展开完整三维网格单元，并按顺序执行对称性、特殊格、井道口、输送线与可达性校验。</summary>
    public static GridMap Build(SimulatorLayout layout)
    {
        var warehouse = layout.Warehouse
            ?? throw new InvalidDataException("缺少仓库尺寸");
        if (warehouse.Rows <= 0 || warehouse.Columns <= 0 || warehouse.Layers <= 0)
            throw new InvalidDataException("仓库排/列/层必须大于 0");

        var compatible = layout.Grid is null;
        var defaultConnections = compatible
            ? GridConnection.East | GridConnection.West
            : ToConnections(layout.Grid!.DefaultConnectivity);
        var defaultType = compatible ? GridCellType.Location : layout.Grid!.DefaultType;

        var cells = new Dictionary<(int Layer, int Row, int Column), GridCell>();
        for (var layer = 1; layer <= warehouse.Layers; layer++)
        for (var row = 1; row <= warehouse.Rows; row++)
        for (var column = 1; column <= warehouse.Columns; column++)
        {
            // 兼容模式按「左右联通」展开，边界格去掉指向网格外的方向，保证联通对称。
            var connections = compatible
                ? ClampToBounds(defaultConnections, row, column, warehouse)
                : defaultConnections;
            cells[(layer, row, column)] = new GridCell(
                new Position(row, column, layer), defaultType, connections);
        }

        var explicitCoords = new HashSet<(int Layer, int Row, int Column)>();
        foreach (var cell in layout.Grid?.Cells ?? Array.Empty<GridCellSpec>())
        {
            if (cell is null)
                throw new InvalidDataException("网格配置包含空条目");
            if (cell.Layer < 1 || cell.Layer > warehouse.Layers
                || cell.Row < 1 || cell.Row > warehouse.Rows
                || cell.Column < 1 || cell.Column > warehouse.Columns)
                throw new InvalidDataException(
                    $"网格坐标越界：L{cell.Layer}-R{cell.Row}-C{cell.Column}");
            if (!explicitCoords.Add((cell.Layer, cell.Row, cell.Column)))
                throw new InvalidDataException(
                    $"网格坐标重复：L{cell.Layer}-R{cell.Row}-C{cell.Column}");

            var connections = cell.Connectivity is null
                ? defaultConnections
                : ToConnections(cell.Connectivity);
            cells[(cell.Layer, cell.Row, cell.Column)] = new GridCell(
                new Position(cell.Row, cell.Column, cell.Layer), cell.Type, connections);
        }

        if (compatible)
        {
            foreach (var station in layout.ChargingStations ?? Array.Empty<ChargingStationSpec>())
            {
                // 兼容模式沿用旧契约：每层一个充电桩、各排共用，按列覆盖该层所有排。
                if (station.Layer < 1 || station.Layer > warehouse.Layers
                    || station.Column < 1 || station.Column > warehouse.Columns)
                    throw new InvalidDataException(
                        $"充电桩坐标越界：L{station.Layer}-C{station.Column}");

                for (var row = 1; row <= warehouse.Rows; row++)
                {
                    var key = (station.Layer, row, station.Column);
                    cells[key] = cells[key] with { Type = GridCellType.ChargingStation };
                }
            }
        }

        ValidateSymmetry(warehouse, cells);

        if (!compatible)
        {
            ValidateSpecialCells(warehouse, cells);
            ValidateHoistAccess(warehouse, cells, layout.Devices);
            ValidateConveyors(warehouse, cells, layout.Devices);
        }

        var map = new GridMap(warehouse.Rows, warehouse.Columns, warehouse.Layers, cells);
        if (!compatible)
            ValidateReachability(map, layout.Devices);
        return map;
    }

    /// <summary>去掉指向网格外的方向，用于兼容模式边界格。</summary>
    private static GridConnection ClampToBounds(
        GridConnection connections,
        int row,
        int column,
        WarehouseSpec warehouse)
    {
        var result = connections;
        if (row <= 1)
            result &= ~GridConnection.North;
        if (row >= warehouse.Rows)
            result &= ~GridConnection.South;
        if (column <= 1)
            result &= ~GridConnection.West;
        if (column >= warehouse.Columns)
            result &= ~GridConnection.East;
        return result;
    }

    /// <summary>校验网格联通双向对称：任一格向某方向联通时，目标格必须在网格内且反向联通。</summary>
    private static void ValidateSymmetry(
        WarehouseSpec warehouse,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells)
    {
        foreach (var cell in cells.Values)
        {
            foreach (var (direction, rowOffset, columnOffset) in GridMap.Offsets)
            {
                if (!cell.Connections.HasFlag(GridMap.ToConnection(direction)))
                    continue;

                var row = cell.Position.Row + rowOffset;
                var column = cell.Position.Column + columnOffset;
                if (row < 1 || row > warehouse.Rows || column < 1 || column > warehouse.Columns)
                    throw new InvalidDataException(
                        $"联通指向越界：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 的 {direction}");

                var neighbor = cells[(cell.Position.Layer, row, column)];
                var (_, opposite) = GridMap.DirectionTo(cell.Position, neighbor.Position);
                if (opposite is null
                    || !neighbor.Connections.HasFlag(GridMap.ToConnection(opposite.Value)))
                    throw new InvalidDataException(
                        $"联通不对称：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 的 {direction}");
            }
        }
    }

    private static void ValidateSpecialCells(
        WarehouseSpec warehouse,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells)
    {
        for (var layer = 1; layer <= warehouse.Layers; layer++)
        {
            var stations = cells.Values.Count(c =>
                c.Position.Layer == layer && c.Type == GridCellType.ChargingStation);
            if (stations < 1)
                throw new InvalidDataException($"第 {layer} 层至少需要 1 个充电桩，实际 {stations} 个");
        }

        foreach (var cell in cells.Values.Where(c => c.Type != GridCellType.Location
                                                     && c.Type != GridCellType.Aisle))
        {
            // 充电桩/缓存/井道口/输送线等特殊格若无任何联通方向会成为孤岛，提前拦截
            if (cell.Connections == GridConnection.None)
                throw new InvalidDataException(
                    $"特殊格必须至少有一个联通方向：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column}");
        }
    }

    private static void ValidateHoistAccess(
        WarehouseSpec warehouse,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells,
        IReadOnlyList<DeviceSpec> devices)
    {
        var lifts = devices.Where(d => d.DeviceType == DeviceType.Lift).ToArray();
        foreach (var lift in lifts)
        {
            // 提升机贯穿全仓所有层，每一层的相同行列位置都必须配置 HoistAccess 井道口格
            for (var layer = 1; layer <= warehouse.Layers; layer++)
            {
                if (!cells.TryGetValue((layer, lift.Row, lift.Column), out var cell)
                    || cell.Type != GridCellType.HoistAccess)
                    throw new InvalidDataException(
                        $"提升机 {lift.DeviceId} 在 L{layer}-R{lift.Row}-C{lift.Column} 缺少井道口格");
            }
        }

        // 反向校验：每个井道口格都必须对应某台提升机（设计文档 5.8.1 一一对应），且至少联通 1 个非井道口邻格。
        foreach (var cell in cells.Values.Where(c => c.Type == GridCellType.HoistAccess))
        {
            var hasLift = lifts.Any(l =>
                l.Row == cell.Position.Row && l.Column == cell.Position.Column);
            if (!hasLift)
                throw new InvalidDataException(
                    $"井道口格 L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 无对应提升机");

            if (!HasConnectedNonHoistNeighbor(cell, cells))
                throw new InvalidDataException(
                    $"井道口格 L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 必须至少联通 1 个非井道口邻格");
        }
    }

    private static bool HasConnectedNonHoistNeighbor(
        GridCell cell,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells)
    {
        foreach (var (direction, rowOffset, columnOffset) in GridMap.Offsets)
        {
            if (!cell.Connections.HasFlag(GridMap.ToConnection(direction)))
                continue;

            var neighborKey = (cell.Position.Layer, cell.Position.Row + rowOffset, cell.Position.Column + columnOffset);
            if (cells.TryGetValue(neighborKey, out var neighbor)
                && neighbor.Type != GridCellType.HoistAccess)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateConveyors(
        WarehouseSpec warehouse,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells,
        IReadOnlyList<DeviceSpec> devices)
    {
        var conveyorPositions = new HashSet<(int Layer, int Row, int Column)>();
        foreach (var conveyor in devices.Where(d => d.DeviceType == DeviceType.Conveyor))
        {
            if (conveyor.Layer != 1)
                throw new InvalidDataException(
                    $"输送线 {conveyor.DeviceId} 必须位于第 1 层，实际在第 {conveyor.Layer} 层");
            if (!IsBoundary(conveyor.Row, conveyor.Column, warehouse))
                throw new InvalidDataException(
                    $"输送线 {conveyor.DeviceId} 必须位于第 1 层网格边界位置：L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column}");
            if (!conveyorPositions.Add((conveyor.Layer, conveyor.Row, conveyor.Column)))
                throw new InvalidDataException(
                    $"多个输送线设备不能占用同一格：L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column}");
            if (!cells.TryGetValue((conveyor.Layer, conveyor.Row, conveyor.Column), out var cell)
                || cell.Type != GridCellType.Conveyor)
                throw new InvalidDataException(
                    $"输送线 {conveyor.DeviceId} 在 L{conveyor.Layer}-R{conveyor.Row}-C{conveyor.Column} 缺少输送线格");
        }

        // 反向校验：每个输送线格必须位于第 1 层网格边界且有唯一对应输送线设备。
        foreach (var cell in cells.Values.Where(c => c.Type == GridCellType.Conveyor))
        {
            if (cell.Position.Layer != 1)
                throw new InvalidDataException(
                    $"输送线格必须位于第 1 层：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column}");
            if (!IsBoundary(cell.Position.Row, cell.Position.Column, warehouse))
                throw new InvalidDataException(
                    $"输送线格必须位于第 1 层网格边界位置：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column}");
            if (!conveyorPositions.Contains((cell.Position.Layer, cell.Position.Row, cell.Position.Column)))
                throw new InvalidDataException(
                    $"输送线格 L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 无对应输送线设备");
        }
    }

    private static bool IsBoundary(int row, int column, WarehouseSpec warehouse) =>
        row == 1 || row == warehouse.Rows || column == 1 || column == warehouse.Columns;

    private static void ValidateReachability(GridMap map, IReadOnlyList<DeviceSpec> devices)
    {
        if (map.ConveyorCells.Count > 0)
        {
            // 与 WmsLayoutValidator 对齐：含第 1 层输送线时执行以输送线为起点的跨层空车 BFS，校验全仓所有层库位可达
            var reachable = map.GetReachableAcrossLayers(map.ConveyorCells);
            foreach (var location in map.EnumerateCells().Where(c => c.Type == GridCellType.Location))
            {
                if (!reachable.Contains(location.Position))
                    throw new InvalidDataException(
                        $"库位不可达：L{location.Position.Layer}-R{location.Position.Row}-C{location.Position.Column}");
            }

            return;
        }

        // 历史测试布局不含输送线时，回退为各层从提升机井道口出发的可达性校验
        var hoistCells = devices
            .Where(d => d.DeviceType == DeviceType.Lift)
            .Select(d => (d.Row, d.Column))
            .Distinct()
            .ToArray();

        for (var layer = 1; layer <= map.Layers; layer++)
        {
            var anchors = hoistCells
                .Select(h => new Position(h.Row, h.Column, layer))
                .ToList();

            if (anchors.Count == 0)
                continue;

            foreach (var location in map.EnumerateCells()
                         .Where(c => c.Position.Layer == layer && c.Type == GridCellType.Location))
            {
                // 同层寻路将 HoistAccess 标为禁行，确保穿梭车不借道其他提升机井道格穿行
                var reachable = anchors.Any(anchor =>
                    map.FindPath(anchor, location.Position, p => map.IsHoistAccess(p.Layer, p.Row, p.Column)) is not null);
                if (!reachable)
                    throw new InvalidDataException(
                        $"库位不可达：L{layer}-R{location.Position.Row}-C{location.Position.Column}");
            }
        }
    }

    private static GridConnection ToConnections(IReadOnlyList<GridDirection>? directions)
    {
        var result = GridConnection.None;
        foreach (var direction in directions ?? Array.Empty<GridDirection>())
        {
            result |= direction switch
            {
                GridDirection.North => GridConnection.North,
                GridDirection.East => GridConnection.East,
                GridDirection.South => GridConnection.South,
                GridDirection.West => GridConnection.West,
                _ => throw new InvalidDataException($"未知联通方向：{direction}"),
            };
        }
        return result;
    }
}
