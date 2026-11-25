using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class InventoryTransactionTests
{
    [Fact]
    public void Constructor_KeepsAllFields()
    {
        var occurredAt = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 10, 100, 5, 99, "MV-0001", occurredAt);

        Assert.Equal(InventoryTransactionType.Clearance, transaction.Type);
        Assert.Equal(1L, transaction.ItemId);
        Assert.Equal(10, transaction.Quantity);
        Assert.Equal(100L, transaction.ContainerId);
        Assert.Equal(5L, transaction.FromLocationId);
        Assert.Equal(99L, transaction.ToLocationId);
        Assert.Equal("MV-0001", transaction.OrderNo);
        Assert.Equal(occurredAt, transaction.OccurredAt);
    }

    [Fact]
    public void Constructor_DefaultOccurredAt_IsUtcNow()
    {
        var before = DateTime.UtcNow;

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Move, 1, 1, null, 2, 3, null);

        Assert.InRange(transaction.OccurredAt, before, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, transaction.OccurredAt.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Constructor_NonPositiveQuantity_Throws(int quantity)
    {
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Inbound, 1, quantity, null, null, 5, null));
    }

    [Fact]
    public void Constructor_InvalidItem_Throws()
    {
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Inbound, 0, 1, null, null, 5, null));
    }
}
