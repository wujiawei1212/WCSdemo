using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class MoveOrderTests
{
    [Fact]
    public void AddLine_RequiresCreatedStatus()
    {
        var order = new MoveOrder("MV-0001");
        order.AddLine(1, 2, 3);
        order.Start();

        Assert.Throws<DomainException>(() => order.AddLine(1, 2, 3));
    }

    [Fact]
    public void Start_WithoutLines_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.Start());
    }

    [Fact]
    public void AddLine_AppendsLine()
    {
        var order = new MoveOrder("MV-0001");

        var line = order.AddLine(10, 5, 7);

        Assert.Single(order.Lines);
        Assert.Same(line, order.Lines.Single());
        Assert.Equal(10L, line.ContainerId);
        Assert.Equal(5L, line.SourceLocationId);
        Assert.Null(line.SourceBufferId);
        Assert.Equal(7L, line.TargetLocationId);
        Assert.Null(line.TargetBufferId);
    }

    [Fact]
    public void AddClearanceAndRestoreLines_UseDistinctSlots()
    {
        var clearanceOrder = new MoveOrder("MV-CLR-1", parentTaskId: 42);
        var clearanceLine = clearanceOrder.AddClearanceLine(10, sourceLocationId: 5, targetBufferId: 1);

        Assert.Equal(5L, clearanceLine.SourceLocationId);
        Assert.Null(clearanceLine.SourceBufferId);
        Assert.Null(clearanceLine.TargetLocationId);
        Assert.Equal(1L, clearanceLine.TargetBufferId);

        var restoreOrder = new MoveOrder("MV-RST-1", parentTaskId: 42);
        var restoreLine = restoreOrder.AddRestoreLine(10, sourceBufferId: 1, targetLocationId: 5);

        Assert.Null(restoreLine.SourceLocationId);
        Assert.Equal(1L, restoreLine.SourceBufferId);
        Assert.Equal(5L, restoreLine.TargetLocationId);
        Assert.Null(restoreLine.TargetBufferId);
    }

    [Fact]
    public void Start_ThenComplete_Succeeds()
    {
        var order = new MoveOrder("MV-0001");
        order.AddLine(10, 5, 7);

        order.Start();
        order.Complete();

        Assert.Equal(MoveOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Complete_FromCreated_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.Complete());
    }

    [Fact]
    public void Cancel_FromExecuting_Succeeds()
    {
        var order = new MoveOrder("MV-0001");
        order.AddLine(10, 5, 7);
        order.Start();

        order.Cancel();

        Assert.Equal(MoveOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Fail_FromCompleted_Throws()
    {
        var order = new MoveOrder("MV-0001");
        order.AddLine(10, 5, 7);
        order.Start();
        order.Complete();

        Assert.Throws<DomainException>(() => order.Fail());
    }

    [Fact]
    public void ParentTaskId_IsKeptForClearanceOrders()
    {
        var order = new MoveOrder("MV-0002", parentTaskId: 42);

        Assert.Equal(42L, order.ParentTaskId);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Constructor_InvalidParentTaskId_Throws(long parentTaskId)
    {
        Assert.Throws<DomainException>(() => new MoveOrder("MV-0002", parentTaskId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_InvalidOrderNo_Throws(string orderNo)
    {
        Assert.Throws<DomainException>(() => new MoveOrder(orderNo));
    }

    [Fact]
    public void AddLine_InvalidIdsOrSameSlot_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.AddLine(0, 5, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 0, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 5, 0));
        Assert.Throws<DomainException>(() => order.AddLine(10, 5, 5));
        Assert.Throws<DomainException>(() => order.AddClearanceLine(10, 5, 0));
        Assert.Throws<DomainException>(() => order.AddRestoreLine(10, 0, 5));
    }

    [Fact]
    public void Restart_FromFailed_TransitionsToExecuting()
    {
        var order = new MoveOrder("MV-0003");
        order.AddLine(10, 5, 7);
        order.Start();
        order.Fail();

        order.Restart();

        Assert.Equal(MoveOrderStatus.Executing, order.Status);
    }

    [Fact]
    public void Restart_FromNonFailed_Throws()
    {
        var order = new MoveOrder("MV-0004");
        order.AddLine(10, 5, 7);

        Assert.Throws<DomainException>(() => order.Restart());
    }
}
