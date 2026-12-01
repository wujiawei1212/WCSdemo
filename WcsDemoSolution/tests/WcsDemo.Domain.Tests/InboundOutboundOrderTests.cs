using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class InboundOutboundOrderTests
{
    [Fact]
    public void Inbound_AddLine_ThenAssignTarget()
    {
        var order = new InboundOrder("IN-0001");
        var line = order.AddLine(itemId: 1, quantity: 12);

        line.AssignTarget(9);

        Assert.Single(order.Lines);
        Assert.Equal(9L, line.TargetLocationId);
    }

    [Fact]
    public void Inbound_AddLine_AfterReceiving_Throws()
    {
        var order = new InboundOrder("IN-0001");
        order.AddLine(1, 5);
        order.StartReceiving();

        Assert.Throws<DomainException>(() => order.AddLine(1, 1));
    }

    [Fact]
    public void Inbound_StartReceivingWithoutLines_Throws()
    {
        var order = new InboundOrder("IN-0001");

        Assert.Throws<DomainException>(() => order.StartReceiving());
    }

    [Fact]
    public void Inbound_TransitionsInOrder()
    {
        var order = new InboundOrder("IN-0001");
        order.AddLine(1, 5);

        order.StartReceiving();
        order.Complete();

        Assert.Equal(InboundOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Inbound_CompleteFromCreated_Throws()
    {
        var order = new InboundOrder("IN-0001");

        Assert.Throws<DomainException>(() => order.Complete());
    }

    [Fact]
    public void Inbound_CancelFromCompleted_Throws()
    {
        var order = new InboundOrder("IN-0001");
        order.AddLine(1, 5);
        order.StartReceiving();
        order.Complete();

        Assert.Throws<DomainException>(() => order.Cancel());
    }

    [Fact]
    public void InboundLine_AssignTargetTwice_Throws()
    {
        var order = new InboundOrder("IN-0001");
        var line = order.AddLine(1, 1);
        line.AssignTarget(9);

        Assert.Throws<DomainException>(() => line.AssignTarget(10));
    }

    [Fact]
    public void Outbound_TransitionsInOrder()
    {
        var order = new OutboundOrder("OUT-0001");
        order.AddLine(1, 5);

        order.Allocate();
        order.StartPicking();
        order.Complete();

        Assert.Equal(OutboundOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Outbound_AllocateWithoutLines_Throws()
    {
        var order = new OutboundOrder("OUT-0001");

        Assert.Throws<DomainException>(() => order.Allocate());
    }

    [Fact]
    public void Outbound_PickingFromCreated_Throws()
    {
        var order = new OutboundOrder("OUT-0001");

        Assert.Throws<DomainException>(() => order.StartPicking());
    }

    [Fact]
    public void Outbound_CancelFromAllocated_Succeeds()
    {
        var order = new OutboundOrder("OUT-0001");
        order.AddLine(1, 5);
        order.Allocate();

        order.Cancel();

        Assert.Equal(OutboundOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Outbound_AddLine_AfterAllocate_Throws()
    {
        var order = new OutboundOrder("OUT-0001");
        order.AddLine(1, 5);
        order.Allocate();

        Assert.Throws<DomainException>(() => order.AddLine(1, 1));
    }

    [Fact]
    public void OutboundLine_Reserve_SetsContainerAndSource()
    {
        var order = new OutboundOrder("OUT-0001");
        var line = order.AddLine(1, 5);

        line.Reserve(containerId: 10, sourceLocationId: 3);

        Assert.Equal(10L, line.ContainerId);
        Assert.Equal(3L, line.SourceLocationId);
    }

    [Fact]
    public void OutboundLine_ReserveTwice_Throws()
    {
        var order = new OutboundOrder("OUT-0001");
        var line = order.AddLine(1, 5);
        line.Reserve(10, 3);

        Assert.Throws<DomainException>(() => line.Reserve(11, 4));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Orders_InvalidOrderNo_Throw(string orderNo)
    {
        Assert.Throws<DomainException>(() => new InboundOrder(orderNo));
        Assert.Throws<DomainException>(() => new OutboundOrder(orderNo));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 0)]
    [InlineData(0, -2)]
    public void OrderLines_InvalidArguments_Throw(long itemId, int quantity)
    {
        var inbound = new InboundOrder("IN-0001");
        var outbound = new OutboundOrder("OUT-0001");

        Assert.Throws<DomainException>(() => inbound.AddLine(itemId, quantity));
        Assert.Throws<DomainException>(() => outbound.AddLine(itemId, quantity));
    }

    [Fact]
    public void Inbound_ConstructorAndBindConveyor_TrimAndSetSourceConveyorId()
    {
        var orderWithPort = new InboundOrder("IN-0002", "  CV-01  ");
        Assert.Equal("CV-01", orderWithPort.SourceConveyorId);

        var order = new InboundOrder("IN-0003");
        Assert.Null(order.SourceConveyorId);

        order.BindConveyor("  CV-02  ");
        Assert.Equal("CV-02", order.SourceConveyorId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Inbound_BindConveyor_Blank_Throws(string conveyorId)
    {
        var order = new InboundOrder("IN-0004");

        Assert.Throws<DomainException>(() => order.BindConveyor(conveyorId));
        Assert.Throws<DomainException>(() => new InboundOrder("IN-0005", conveyorId));
    }

    [Fact]
    public void Inbound_BindConveyor_ExceedingMaxLength_Throws()
    {
        var order = new InboundOrder("IN-0006");
        var tooLong = new string('C', 33);

        Assert.Throws<DomainException>(() => order.BindConveyor(tooLong));
        Assert.Throws<DomainException>(() => new InboundOrder("IN-0007", tooLong));
    }

    [Fact]
    public void Inbound_BindConveyor_WhenNotCreated_Throws()
    {
        var order = new InboundOrder("IN-0008");
        order.AddLine(1, 5);
        order.StartReceiving();

        Assert.Throws<DomainException>(() => order.BindConveyor("CV-01"));
    }

    [Fact]
    public void OutboundLine_AssignConveyor_TrimsAndValidates()
    {
        var order = new OutboundOrder("OUT-0002");
        var line = order.AddLine(1, 5);
        Assert.Null(line.TargetConveyorId);

        line.AssignConveyor("  CV-OUT-01  ");
        Assert.Equal("CV-OUT-01", line.TargetConveyorId);

        Assert.Throws<DomainException>(() => line.AssignConveyor(""));
        Assert.Throws<DomainException>(() => line.AssignConveyor("   "));
        Assert.Throws<DomainException>(() => line.AssignConveyor(new string('C', 33)));
    }
}
