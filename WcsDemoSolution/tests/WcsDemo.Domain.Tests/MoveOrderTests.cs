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
        order.Start();

        Assert.Throws<DomainException>(() => order.AddLine(1, 2, 3));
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
        Assert.Equal(7L, line.TargetLocationId);
    }

    [Fact]
    public void Start_ThenComplete_Succeeds()
    {
        var order = new MoveOrder("MV-0001");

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
        order.Start();

        order.Cancel();

        Assert.Equal(MoveOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Fail_FromCompleted_Throws()
    {
        var order = new MoveOrder("MV-0001");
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
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_InvalidOrderNo_Throws(string orderNo)
    {
        Assert.Throws<DomainException>(() => new MoveOrder(orderNo));
    }

    [Fact]
    public void AddLine_InvalidIds_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.AddLine(0, 5, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 0, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 5, 0));
    }
}
