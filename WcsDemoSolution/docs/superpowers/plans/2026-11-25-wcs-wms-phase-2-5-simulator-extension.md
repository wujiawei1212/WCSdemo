# 阶段 2.5：模拟器与协议扩展实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把设备模拟器从「排内一维移动」扩展为设计文档 5.8 定义的「四向网格 + 载货 + 多提升机轿厢」模型，为阶段 3 之后的 WCS 路径预约提供可联调的设备侧能力。

**Architecture:** 布局新增可绘制的网格（`CellType` + 四向联通）；`GridMap` 负责展开、校验与 BFS 寻路；`SimulationWorld` 协调穿梭车与提升机的轿厢绑定；穿梭车按同层四向移动并维护 `IsLoaded`/`InHoist`；提升机支持多台、轿厢载车与车位置联动。载货路径约束仍由 WCS 负责，模拟器只校验同层与连通性。

**Tech Stack:** .NET 10、xUnit、System.Text.Json、现有 TCP 模拟器宿主（`SimulatorHostedService`、`DeviceTcpServer`）。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 5.3–5.8、6.1–6.3）

## Global Constraints

- 目标框架 `net10.0`；`WcsDemo.Contracts` 零依赖，模拟器只依赖 Contracts。
- 协议字段 camelCase、枚举 PascalCase（`ProtocolJson.Options`），单帧上限 1 MB。
- 一台设备一个 TCP 端口；布局校验要求端口全局唯一。
- 网格：每格 `CellType`（Location/Aisle/ChargingStation/Buffer/HoistAccess）+ 四向联通；联通必须双向对称；只有 `Location` 生成库存库位（WCS 阶段使用）。
- 穿梭车只在同一层四向移动；跨层必须乘提升机；`MoveTo/Fetch/Store` 的 `layer` 若提供且不等于当前层，拒绝 `LAYER_MISMATCH`。
- 载货车不得经过有货库位：该约束由 WCS 在寻路时处理，模拟器不感知库存。
- 无 `grid` 配置的旧布局按兼容模式展开：全部 `Location`、左右联通；`chargingStations` 标记为桩位；跳过井道口与可达性校验。
- 全部文档与代码注释使用中文；提交信息使用中文。

---

## 文件结构

**修改**
- `src/WcsDemo.Contracts/Devices/DeviceStatus.cs` — 增加 `IsLoaded`/`InHoist`/`HoistId`
- `src/WcsDemo.DeviceSimulator/Layout/SimulatorLayout.cs` — 增加 `Grid` 与运行时 `GridMap`
- `src/WcsDemo.DeviceSimulator/Layout/ChargingStationSpec.cs` — 增加可选 `Row`
- `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs` — 构建并校验网格
- `src/WcsDemo.DeviceSimulator/Layout/FileLayoutSource.cs` — 保存构建好的 `GridMap`
- `src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs` — 四向移动、载货、进出提升机
- `src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs` — 轿厢载车与车位置联动
- `src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs` — 拒绝异常、完成钩子带事件
- `src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs` — 构建 `SimulationWorld`
- `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs` — 事件按设备路由
- `src/WcsDemo.DeviceSimulator/layout.json` — 网格化示例布局（2 提升机）
- 现有测试受构造签名与层移动语义影响，需同步更新

**新增**
- `src/WcsDemo.Contracts/Devices/DeviceCommands.cs`
- `src/WcsDemo.DeviceSimulator/Devices/CommandRejectedException.cs`
- `src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs`
- `src/WcsDemo.DeviceSimulator/Layout/GridCellType.cs`
- `src/WcsDemo.DeviceSimulator/Layout/GridSpec.cs`
- `src/WcsDemo.DeviceSimulator/Layout/GridCell.cs`
- `src/WcsDemo.DeviceSimulator/Layout/GridMap.cs`
- `src/WcsDemo.DeviceSimulator/Layout/GridMapBuilder.cs`
- `tests/WcsDemo.Contracts.Tests/DeviceStatusTests.cs`
- `tests/WcsDemo.DeviceSimulator.Tests/GridMapTests.cs`
- `tests/WcsDemo.DeviceSimulator.Tests/ShuttleHoistTests.cs`
- `tests/WcsDemo.DeviceSimulator.Tests/GridShuttleEndToEndTests.cs`

---

### Task 1: 契约扩展（载货/轿厢状态与命令常量）

**Files:**
- Modify: `src/WcsDemo.Contracts/Devices/DeviceStatus.cs`
- Create: `src/WcsDemo.Contracts/Devices/DeviceCommands.cs`
- Test: `tests/WcsDemo.Contracts.Tests/DeviceStatusTests.cs`

