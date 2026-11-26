using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class ItemRepositoryTests
{
    [Fact]
    public async Task GetBySku_ReturnsItem()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ItemRepository(db);
        var item = new Item("SKU-001", "演示物料");
        await repository.AddAsync(item);
        await db.SaveChangesAsync();

        var found = await repository.GetBySkuAsync("SKU-001");

        Assert.NotNull(found);
        Assert.Equal(item.Id, found!.Id);
        Assert.Equal("演示物料", found.Name);
    }
}

public class LocationRepositoryTests
{
    [Fact]
    public async Task ListByStatus_ReturnsOnlyMatchingLocations()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new LocationRepository(db);
        var free = new Location("R1-C01-L1", 1, 1, 1);
        var occupied = new Location("R1-C02-L1", 1, 2, 1);
        occupied.Occupy();
        await repository.AddRangeAsync([free, occupied]);
        await db.SaveChangesAsync();

        var result = await repository.ListByStatusAsync(LocationStatus.Occupied);

        Assert.Single(result);
        Assert.Equal(occupied.Id, result[0].Id);
    }

    [Fact]
    public async Task GetByCode_ReturnsLocation()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new LocationRepository(db);
        await repository.AddRangeAsync([new Location("R1-C01-L1", 1, 1, 1)]);
        await db.SaveChangesAsync();

        var found = await repository.GetByCodeAsync("R1-C01-L1");

        Assert.NotNull(found);
        Assert.Equal(1, found!.Row);
    }
}

public class ContainerRepositoryTests
{
    [Fact]
    public async Task ListStagedByParentTask_ReturnsStagedContainersOfTask()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ContainerRepository(db);
        var staged = new Container("TRAY-1", 1, 5, 10);
        staged.StageTo(99, 10, 42);
        var other = new Container("TRAY-2", 1, 5, 11);
        other.StageTo(98, 11, 43);
        await repository.AddAsync(staged);
        await repository.AddAsync(other);
        await db.SaveChangesAsync();

        var result = await repository.ListStagedByParentTaskAsync(42);

        Assert.Single(result);
        Assert.Equal("TRAY-1", result[0].Barcode);
    }

    [Fact]
    public async Task GetByLocation_ReturnsContainer()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ContainerRepository(db);
        var container = new Container("TRAY-1", 1, 5, 10);
        await repository.AddAsync(container);
        await db.SaveChangesAsync();

        var found = await repository.GetByLocationAsync(10);

        Assert.NotNull(found);
        Assert.Equal(container.Id, found!.Id);
    }

    [Fact]
    public async Task StagedContainer_DoesNotCollideWithLocationId_AndListsByBuffer()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ContainerRepository(db);
        var staged = new Container("TRAY-1", 1, 5, locationId: 10);
        staged.StageTo(bufferPositionId: 1, originalLocationId: 10, parentTaskId: 42);
        await repository.AddAsync(staged);
        await db.SaveChangesAsync();

        Assert.Null(await repository.GetByLocationAsync(1));
        Assert.Null(await repository.GetByLocationAsync(10));
        var byBuffer = await repository.ListByStagingBufferAsync(1);
        Assert.Single(byBuffer);
        Assert.Equal("TRAY-1", byBuffer[0].Barcode);
    }
}

public class MoveOrderRepositoryTests
{
    [Fact]
    public async Task GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new MoveOrderRepository(db);
        var order = new MoveOrder("MV-0001");
        order.AddLine(1, 2, 3);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var found = await repository.GetByNoAsync("MV-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
        Assert.Equal(3, found.Lines.Single().TargetLocationId);
    }

    [Fact]
    public async Task ListByStatus_ReturnsCreatedOrders()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new MoveOrderRepository(db);
        var created = new MoveOrder("MV-0001");
        created.AddLine(1, 2, 3);
        var completed = new MoveOrder("MV-0002");
        completed.AddLine(2, 4, 5);
        completed.Start();
        completed.Complete();
        await repository.AddAsync(created);
        await repository.AddAsync(completed);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await repository.ListByStatusAsync(MoveOrderStatus.Created);

        Assert.Single(result);
        Assert.Equal("MV-0001", result[0].OrderNo);
        Assert.Single(result[0].Lines);
        Assert.Equal(3, result[0].Lines.Single().TargetLocationId);
    }

    [Fact]
    public async Task ClearanceAndRestoreLines_PersistDistinctBufferIds()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new MoveOrderRepository(db);
        var clearance = new MoveOrder("MV-CLR", parentTaskId: 10);
        clearance.AddClearanceLine(containerId: 1, sourceLocationId: 5, targetBufferId: 2);
        var restore = new MoveOrder("MV-RST", parentTaskId: 10);
        restore.AddRestoreLine(containerId: 1, sourceBufferId: 2, targetLocationId: 5);
        await repository.AddAsync(clearance);
        await repository.AddAsync(restore);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var loadedClearance = await repository.GetByNoAsync("MV-CLR");
        var loadedRestore = await repository.GetByNoAsync("MV-RST");

        Assert.Equal(2L, loadedClearance!.Lines.Single().TargetBufferId);
        Assert.Null(loadedClearance.Lines.Single().TargetLocationId);
        Assert.Equal(2L, loadedRestore!.Lines.Single().SourceBufferId);
        Assert.Null(loadedRestore.Lines.Single().SourceLocationId);
    }
}
