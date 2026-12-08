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
        var expectedBeijing = new DateTime(2026, 11, 25, 16, 0, 0, DateTimeKind.Unspecified);

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 10, 100, 5, 99, "MV-0001", occurredAt);

        Assert.Equal(InventoryTransactionType.Clearance, transaction.Type);
        Assert.Equal(1L, transaction.ItemId);
        Assert.Equal(10, transaction.Quantity);
        Assert.Equal(100L, transaction.ContainerId);
        Assert.Equal(5L, transaction.FromLocationId);
        Assert.Equal(99L, transaction.ToLocationId);
        Assert.Equal("MV-0001", transaction.OrderNo);
        Assert.Equal(expectedBeijing, transaction.OccurredAt);
        Assert.Equal(DateTimeKind.Unspecified, transaction.OccurredAt.Kind);
    }

    [Fact]
    public void Constructor_DefaultOccurredAt_IsBeijingNow()
    {
        var before = BeijingTime.Now;

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Move, 1, 1, null, 2, 3, null);

        Assert.InRange(transaction.OccurredAt, before, BeijingTime.Now);
        Assert.Equal(DateTimeKind.Unspecified, transaction.OccurredAt.Kind);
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

    [Fact]
    public void Constructor_WithBufferIds_KeepsFields()
    {
        var clearance = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 10, 100, 5, null, "MV-1", toBufferId: 2);
        var restore = new InventoryTransaction(
            InventoryTransactionType.Restore, 1, 10, 100, null, 5, "MV-2", fromBufferId: 2);

        Assert.Equal(5L, clearance.FromLocationId);
        Assert.Null(clearance.ToLocationId);
        Assert.Equal(2L, clearance.ToBufferId);

        Assert.Equal(2L, restore.FromBufferId);
        Assert.Equal(5L, restore.ToLocationId);
    }

    [Fact]
    public void Constructor_ConflictingLocationAndBuffer_Throws()
    {
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 1, 1, 5, null, null, fromBufferId: 2));
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 1, 1, null, 5, null, toBufferId: 2));
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 1, 1, 5, null, null, toBufferId: 0));
    }
}