**Interfaces:**
- Produces: `DeviceStatus.IsLoaded`、`DeviceStatus.InHoist`、`DeviceStatus.HoistId`；`DeviceCommands.MoveTo/Fetch/Store/Transfer/EnterHoist/ExitHoist`。后续任务与阶段 5 的 WCS 驱动依赖这些名称。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Contracts.Tests/DeviceStatusTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class DeviceStatusTests
{
    [Fact]
    public void DeviceStatus_RoundTripsLoadedAndHoistFields()
    {
        var status = new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy,
            new Position(1, 2, 1), 80, ChargingState.NotCharging,
            IsLoaded: true, InHoist: true, HoistId: "LIFT-01");

        var json = JsonSerializer.Serialize(status, ProtocolJson.Options);
        var back = JsonSerializer.Deserialize<DeviceStatus>(json, ProtocolJson.Options)!;

        Assert.True(back.IsLoaded);
        Assert.True(back.InHoist);
        Assert.Equal("LIFT-01", back.HoistId);
    }

    [Fact]
    public void DeviceStatus_MissingNewFields_DefaultsToEmpty()
    {
        const string json = """{"deviceId":"SHUTTLE-01","deviceType":"Shuttle","state":"Idle"}""";

        var status = JsonSerializer.Deserialize<DeviceStatus>(json, ProtocolJson.Options)!;

        Assert.False(status.IsLoaded);
        Assert.False(status.InHoist);
        Assert.Null(status.HoistId);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Contracts.Tests --filter DeviceStatusTests`
Expected: 编译失败，`DeviceStatus` 没有 `IsLoaded` 等参数。

- [ ] **Step 3: 实现**

`DeviceStatus.cs` 改为：

```csharp
namespace WcsDemo.Contracts.Devices;

/// <summary>设备状态快照。</summary>
public sealed record DeviceStatus(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position? Position = null,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging,
    bool IsLoaded = false,
    bool InHoist = false,
    string? HoistId = null);
```

新建 `DeviceCommands.cs`：

```csharp
namespace WcsDemo.Contracts.Devices;

/// <summary>设备任务命令名，WCS 与模拟器共用。</summary>
public static class DeviceCommands
{
    public const string MoveTo = "MoveTo";
    public const string Fetch = "Fetch";
    public const string Store = "Store";
    public const string Transfer = "Transfer";
    public const string EnterHoist = "EnterHoist";
    public const string ExitHoist = "ExitHoist";
}
```

- [ ] **Step 4: 运行测试通过**

Run: `dotnet test tests/WcsDemo.Contracts.Tests`
Expected: 全部通过（29 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Contracts tests/WcsDemo.Contracts.Tests
git commit -m "feat: 契约增加载货与提升机轿厢状态"
```

---

### Task 2: 网格配置、GridMap 与布局校验

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Layout/GridCellType.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/GridSpec.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/GridCell.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/GridMap.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/GridMapBuilder.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/SimulatorLayout.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/ChargingStationSpec.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/FileLayoutSource.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/GridMapTests.cs`

**Interfaces:**
- Consumes: `WarehouseSpec`、`DeviceSpec`、`ChargingStationSpec`、`LayoutJson.Options`。
- Produces: `GridMap`（`Get`、`Contains`、`CanMove`、`FindPath`、`ChargingStations`、`IsHoistAccess`、`IsLocation`）；`GridMapBuilder.Build(SimulatorLayout) -> GridMap`；`LayoutValidator.Validate(SimulatorLayout) -> GridMap`；`SimulatorLayout.Grid` 与 `[JsonIgnore] SimulatorLayout.GridMap`。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/GridMapTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class GridMapTests
{
    private static SimulatorLayout Layout(GridSpec? grid, params DeviceSpec[] devices) =>
        new(1, new WarehouseSpec(3, 4, 1), devices, Array.Empty<ChargingStationSpec>()) { Grid = grid };

    [Fact]
    public void NoGrid_UsesCompatibleDefaultGrid()
    {
        var layout = Layout(null,
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1));

        var map = GridMapBuilder.Build(layout);

        Assert.Equal(GridCellType.Location, map.Get(1, 2, 3).Type);
        Assert.True(map.CanMove(new Position(2, 1, 1), new Position(2, 2, 1)));
        Assert.False(map.CanMove(new Position(2, 1, 1), new Position(1, 1, 1)));
    }

    [Fact]
    public void GridOverride_AppliesTypeAndConnections()
    {
        var grid = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [GridDirection.East, GridDirection.West],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Location,
                    [GridDirection.West, GridDirection.East]),
                new GridCellSpec(1, 1, 3, GridCellType.ChargingStation, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 3, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        var map = GridMapBuilder.Build(layout);

        Assert.Equal(GridCellType.HoistAccess, map.Get(1, 1, 1).Type);
        Assert.True(map.CanMove(new Position(1, 1, 1), new Position(1, 2, 1)));
        Assert.Equal(new[] { new ChargingStationSpec(1, 3, 1) }, map.ChargingStations);
    }

    [Fact]
    public void AsymmetricConnection_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.Aisle, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.East]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1)],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
    }

    [Fact]
    public void FindPath_ReturnsShortestPathAndHonorsBlockedCells()
    {
        var layout = Layout(null,
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1));
        var map = GridMapBuilder.Build(layout);

        var path = map.FindPath(new Position(2, 1, 1), new Position(2, 4, 1));
        Assert.NotNull(path);
        Assert.Equal(4, path!.Count);

        var blocked = map.FindPath(
            new Position(2, 1, 1), new Position(2, 4, 1),
            p => p.Column == 3);
        Assert.Null(blocked);
    }

    [Fact]
    public void GridWithoutChargingStationOnLayer_IsRejected()
    {
        var grid = new GridSpec
        {
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.Aisle, [GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(1, 2, 1),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = grid,
        };

        Assert.Throws<InvalidDataException>(() => GridMapBuilder.Build(layout));
    }
}
```

> 说明：测试中的 `LayoutSpec` 覆盖格必须与相邻格对称；`GridWithoutChargingStationOnLayer_IsRejected` 先构造一个只有两格联通的网格，再因缺桩位失败（校验顺序为对称 → 桩位）。

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter GridMapTests`
Expected: 编译失败（`GridSpec` 等类型不存在）。

- [ ] **Step 3: 实现网格类型与 DTO**

`GridCellType.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格单元类型。</summary>
public enum GridCellType
{
    Location,
    Aisle,
    ChargingStation,
    Buffer,
    HoistAccess,
}

/// <summary>四向联通方向。</summary>
[Flags]
public enum GridConnection
{
    None = 0,
    North = 1,
    East = 2,
    South = 4,
    West = 8,
}

/// <summary>单个方向，用于布局 JSON 的可读配置。</summary>
public enum GridDirection
{
    North,
    East,
    South,
    West,
}
```

`GridSpec.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>网格绘制配置：默认值 + 逐格覆盖。</summary>
public sealed record GridSpec
{
    public GridCellType DefaultType { get; init; } = GridCellType.Location;

    public IReadOnlyList<GridDirection> DefaultConnectivity { get; init; } =
        [GridDirection.East, GridDirection.West];

    public IReadOnlyList<GridCellSpec>? Cells { get; init; }
}

/// <summary>单个网格单元的覆盖配置。</summary>
public sealed record GridCellSpec(
    int Layer,
    int Row,
    int Column,
    GridCellType Type,
    IReadOnlyList<GridDirection>? Connectivity = null);
```

`GridCell.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>展开后的网格单元。</summary>
public sealed record GridCell(Position Position, GridCellType Type, GridConnection Connections);
```

`ChargingStationSpec.cs` 改为：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>充电桩位置：每层一个，各排共用；Row 缺省为 1 以兼容旧布局。</summary>
public sealed record ChargingStationSpec(int Layer, int Column, int Row = 1);
```

`SimulatorLayout.cs` 改为：

```csharp
using System.Text.Json.Serialization;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>模拟器布局：仓库尺寸、设备清单、充电桩、网格与仿真参数。</summary>
public sealed record SimulatorLayout(
    int Version,
    WarehouseSpec Warehouse,
    IReadOnlyList<DeviceSpec> Devices,
    IReadOnlyList<ChargingStationSpec> ChargingStations)
{
    /// <summary>网格绘制配置；缺省时按兼容模式展开。</summary>
    public GridSpec? Grid { get; init; }

    /// <summary>仿真参数；JSON 中缺失时使用默认值。</summary>
    public SimulationParameters Simulation { get; init; } = new();

    /// <summary>由布局来源构建的运行时网格图，不参与 JSON 序列化。</summary>
    [JsonIgnore]
    public GridMap? GridMap { get; init; }
}

/// <summary>仓库尺寸：排数 × 列数 × 层数。</summary>
public sealed record WarehouseSpec(int Rows, int Columns, int Layers);
```

- [ ] **Step 4: 实现 GridMap**

`GridMap.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>展开后的网格图：单元类型、四向联通与同层 BFS 寻路。</summary>
public sealed class GridMap
{
    private readonly IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> _cells;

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
    }

    public int Rows { get; }

    public int Columns { get; }

    public int Layers { get; }

    public IReadOnlyList<ChargingStationSpec> ChargingStations =>
        _cells.Values
            .Where(c => c.Type == GridCellType.ChargingStation)
            .Select(c => new ChargingStationSpec(c.Position.Layer, c.Position.Column, c.Position.Row))
            .OrderBy(s => s.Layer).ThenBy(s => s.Row).ThenBy(s => s.Column)
            .ToArray();

    public bool Contains(int layer, int row, int column) =>
        _cells.ContainsKey((layer, row, column));

    public GridCell Get(int layer, int row, int column) => _cells[(layer, row, column)];

    public bool IsLocation(int layer, int row, int column) =>
        Get(layer, row, column).Type == GridCellType.Location;

    public bool IsHoistAccess(int layer, int row, int column) =>
        Get(layer, row, column).Type == GridCellType.HoistAccess;

    /// <summary>判断两格是否同层且联通（双向校验已在布局阶段完成）。</summary>
    public bool CanMove(Position from, Position to)
    {
        if (from.Layer != to.Layer || !Contains(from.Layer, from.Row, from.Column)
            || !Contains(to.Layer, to.Row, to.Column))
            return false;

        var (direction, opposite) = DirectionTo(from, to);
        return direction is not null
               && Get(from.Layer, from.Row, from.Column).Connections.HasFlag(direction.Value)
               && Get(to.Layer, to.Row, to.Column).Connections.HasFlag(opposite!.Value);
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

    private IEnumerable<Position> Neighbors(Position position)
    {
        var cell = Get(position.Layer, position.Row, position.Column);
        foreach (var (direction, rowOffset, columnOffset) in Offsets)
        {
            if (!cell.Connections.HasFlag(direction))
                continue;

            var row = position.Row + rowOffset;
            var column = position.Column + columnOffset;
            if (Contains(position.Layer, row, column))
                yield return new Position(row, column, position.Layer);
        }
    }

    internal static readonly (GridDirection Direction, int RowOffset, int ColumnOffset)[] Offsets =
    [
        (GridDirection.North, -1, 0),
        (GridDirection.East, 0, 1),
        (GridDirection.South, 1, 0),
        (GridDirection.West, 0, -1),
    ];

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
```

- [ ] **Step 5: 实现 GridMapBuilder**

`GridMapBuilder.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>把布局的网格配置展开为 GridMap，并做对称性、特殊格与可达性校验。</summary>
public static class GridMapBuilder
{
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
            cells[(layer, row, column)] = new GridCell(
                new Position(row, column, layer), defaultType, defaultConnections);

        foreach (var cell in layout.Grid?.Cells ?? Array.Empty<GridCellSpec>())
        {
            if (cell is null)
                throw new InvalidDataException("网格配置包含空条目");
            if (cell.Layer < 1 || cell.Layer > warehouse.Layers
                || cell.Row < 1 || cell.Row > warehouse.Rows
                || cell.Column < 1 || cell.Column > warehouse.Columns)
                throw new InvalidDataException(
                    $"网格坐标越界：L{cell.Layer}-R{cell.Row}-C{cell.Column}");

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
                var key = (station.Layer, station.Row, station.Column);
                if (!cells.TryGetValue(key, out var cell))
                    throw new InvalidDataException(
                        $"充电桩坐标越界：L{station.Layer}-R{station.Row}-C{station.Column}");
                cells[key] = cell with { Type = GridCellType.ChargingStation };
            }
        }

        ValidateSymmetry(warehouse, cells);

        if (!compatible)
        {
            ValidateSpecialCells(warehouse, cells);
            ValidateHoistAccess(warehouse, cells, layout.Devices);
        }

        var map = new GridMap(warehouse.Rows, warehouse.Columns, warehouse.Layers, cells);
        if (!compatible)
            ValidateReachability(map, layout.Devices);
        return map;
    }

    private static void ValidateSymmetry(
        WarehouseSpec warehouse,
        IReadOnlyDictionary<(int Layer, int Row, int Column), GridCell> cells)
    {
        foreach (var cell in cells.Values)
        {
            foreach (var (direction, rowOffset, columnOffset) in GridMap.Offsets)
            {
                if (!cell.Connections.HasFlag(direction))
                    continue;

                var row = cell.Position.Row + rowOffset;
                var column = cell.Position.Column + columnOffset;
                if (row < 1 || row > warehouse.Rows || column < 1 || column > warehouse.Columns)
                    throw new InvalidDataException(
                        $"联通指向越界：L{cell.Position.Layer}-R{cell.Position.Row}-C{cell.Position.Column} 的 {direction}");

                var neighbor = cells[(cell.Position.Layer, row, column)];
                var (_, opposite) = GridMap.DirectionTo(cell.Position, neighbor.Position);
                if (opposite is null || !neighbor.Connections.HasFlag(opposite.Value))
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
            if (stations != 1)
                throw new InvalidDataException($"第 {layer} 层必须恰好有 1 个充电桩，实际 {stations} 个");
        }

        foreach (var cell in cells.Values.Where(c => c.Type != GridCellType.Location
                                                     && c.Type != GridCellType.Aisle))
        {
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
        foreach (var lift in devices.Where(d => d.DeviceType == DeviceType.Lift))
        {
            for (var layer = 1; layer <= warehouse.Layers; layer++)
            {
                if (!cells.TryGetValue((layer, lift.Row, lift.Column), out var cell)
                    || cell.Type != GridCellType.HoistAccess)
                    throw new InvalidDataException(
                        $"提升机 {lift.DeviceId} 在 L{layer}-R{lift.Row}-C{lift.Column} 缺少井道口格");
            }
        }
    }

    private static void ValidateReachability(GridMap map, IReadOnlyList<DeviceSpec> devices)
    {
        var hoistCells = devices
            .Where(d => d.DeviceType == DeviceType.Lift)
            .Select(d => (d.Row, d.Column))
            .Distinct()
            .ToArray();
        if (hoistCells.Length == 0)
            return;

        for (var layer = 1; layer <= map.Layers; layer++)
        {
            foreach (var location in map.EnumerateCells()
                         .Where(c => c.Position.Layer == layer && c.Type == GridCellType.Location))
            {
                var reachable = hoistCells.Any(h =>
                    map.FindPath(new Position(h.Row, h.Column, layer), location.Position) is not null);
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
```

在 `GridMap` 中补充枚举辅助：

```csharp
public IEnumerable<GridCell> EnumerateCells() => _cells.Values;
```

- [ ] **Step 6: 接入布局校验与来源**

`LayoutValidator.Validate` 返回 `GridMap`：在方法末尾（参数校验完成后）改为：

```csharp
public static GridMap Validate(SimulatorLayout layout)
{
    // ... 现有校验保持不变 ...

    ValidateParameters(layout.Simulation ?? new SimulationParameters());
    return GridMapBuilder.Build(layout);
}
```

`FileLayoutSource.LoadAsync` 末尾改为：

```csharp
var gridMap = LayoutValidator.Validate(layout);
return layout with { GridMap = gridMap };
```

- [ ] **Step 7: 运行测试**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter GridMapTests`
Expected: 通过。

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests`
Expected: 现有测试通过（兼容模式展开）。

- [ ] **Step 8: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 添加可绘制网格与布局校验"
```

---

### Task 3: 穿梭车四向移动、载货与命令拒绝

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Devices/CommandRejectedException.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs`
- Modify: `tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs`

**Interfaces:**
- Consumes: `GridMap`、`DeviceCommands`、`DeviceStatus.IsLoaded`。
- Produces: 穿梭车 `MoveTo(row,column)`、`Fetch`、`Store` 的同层语义；`IsLoaded` 状态；`CommandRejectedException(code, message)` 供后续 `EnterHoist/ExitHoist` 复用。

- [ ] **Step 1: 写失败测试**

将 `ShuttleSimulatorTests.cs` 的构造与用例改为网格语义（完整替换文件）：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleSimulatorTests
{
    private static GridMap Grid()
    {
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(3, 4, 1),
            [new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 2, Column: 1)],
            [new ChargingStationSpec(1, 4, 2)]);
        return GridMapBuilder.Build(layout);
    }

    private static ShuttleSimulator CreateShuttle(
        int row = 2,
        int column = 1,
        double battery = 80)
    {
        return new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101,
                Row: row, Column: column, Layer: 1, InitialBattery: battery),
            Grid(),
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
    }

    private static JsonElement Args(int row, int column) =>
        JsonSerializer.SerializeToElement(new { row, column });

    [Fact]
    public void MoveTo_TravelTimeIsCellsTimesPerCell()
    {
        var shuttle = CreateShuttle(column: 1);
        var result = shuttle.HandleCommand("step-1", "MoveTo", Args(2, 3));

        Assert.True(result.Accepted);
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(1.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(2, 3, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void MoveTo_CrossLayer_IsRejected()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo",
            JsonSerializer.SerializeToElement(new { row = 2, column = 3, layer = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("LAYER_MISMATCH", result.ErrorCode);
    }

    [Fact]
    public void MoveTo_Unreachable_IsRejected()
    {
        var shuttle = CreateShuttle();
        var result = shuttle.HandleCommand("step-1", "MoveTo", Args(1, 1));

        Assert.False(result.Accepted);
        Assert.Equal("UNREACHABLE", result.ErrorCode);
    }

    [Fact]
    public void Fetch_SetsLoadedAndAddsForkTime()
    {
        var shuttle = CreateShuttle(column: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));

        // 1 格 × 1.0s + 叉取 2.0s = 3s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(2.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.True(shuttle.IsLoaded);
        Assert.True(shuttle.Snapshot().IsLoaded);
    }

    [Fact]
    public void Store_ClearsLoaded()
    {
        var shuttle = CreateShuttle(column: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 2));
        shuttle.Tick(TimeSpan.FromSeconds(3));

        shuttle.HandleCommand("step-2", "Store", Args(2, 1));
        shuttle.Tick(TimeSpan.FromSeconds(3));

        Assert.False(shuttle.IsLoaded);
    }

    [Fact]
    public void CompletingTask_DrainsBattery()
    {
        var shuttle = CreateShuttle(battery: 80);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 3));

        // 2 格 × 1.0s + 叉取 2.0s = 4s
        shuttle.Tick(TimeSpan.FromSeconds(4));

        // (2 格 × 0.2) + 叉取 0.5 = 0.9
        Assert.Equal(79.1, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void IdleAtChargingStation_StartsCharging()
    {
        var shuttle = CreateShuttle(column: 4, battery: 50);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(50.5, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void Charging_ReachesTarget_StopsAndRemainsAtStation()
    {
        var shuttle = CreateShuttle(column: 4, battery: 89.5);

        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.FullyCharged, shuttle.ChargingState);
        Assert.Equal(new Position(2, 4, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void HandleCommand_WithMissingArgs_IsRejectedWithInvalidArgs()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo",
            JsonSerializer.SerializeToElement(new { row = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_ARGS", result.ErrorCode);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter ShuttleSimulatorTests`
Expected: 编译失败（`ShuttleSimulator` 构造签名不符）。

- [ ] **Step 3: 实现拒绝异常与基类钩子**

`CommandRejectedException.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>命令被拒绝（携带错误码），由基类转换为 TaskFailed。</summary>
public sealed class CommandRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
```

`SimulatedDeviceBase.HandleCommand` 的 catch 区域改为：

```csharp
DeviceCommandPlan? plan;
try
{
    plan = TryPlan(command, args);
}
catch (CommandRejectedException ex)
{
    return DeviceCommandResult.Rejected(ex.Code, ex.Message);
}
catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
{
    return DeviceCommandResult.Rejected("INVALID_ARGS", $"任务参数无效：{ex.Message}");
}
```

`Tick` 中的 `OnCommandFinished();` 改为：

```csharp
OnCommandFinished(events);
```

钩子签名改为：

```csharp
/// <summary>任务结束（成功或失败）时的附加逻辑（如更新载货/轿厢状态）。</summary>
protected virtual void OnCommandFinished(List<DeviceEvent> events) { }
```

- [ ] **Step 4: 实现穿梭车**

`ShuttleSimulator.cs` 完整替换：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>四向穿梭车：同层网格移动，命令 MoveTo/Fetch/Store/EnterHoist/ExitHoist。</summary>
public sealed class ShuttleSimulator : SimulatedDeviceBase
{
    private readonly GridMap _grid;
    private readonly SimulationWorld? _world;
    private TimeSpan _sinceStatusReport;
    private bool? _pendingLoadState;
    private string? _pendingHoistId;

    public ShuttleSimulator(
        DeviceSpec spec,
        GridMap grid,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _grid = grid;
        _world = world;
        BatteryLevel = Math.Clamp(spec.InitialBattery, 0, 100);
    }

    public double BatteryLevel { get; private set; }

    public ChargingState ChargingState { get; private set; } = ChargingState.NotCharging;

    public bool IsLoaded { get; private set; }

    public bool InHoist { get; private set; }

    public string? HoistId { get; private set; }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (InHoist && !IsCommand(command, DeviceCommands.ExitHoist))
            throw new CommandRejectedException("IN_HOIST", "穿梭车在提升机内，只能执行 ExitHoist");

        if (IsCommand(command, DeviceCommands.EnterHoist))
            return PlanEnterHoist(args);
        if (IsCommand(command, DeviceCommands.ExitHoist))
            return PlanExitHoist(args);

        var isMove = IsCommand(command, DeviceCommands.MoveTo);
        var isFetch = IsCommand(command, DeviceCommands.Fetch);
        var isStore = IsCommand(command, DeviceCommands.Store);
        if (!isMove && !isFetch && !isStore)
            return null;

        var targetRow = args.TryGetProperty("row", out var rowElement)
            ? rowElement.GetInt32()
            : CurrentPosition.Row;
        var targetColumn = args.GetProperty("column").GetInt32();
        if (args.TryGetProperty("layer", out var layerElement)
            && layerElement.GetInt32() != CurrentPosition.Layer)
            throw new CommandRejectedException("LAYER_MISMATCH", "穿梭车移动目标必须在同一层，跨层请乘提升机");

        var target = new Position(targetRow, targetColumn, CurrentPosition.Layer);
        var path = _grid.FindPath(CurrentPosition, target)
            ?? throw new CommandRejectedException("UNREACHABLE", "目标格不可达");
        var cells = path.Count - 1;

        var seconds = cells * Parameters.TravelSecondsPerCell;
        var drain = cells * Parameters.BatteryDrainPerCell;
        if (isFetch || isStore)
        {
            seconds += Parameters.ForkSecondsPerOperation;
            drain += Parameters.ForkBatteryDrain;
        }

        _pendingLoadState = isFetch ? true : isStore ? false : null;
        return new DeviceCommandPlan(command, TimeSpan.FromSeconds(seconds), drain, target);
    }

    private DeviceCommandPlan PlanEnterHoist(JsonElement args)
    {
        var hoistId = args.GetProperty("hoistId").GetString()
            ?? throw new InvalidOperationException("hoistId 不能为空");
        var lift = _world?.FindLift(hoistId)
            ?? throw new CommandRejectedException("UNKNOWN_HOIST", $"提升机不存在：{hoistId}");
        if (_world!.FindLoadedShuttle(hoistId) is not null || lift.State != DeviceState.Idle)
            throw new CommandRejectedException("HOIST_BUSY", "提升机忙");
        if (lift.CurrentPosition != CurrentPosition)
            throw new CommandRejectedException("NOT_AT_HOIST", "请先移动到井道口");

        _pendingHoistId = hoistId;
        return new DeviceCommandPlan(
            DeviceCommands.EnterHoist,
            TimeSpan.FromSeconds(Parameters.TravelSecondsPerCell),
            Parameters.BatteryDrainPerCell,
            CurrentPosition);
    }

    private DeviceCommandPlan PlanExitHoist(JsonElement args)
    {
        if (!InHoist || HoistId is null)
            throw new CommandRejectedException("NOT_IN_HOIST", "穿梭车不在提升机内");

        var targetRow = args.GetProperty("row").GetInt32();
        var targetColumn = args.GetProperty("column").GetInt32();
        var target = new Position(targetRow, targetColumn, CurrentPosition.Layer);
        if (!_grid.Contains(target.Layer, target.Row, target.Column))
            throw new CommandRejectedException("UNREACHABLE", "目标格越界");

        var path = _grid.FindPath(CurrentPosition, target)
            ?? throw new CommandRejectedException("UNREACHABLE", "目标格不可达");
        var cells = path.Count - 1;
        return new DeviceCommandPlan(
            DeviceCommands.ExitHoist,
            TimeSpan.FromSeconds(cells * Parameters.TravelSecondsPerCell),
            cells * Parameters.BatteryDrainPerCell,
            target);
    }

    protected override void OnCommandStarted() =>
        ChargingState = ChargingState.NotCharging;

    protected override void OnCommandFinished(List<DeviceEvent> events)
    {
        if (_pendingLoadState is bool loaded)
        {
            IsLoaded = loaded;
            _pendingLoadState = null;
        }

        if (LastCommand == DeviceCommands.EnterHoist && _pendingHoistId is not null)
        {
            HoistId = _pendingHoistId;
            _pendingHoistId = null;
            InHoist = true;
            _world!.Bind(HoistId, this);
        }
        else if (LastCommand == DeviceCommands.ExitHoist)
        {
            if (HoistId is not null)
                _world?.Unbind(this);
            InHoist = false;
            HoistId = null;
        }
    }

    protected override void ApplyBatteryCost(double cost) =>
        BatteryLevel = BatteryModel.Drain(BatteryLevel, cost);

    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        if (InHoist || State is DeviceState.Busy or DeviceState.Fault)
            return;

        var atStation = _grid.ChargingStations.Any(s =>
            s.Layer == CurrentPosition.Layer
            && s.Row == CurrentPosition.Row
            && s.Column == CurrentPosition.Column);

        if (!atStation)
        {
            if (ChargingState != ChargingState.NotCharging)
            {
                ChargingState = ChargingState.NotCharging;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            if (State != DeviceState.Idle || ChargingState != ChargingState.FullyCharged)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (State != DeviceState.Charging)
        {
            State = DeviceState.Charging;
            ChargingState = ChargingState.Charging;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }

        BatteryLevel = BatteryModel.Charge(BatteryLevel, Parameters.ChargeRatePerSecond, delta);
        _sinceStatusReport += delta;

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            BatteryLevel = Parameters.TargetChargeLevel;
            State = DeviceState.Idle;
            ChargingState = ChargingState.FullyCharged;
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
        else if (_sinceStatusReport >= TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds))
        {
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
    }

    /// <summary>提升机移动期间由 SimulationWorld 更新车的位置（车在轿厢内）。</summary>
    internal void SetPositionFromHoist(Position position) => CurrentPosition = position;

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, BatteryLevel, ChargingState,
            IsLoaded, InHoist, HoistId);

    private static bool IsCommand(string command, string expected) =>
        string.Equals(command, expected, StringComparison.OrdinalIgnoreCase);
}
```

`SimulatedDeviceBase` 需增加受保护属性记录当前命令：

```csharp
/// <summary>当前执行的命令名。</summary>
protected string? LastCommand { get; private set; }
```

并在 `HandleCommand` 中设置：

```csharp
_activeStepId = stepId;
LastCommand = plan.Command;
```

- [ ] **Step 5: 运行测试**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter ShuttleSimulatorTests`
Expected: 通过。

- [ ] **Step 6: 提交**

```bash
git add src/WcsDemo.DeviceSimulator/Devices tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs
git commit -m "feat: 穿梭车四向移动与载货状态"
```

---

### Task 4: 多提升机、轿厢绑定与事件路由

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Devices/SimulationWorld.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs`
- Modify: `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/ShuttleHoistTests.cs`

**Interfaces:**
- Consumes: `ShuttleSimulator.SetPositionFromHoist`、`ShuttleSimulator.InHoist/HoistId`、`LiftSimulator`。
- Produces: `SimulationWorld.FindLift(hoistId)`、`FindLoadedShuttle(hoistId)`、`Bind/Unbind`、`UpdateLoadedShuttleLayer`；提升机状态 `IsLoaded`；宿主按事件 `DeviceId` 路由到对应端口。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/ShuttleHoistTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleHoistTests
{
    private static (SimulationWorld World, ShuttleSimulator Shuttle, LiftSimulator Lift) Create()
    {
        var gridSpec = new GridSpec
        {
            DefaultType = GridCellType.Location,
            DefaultConnectivity = [GridDirection.East, GridDirection.West],
            Cells =
            [
                new GridCellSpec(1, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(1, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(1, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(1, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
                new GridCellSpec(2, 1, 1, GridCellType.HoistAccess, [GridDirection.South, GridDirection.East]),
                new GridCellSpec(2, 1, 2, GridCellType.ChargingStation, [GridDirection.South, GridDirection.West]),
                new GridCellSpec(2, 2, 1, GridCellType.Location, [GridDirection.North, GridDirection.East]),
                new GridCellSpec(2, 2, 2, GridCellType.Location, [GridDirection.North, GridDirection.West]),
            ],
        };
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 2),
            [
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1),
            ],
            Array.Empty<ChargingStationSpec>())
        {
            Grid = gridSpec,
        };
        var grid = GridMapBuilder.Build(layout);
        var world = new SimulationWorld(grid);
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 1),
            new SimulationParameters(), NoFaults(), world);
        var shuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 1),
            grid, new SimulationParameters(), NoFaults(), world);
        world.Register(lift);
        world.Register(shuttle);
        return (world, shuttle, lift);
    }

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    private static JsonElement EnterArgs(string hoistId) =>
        JsonSerializer.SerializeToElement(new { hoistId });

    private static JsonElement MoveArgs(int row, int column) =>
        JsonSerializer.SerializeToElement(new { row, column });

    [Fact]
    public void EnterHoist_BindsShuttleToLift()
    {
        var (world, shuttle, lift) = Create();

        var result = shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.True(result.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.True(shuttle.InHoist);
        Assert.Equal("LIFT-01", shuttle.HoistId);
        Assert.Same(shuttle, world.FindLoadedShuttle("LIFT-01"));
    }

    [Fact]
    public void LiftMoveTo_UpdatesLoadedShuttleLayer()
    {
        var (world, shuttle, lift) = Create();
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        lift.HandleCommand("step-2", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));
        var events = lift.Tick(TimeSpan.FromSeconds(4));

        Assert.Equal(2, shuttle.CurrentPosition.Layer);
        Assert.Contains(events, e => e is DeviceStatusChangedEvent status
                                     && status.Status.DeviceId == "SHUTTLE-01");
    }

    [Fact]
    public void ExitHoist_UnbindsAndMovesShuttle()
    {
        var (world, shuttle, lift) = Create();
        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        var result = shuttle.HandleCommand("step-2", "ExitHoist", MoveArgs(2, 1));
        Assert.True(result.Accepted);
        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.False(shuttle.InHoist);
        Assert.Null(shuttle.HoistId);
        Assert.Null(world.FindLoadedShuttle("LIFT-01"));
        Assert.Equal(new Position(2, 1, 1), shuttle.CurrentPosition);
    }

    [Fact]
    public void SecondShuttle_CannotEnterOccupiedLift()
    {
        var (world, shuttle, lift) = Create();
        var second = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-02", DeviceType.Shuttle, 5102, Row: 1, Column: 1),
            world.Grid, new SimulationParameters(), NoFaults(), world);
        world.Register(second);

        shuttle.HandleCommand("step-1", "EnterHoist", EnterArgs("LIFT-01"));
        shuttle.Tick(TimeSpan.FromSeconds(1));

        var result = second.HandleCommand("step-2", "EnterHoist", EnterArgs("LIFT-01"));
        Assert.False(result.Accepted);
        Assert.Equal("HOIST_BUSY", result.ErrorCode);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter ShuttleHoistTests`
Expected: 编译失败（`SimulationWorld` 不存在）。

- [ ] **Step 3: 实现 SimulationWorld**

`SimulationWorld.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备世界：共享网格、提升机登记与轿厢载车绑定。</summary>
public sealed class SimulationWorld(GridMap grid)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ISimulatedDevice> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LiftSimulator> _lifts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShuttleSimulator> _loaded = new(StringComparer.Ordinal);

    public GridMap Grid { get; } = grid;

    public void Register(ISimulatedDevice device)
    {
        lock (_gate)
        {
            _devices[device.DeviceId] = device;
            if (device is LiftSimulator lift)
                _lifts[lift.DeviceId] = lift;
        }
    }

    public LiftSimulator? FindLift(string hoistId)
    {
        lock (_gate)
            return _lifts.GetValueOrDefault(hoistId);
    }

    public ShuttleSimulator? FindLoadedShuttle(string hoistId)
    {
        lock (_gate)
            return _loaded.GetValueOrDefault(hoistId);
    }

    public void Bind(string hoistId, ShuttleSimulator shuttle)
    {
        lock (_gate)
            _loaded[hoistId] = shuttle;
    }

    public void Unbind(ShuttleSimulator shuttle)
    {
        lock (_gate)
        {
            var key = _loaded.FirstOrDefault(p => ReferenceEquals(p.Value, shuttle)).Key;
            if (key is not null)
                _loaded.Remove(key);
        }
    }

    /// <summary>提升机移动完成后同步轿厢内穿梭车的位置。</summary>
    public void UpdateLoadedShuttleLayer(string hoistId, int layer)
    {
        ShuttleSimulator? shuttle;
        LiftSimulator? lift;
        lock (_gate)
        {
            _loaded.TryGetValue(hoistId, out shuttle);
            _lifts.TryGetValue(hoistId, out lift);
        }

        if (shuttle is null || lift is null)
            return;

        shuttle.SetPositionFromHoist(
            new Position(lift.CurrentPosition.Row, lift.CurrentPosition.Column, layer));
    }
}
```

- [ ] **Step 4: 实现提升机**

`LiftSimulator.cs` 完整替换：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>提升机：命令 MoveTo，轿厢可载一台穿梭车。</summary>
public sealed class LiftSimulator : SimulatedDeviceBase
{
    private readonly SimulationWorld? _world;

    public LiftSimulator(
        DeviceSpec spec,
        SimulationParameters parameters,
        FaultInjector faultInjector,
        SimulationWorld? world = null)
        : base(spec, parameters, faultInjector)
    {
        _world = world;
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase))
            return null;

        var layer = args.GetProperty("layer").GetInt32();
        var floors = Math.Abs(layer - CurrentPosition.Layer);
        var target = new Position(CurrentPosition.Row, CurrentPosition.Column, layer);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(floors * Parameters.LiftSecondsPerLayer),
            0,
            target);
    }

    protected override void OnCommandFinished(List<DeviceEvent> events)
    {
        var shuttle = _world?.FindLoadedShuttle(DeviceId);
        if (shuttle is null)
            return;

        _world!.UpdateLoadedShuttleLayer(DeviceId, CurrentPosition.Layer);
        events.Add(new DeviceStatusChangedEvent(shuttle.Snapshot()));
    }

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, null, ChargingState.NotCharging,
            IsLoaded: _world?.FindLoadedShuttle(DeviceId) is not null);
}
```

- [ ] **Step 5: 更新 DeviceFactory**

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例与共享仿真世界。</summary>
public static class DeviceFactory
{
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector)
    {
        var parameters = layout.Simulation ?? new SimulationParameters();
        var grid = layout.GridMap ?? GridMapBuilder.Build(layout);
        var world = new SimulationWorld(grid);
        var bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);

        foreach (var spec in layout.Devices)
        {
            ISimulatedDevice device = spec.DeviceType switch
            {
                DeviceType.Shuttle => new ShuttleSimulator(spec, grid, parameters, faultInjector, world),
                DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector),
                DeviceType.Lift => new LiftSimulator(spec, parameters, faultInjector, world),
                _ => throw new InvalidDataException($"不支持的设备类型：{spec.DeviceType}"),
            };
            world.Register(device);
            bindings[device.DeviceId] = new DeviceBinding(device, spec.Port);
        }

        return bindings;
    }
}
```

- [ ] **Step 6: 事件按设备路由**

`SimulatorHostedService` 中主循环改为：

```csharp
foreach (var device in _registry.All)
{
    foreach (var deviceEvent in device.Tick(tick))
        Dispatch(deviceEvent);
}
```

`Dispatch` 改为：

```csharp
private void Dispatch(DeviceEvent deviceEvent)
{
    var binding = _registry.FindBinding(deviceEvent.DeviceId);
    if (binding is null)
        return;

    var envelope = deviceEvent switch
    {
        TaskCompletedEvent completed => Envelope.Create(
            MessageType.TaskCompleted, completed.DeviceId,
            new TaskCompletedPayload(completed.StepId), completed.StepId),
        TaskFailedEvent failed => Envelope.Create(
            MessageType.TaskFailed, failed.DeviceId,
            new TaskFailedPayload(failed.StepId, failed.ErrorCode, failed.Message), failed.StepId),
        DeviceStatusChangedEvent status => Envelope.Create(
            MessageType.StatusReport, status.Status.DeviceId,
            new StatusReportPayload(status.Status)),
        _ => null,
    };

    if (envelope is not null)
        _server.SendToPort(binding.Port, envelope);
}
```

- [ ] **Step 7: 运行测试**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests --filter ShuttleHoistTests`
Expected: 通过。

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests`
Expected: 除示例/热重载类用例需下一步更新外，单元用例通过。

- [ ] **Step 8: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests/ShuttleHoistTests.cs
git commit -m "feat: 多提升机轿厢与事件路由"
```

---

### Task 5: 示例布局、端到端用例与旧测试更新

**Files:**
- Modify: `src/WcsDemo.DeviceSimulator/layout.json`
- Modify: `tests/WcsDemo.DeviceSimulator.Tests/SimulatorEndToEndTests.cs`
- Modify: `tests/WcsDemo.DeviceSimulator.Tests/HotReloadEndToEndTests.cs`
- Create: `tests/WcsDemo.DeviceSimulator.Tests/GridShuttleEndToEndTests.cs`

**Interfaces:**
- Consumes: Task 1–4 的网格、载货、轿厢能力。
- Produces: 网格化示例布局；TCP 级「车乘提升机换层」与「分段移动」端到端用例。

- [ ] **Step 1: 更新示例布局 `layout.json`**

```json
{
  "version": 1,
  "warehouse": { "rows": 3, "columns": 4, "layers": 2 },
  "grid": {
    "defaultType": "Location",
    "defaultConnectivity": ["East", "West"],
    "cells": [
      { "layer": 1, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["East", "South"] },
      { "layer": 1, "row": 1, "column": 2, "type": "Aisle", "connectivity": ["East", "South", "West"] },
      { "layer": 1, "row": 1, "column": 3, "type": "ChargingStation", "connectivity": ["East", "South", "West"] },
      { "layer": 1, "row": 1, "column": 4, "type": "HoistAccess", "connectivity": ["South", "West"] },
      { "layer": 1, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East", "South"] },
      { "layer": 1, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "East", "South", "West"] },
      { "layer": 1, "row": 2, "column": 3, "type": "Location", "connectivity": ["North", "East", "South", "West"] },
      { "layer": 1, "row": 2, "column": 4, "type": "Location", "connectivity": ["North", "South", "West"] },
      { "layer": 1, "row": 3, "column": 1, "type": "Aisle", "connectivity": ["North", "East"] },
      { "layer": 1, "row": 3, "column": 2, "type": "Aisle", "connectivity": ["North", "East", "West"] },
      { "layer": 1, "row": 3, "column": 3, "type": "Buffer", "connectivity": ["North", "East", "West"] },
      { "layer": 1, "row": 3, "column": 4, "type": "HoistAccess", "connectivity": ["North", "West"] },
      { "layer": 2, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["East", "South"] },
      { "layer": 2, "row": 1, "column": 2, "type": "Aisle", "connectivity": ["East", "South", "West"] },
      { "layer": 2, "row": 1, "column": 3, "type": "ChargingStation", "connectivity": ["East", "South", "West"] },
      { "layer": 2, "row": 1, "column": 4, "type": "HoistAccess", "connectivity": ["South", "West"] },
      { "layer": 2, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East", "South"] },
      { "layer": 2, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "East", "South", "West"] },
      { "layer": 2, "row": 2, "column": 3, "type": "Location", "connectivity": ["North", "East", "South", "West"] },
      { "layer": 2, "row": 2, "column": 4, "type": "Location", "connectivity": ["North", "South", "West"] },
      { "layer": 2, "row": 3, "column": 1, "type": "Aisle", "connectivity": ["North", "East"] },
      { "layer": 2, "row": 3, "column": 2, "type": "Aisle", "connectivity": ["North", "East", "West"] },
      { "layer": 2, "row": 3, "column": 3, "type": "Buffer", "connectivity": ["North", "East", "West"] },
      { "layer": 2, "row": 3, "column": 4, "type": "HoistAccess", "connectivity": ["North", "West"] }
    ]
  },
  "devices": [
    { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
    { "deviceId": "SHUTTLE-02", "deviceType": "Shuttle", "port": 5102, "row": 2, "column": 4, "layer": 1, "initialBattery": 80 },
    { "deviceId": "CONVEYOR-01", "deviceType": "Conveyor", "port": 5201 },
    { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301, "row": 1, "column": 1, "layer": 1 },
    { "deviceId": "LIFT-02", "deviceType": "Lift", "port": 5302, "row": 1, "column": 4, "layer": 1 }
  ],
  "chargingStations": [],
  "simulation": {
    "travelSecondsPerCell": 1.0,
    "forkSecondsPerOperation": 2.0,
    "conveyorSecondsPerSegment": 1.5,
    "liftSecondsPerLayer": 4.0,
    "batteryDrainPerCell": 0.2,
    "forkBatteryDrain": 0.5,
    "chargeRatePerSecond": 0.5,
    "targetChargeLevel": 90,
    "statusReportIntervalSeconds": 5,
    "faultInjection": {
      "randomFailureRate": 0.01,
      "failOnTaskNumber": 0
    }
  }
}
```

> 说明：库位格联通含 `North`/`South` 才能从上下过道进入；这与「库位默认左右」不冲突——默认仅用于未覆盖格，示例显式绘制。

- [ ] **Step 2: 创建网格端到端测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/GridShuttleEndToEndTests.cs`：

```csharp
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class GridShuttleEndToEndTests : IAsyncLifetime
{
    private readonly string _layoutPath =
        Path.Combine(Path.GetTempPath(), $"wcs-grid-{Guid.NewGuid():N}.json");
    private IHost? _host;
    private int _shuttlePort;
    private int _liftPort;

    public async Task InitializeAsync()
    {
        _shuttlePort = GetFreePort();
        _liftPort = GetFreePortDifferentFrom(_shuttlePort);
        await File.WriteAllTextAsync(_layoutPath, $$"""
            {
              "version": 1,
              "warehouse": { "rows": 2, "columns": 2, "layers": 2 },
              "grid": {
                "defaultType": "Location",
                "defaultConnectivity": ["East", "West"],
                "cells": [
                  { "layer": 1, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["South", "East"] },
                  { "layer": 1, "row": 1, "column": 2, "type": "ChargingStation", "connectivity": ["South", "West"] },
                  { "layer": 1, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East"] },
                  { "layer": 1, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "West"] },
                  { "layer": 2, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["South", "East"] },
                  { "layer": 2, "row": 1, "column": 2, "type": "ChargingStation", "connectivity": ["South", "West"] },
                  { "layer": 2, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East"] },
                  { "layer": 2, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "West"] }
                ]
              },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{_shuttlePort}}, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
                { "deviceId": "LIFT-01", "deviceType": "Lift", "port": {{_liftPort}}, "row": 1, "column": 1, "layer": 1 }
              ],
              "chargingStations": [],
              "simulation": {
                "travelSecondsPerCell": 0.05,
                "forkSecondsPerOperation": 0.05,
                "liftSecondsPerLayer": 0.05,
                "faultInjection": { "randomFailureRate": 0 }
              }
            }
            """);

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:TickIntervalMilliseconds"] = "20",
                ["Simulator:LayoutPollIntervalSeconds"] = "3600",
                ["Simulator:HeartbeatIntervalSeconds"] = "3600",
                ["Simulator:Layout:FilePath"] = _layoutPath,
            }))
            .ConfigureServices((context, services) => services.AddDeviceSimulator(context.Configuration))
            .Build();

        await _host.StartAsync();

        var server = _host.Services.GetRequiredService<DeviceTcpServer>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!server.BoundPorts.Contains(_shuttlePort) || !server.BoundPorts.Contains(_liftPort))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("模拟器端口未启动");
            await Task.Delay(20);
        }
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
            await _host.StopAsync();
        _host?.Dispose();
        if (File.Exists(_layoutPath))
            File.Delete(_layoutPath);
    }

    [Fact]
    public async Task Shuttle_RidesLiftBetweenLayers()
    {
        using var shuttleClient = await ConnectAsync(_shuttlePort);
        using var liftClient = await ConnectAsync(_liftPort);
        var shuttle = shuttleClient.GetStream();
        var lift = liftClient.GetStream();

        // 空车从货架格移动到井道口（L1-R1-C1）
        await SendAsync(shuttle, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("MoveTo", new { row = 1, column = 1 }),
            "move-1"));
        await ReadUntilAsync(shuttle, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        await SendAsync(shuttle, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("EnterHoist", new { hoistId = "LIFT-01" }),
            "enter-1"));
        await ReadUntilAsync(shuttle, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        var entered = await ReadUntilAsync(shuttle, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        Assert.True(entered.Payload.GetProperty("status").GetProperty("inHoist").GetBoolean());

        await SendAsync(lift, Envelope.Create(
            MessageType.TaskRequest, "LIFT-01",
            TaskRequestPayload.For("MoveTo", new { layer = 2 }),
            "lift-1"));
        await ReadUntilAsync(lift, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        await SendAsync(shuttle, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("ExitHoist", new { row = 2, column = 1 }),
            "exit-1"));
        await ReadUntilAsync(shuttle, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        var exited = await ReadUntilAsync(shuttle, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var status = exited.Payload.GetProperty("status");
        Assert.False(status.GetProperty("inHoist").GetBoolean());
        Assert.Equal(2, status.GetProperty("position").GetProperty("layer").GetInt32());
    }

    [Fact]
    public async Task Shuttle_MovesSegmentBySegment()
    {
        using var client = await ConnectAsync(_shuttlePort);
        var stream = client.GetStream();

        // 分段下发：先向北一格，再向东一格
        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("MoveTo", new { row = 1, column = 1 }),
            "move-1"));
        await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("MoveTo", new { row = 1, column = 2 }),
            "move-2"));
        await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var position = status.Payload.GetProperty("status").GetProperty("position");
        Assert.Equal(1, position.GetProperty("row").GetInt32());
        Assert.Equal(2, position.GetProperty("column").GetInt32());
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return client;
    }

    private static async Task SendAsync(Stream stream, Envelope envelope)
    {
        await stream.WriteAsync(LengthPrefixCodec.Encode(envelope));
        await stream.FlushAsync();
    }

    private static async Task<Envelope> ReadUntilAsync(Stream stream, MessageType type, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            using var cts = new CancellationTokenSource(deadline - DateTime.UtcNow);
            var envelope = await LengthPrefixCodec.ReadAsync(stream, cts.Token);
            if (envelope is null)
                throw new IOException("连接已关闭");
            if (envelope.MessageType == type)
                return envelope;
        }
        throw new TimeoutException($"未收到 {type} 消息");
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int GetFreePortDifferentFrom(int existing)
    {
        while (true)
        {
            var port = GetFreePort();
            if (port != existing)
                return port;
        }
    }
}
```

- [ ] **Step 3: 更新旧端到端与热重载测试**

`SimulatorEndToEndTests` 与 `HotReloadEndToEndTests` 中的布局保持无 `grid`（兼容模式）。仅把 `Fetch` 参数改为 `new { row = 1, column = 2 }`（或保留 `{ column = 2 }`，`row` 缺省为当前位置），并把 `MoveTo`/`Fetch` 的耗时期望按每格 0.05 秒保持不变。旧布局车在 `row1`、`column1`，默认网格左右联通，`Fetch` 到 `column2` 仍为 1 格。

- [ ] **Step 4: 运行全量测试**

Run: `dotnet test tests/WcsDemo.DeviceSimulator.Tests`
Expected: 全部通过；示例布局可被 `FileLayoutSource` 校验（可用 `dotnet run --project src/WcsDemo.DeviceSimulator` 快速验证日志）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.DeviceSimulator/layout.json tests/WcsDemo.DeviceSimulator.Tests
git commit -m "test: 网格化示例布局与车乘提升机端到端用例"
```

---

### Task 6: 收尾与验收

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`（阶段 2.5 完成状态）
- Modify: `CLAUDE.md`（当前阶段）
- 无代码新增

**Interfaces:**
- Consumes: Task 1–5 全部能力。
- Produces: 阶段 2.5 验收结论与下一阶段（阶段 3）交接信息。

- [ ] **Step 1: 全量构建与测试**

Run:
```bash
dotnet build WcsDemoSolution.slnx
dotnet test WcsDemoSolution.slnx
```
Expected: 构建成功；Contracts 29 + DeviceSimulator 全部用例通过。

- [ ] **Step 2: 启动模拟器冒烟**

Run: `dotnet run --project src/WcsDemo.DeviceSimulator`
Expected: 日志显示 5 个端口（5101、5102、5201、5301、5302）监听、布局版本 1、示例布局校验通过；Ctrl+C 退出。

- [ ] **Step 3: 更新进度文档**

`progress.md`：
- 阶段总览中阶段 2.5 改为 ✅ 完成（日期、提交号、测试数）
- 当前状态改为「下一步：生成阶段 3（Domain + Infrastructure）实施计划」
- 待办移除已完成的阶段 2.5 条目

`CLAUDE.md`：
- 当前阶段改为阶段 2.5 已完成，下一步阶段 3

- [ ] **Step 4: 提交**

```bash
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: 阶段 2.5 收尾"
```

---

## 自审清单（执行前）

- [ ] 每个任务的测试先失败再实现
- [ ] `GridMapBuilder` 的兼容模式覆盖旧测试布局（无 `grid`）
- [ ] `ShuttleSimulator` 的 `Fetch/Store` 仅切换载货，不检查库存
- [ ] 提升机移动产生的穿梭车状态事件按车端口路由
- [ ] 示例布局每层恰好 1 个桩位、每台提升机每层有井道口格
- [ ] 端到端用例使用临时布局与动态端口，不依赖固定 sleep
