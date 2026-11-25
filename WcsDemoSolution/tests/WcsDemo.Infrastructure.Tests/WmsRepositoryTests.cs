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
}
