using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Infrastructure.Persistence.Repositories;

namespace WcsDemo.Wms.Tests.TestDoubles;

/// <summary>WMS 单元测试内存数据库上下文与仓储双替身。</summary>
internal sealed class InMemoryWmsTestContext : IAsyncDisposable
{
    public WcsDbContext Db { get; }
    public IUnitOfWork UnitOfWork => Db;
    public IItemRepository Items { get; }
    public ILocationRepository Locations { get; }
    public IContainerRepository Containers { get; }
    public IInventoryTransactionRepository Transactions { get; }
    public IMoveOrderRepository MoveOrders { get; }
    public IInboundOrderRepository InboundOrders { get; }
    public IOutboundOrderRepository OutboundOrders { get; }
    public ITransferTaskRepository Tasks { get; }
    public ITaskStepRepository TaskSteps { get; }
    public ITaskEventRepository TaskEvents { get; }
    public IDeviceStateSnapshotRepository Snapshots { get; }
    public ILayoutRepository Layouts { get; }
    public IChargingPolicyRepository ChargingPolicies { get; }
    public ISimulationSettingRepository SimulationSettings { get; }
    public IOperationLogRepository OperationLogs { get; }

    public InMemoryWmsTestContext()
    {
        var options = new DbContextOptionsBuilder<WcsDbContext>()
            .UseInMemoryDatabase($"wms-tests-{Guid.NewGuid():N}")
            .Options;
        Db = new WcsDbContext(options);
        Items = new ItemRepository(Db);
        Locations = new LocationRepository(Db);
        Containers = new ContainerRepository(Db);
        Transactions = new InventoryTransactionRepository(Db);
        MoveOrders = new MoveOrderRepository(Db);
        InboundOrders = new InboundOrderRepository(Db);
        OutboundOrders = new OutboundOrderRepository(Db);
        Tasks = new TransferTaskRepository(Db);
        TaskSteps = new TaskStepRepository(Db);
        TaskEvents = new TaskEventRepository(Db);
        Snapshots = new DeviceStateSnapshotRepository(Db);
        Layouts = new LayoutRepository(Db);
        ChargingPolicies = new ChargingPolicyRepository(Db);
        SimulationSettings = new SimulationSettingRepository(Db);
        OperationLogs = new OperationLogRepository(Db);
    }

    /// <summary>
    /// 初始化 3×4×2 标准网格布局：
    /// Row 1: (1,1)HoistAccess - (1,2)Aisle - (1,3)ChargingStation - (1,4)HoistAccess
    /// Row 2: (2,1..4) Location
    /// Row 3: (3,1)Aisle - (3,2)Aisle - (3,3)Buffer - (3,4)Buffer
    /// </summary>
    public async Task<long> SeedStandardLayoutAsync(
        bool singleEntryRow2 = false,
        int bufferCapacity = 1,
        int buffersPerLayer = 2)
    {
        var warehouse = new Warehouse("测试仓", 3, 4, 2);
        await Layouts.AddWarehouseAsync(warehouse);
        await Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await Layouts.AddVersionAsync(version);
        await Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>();
        var buffers = new List<BufferPosition>();
        var stations = new List<ChargingStation>();
        var locations = new List<Location>();

        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess,
                GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle,
                singleEntryRow2
                    ? GridDirection.East | GridDirection.West
                    : GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.ChargingStation,
                singleEntryRow2
                    ? GridDirection.East | GridDirection.West
                    : GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.HoistAccess,
                singleEntryRow2
                    ? GridDirection.West
                    : GridDirection.South | GridDirection.West));

            if (singleEntryRow2)
            {
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.West));
            }
            else
            {
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            }

            cells.Add(new GridCell(version.Id, layer, 3, 1, GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East : GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East | GridDirection.West : GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 3,
                buffersPerLayer >= 1 ? GridCellKind.Buffer : GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East | GridDirection.West : GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 4,
                buffersPerLayer >= 2 ? GridCellKind.Buffer : GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.West : GridDirection.North | GridDirection.West));

            stations.Add(new ChargingStation(version.Id, $"CHG-L{layer}", layer, 1, 3));
            if (buffersPerLayer >= 1)
                buffers.Add(new BufferPosition(version.Id, $"BUF-L{layer}-R3-C3", layer, 3, 3, bufferCapacity));
            if (buffersPerLayer >= 2)
                buffers.Add(new BufferPosition(version.Id, $"BUF-L{layer}-R3-C4", layer, 3, 4, bufferCapacity));

            for (var col = 1; col <= 4; col++)
                locations.Add(new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer));
        }

        await Layouts.AddGridCellsAsync(cells);
        await Layouts.AddChargingStationsAsync(stations);
        if (buffers.Count > 0)
            await Layouts.AddBufferPositionsAsync(buffers);
        await Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 80),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        ]);
        await Locations.AddRangeAsync(locations);
        await ChargingPolicies.AddAsync(new ChargingPolicy());
        await SimulationSettings.AddAsync(new SimulationSetting());
        await Db.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>
    /// 初始化 2×4×1 盲巷道布局（缓冲位通路不受 Row 2 货物阻挡）：
    /// Row 1: (1,1)HoistAccess - (1,2)Aisle/Buffer(当 buffersPerLayer>=2) - (1,3)ChargingStation - (1,4)Buffer(当 buffersPerLayer>=1)
    /// Row 2: (2,1)Location 仅北连 (1,1)，向东串联 (2,2)-(2,3)-(2,4)
    /// </summary>
    public async Task<long> SeedBlindAlleyLayoutAsync(
        int bufferCapacity = 1,
        int buffersPerLayer = 1)
    {
        var warehouse = new Warehouse("测试盲巷道仓", 2, 4, 1);
        await Layouts.AddWarehouseAsync(warehouse);
        await Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await Layouts.AddVersionAsync(version);
        await Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>
        {
            new(version.Id, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South),
            new(version.Id, 1, 1, 2, buffersPerLayer >= 2 ? GridCellKind.Buffer : GridCellKind.Aisle,
                GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 1, 4, buffersPerLayer >= 1 ? GridCellKind.Buffer : GridCellKind.Aisle,
                GridDirection.West),

            new(version.Id, 1, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East),
            new(version.Id, 1, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West),
            new(version.Id, 1, 2, 4, GridCellKind.Location, GridDirection.West),
        };

        var buffers = new List<BufferPosition>();
        if (buffersPerLayer >= 1)
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R1-C4", 1, 1, 4, bufferCapacity));
        if (buffersPerLayer >= 2)
            buffers.Add(new BufferPosition(version.Id, "BUF-L1-R1-C2", 1, 1, 2, bufferCapacity));

        var locations = new List<Location>();
        for (var col = 1; col <= 4; col++)
            locations.Add(new Location($"R2-C{col:D2}-L01", 2, col, 1));

        await Layouts.AddGridCellsAsync(cells);
        await Layouts.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L1", 1, 1, 3)]);
        if (buffers.Count > 0)
            await Layouts.AddBufferPositionsAsync(buffers);
        await Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 80),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
        ]);
        await Locations.AddRangeAsync(locations);
        await ChargingPolicies.AddAsync(new ChargingPolicy());
        await SimulationSettings.AddAsync(new SimulationSetting());
        await Db.SaveChangesAsync();
        return version.Id;
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
