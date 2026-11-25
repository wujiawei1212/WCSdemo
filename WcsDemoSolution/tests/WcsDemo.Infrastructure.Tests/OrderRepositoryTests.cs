using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class OrderRepositoryTests
{
    [Fact]
    public async Task InboundOrder_GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new InboundOrderRepository(db);
        var order = new InboundOrder("IN-0001");
        order.AddLine(1, 10);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var found = await repository.GetByNoAsync("IN-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
    }

    [Fact]
    public async Task OutboundOrder_GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new OutboundOrderRepository(db);
        var order = new OutboundOrder("OUT-0001");
        order.AddLine(1, 10);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var found = await repository.GetByNoAsync("OUT-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
    }

    [Fact]
    public async Task InventoryTransactions_ListByContainer_NewestFirst()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new InventoryTransactionRepository(db);
        var older = new InventoryTransaction(
            InventoryTransactionType.Move, 1, 1, 7, 2, 3, null,
            new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc));
        var newer = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 1, 7, 2, 99, "MV-1",
            new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc));
        await repository.AddAsync(older);
        await repository.AddAsync(newer);
        await db.SaveChangesAsync();

        var result = await repository.ListByContainerAsync(7);

        Assert.Equal(2, result.Count);
        Assert.Equal(InventoryTransactionType.Clearance, result[0].Type);
    }
}
