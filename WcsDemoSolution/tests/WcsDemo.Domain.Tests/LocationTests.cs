using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class LocationTests
{
    [Fact]
    public void Constructor_CreatesFreeLocation()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Equal("R1-C01-L1", location.Code);
        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Fact]
    public void Lock_ThenOccupy_EndsOccupied()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        location.Lock();
        location.Occupy();

        Assert.Equal(LocationStatus.Occupied, location.Status);
    }

    [Fact]
    public void Occupy_WhenDisabled_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Disable();

        Assert.Throws<DomainException>(() => location.Occupy());
    }

    [Fact]
    public void Release_FromOccupied_BecomesFree()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Occupy();

        location.Release();

        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Fact]
    public void Release_FromFree_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Throws<DomainException>(() => location.Release());
    }

    [Fact]
    public void Enable_FromFree_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Throws<DomainException>(() => location.Enable());
    }

    [Fact]
    public void Disable_ThenEnable_ReturnsToFree()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        location.Disable();
        location.Enable();

        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Theory]
    [InlineData("", 1, 1, 1)]
    [InlineData("  ", 1, 1, 1)]
    [InlineData("R1-C01-L1", 0, 1, 1)]
    [InlineData("R1-C01-L1", 1, 0, 1)]
    [InlineData("R1-C01-L1", 1, 1, 0)]
    public void Constructor_InvalidArguments_Throws(string code, int row, int column, int layer)
    {
        Assert.Throws<DomainException>(() => new Location(code, row, column, layer));
    }

    [Fact]
    public void Reserve_FromOccupied_BecomesReserved()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Occupy();

        location.Reserve();

        Assert.Equal(LocationStatus.Reserved, location.Status);
    }

    [Fact]
    public void Reserve_FromFree_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Throws<DomainException>(() => location.Reserve());
    }

    [Fact]
    public void CancelReservation_FromReserved_ReturnsToOccupied()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Occupy();
        location.Reserve();

        location.CancelReservation();

        Assert.Equal(LocationStatus.Occupied, location.Status);
    }

    [Fact]
    public void Release_FromReserved_BecomesFree()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Occupy();
        location.Reserve();

        location.Release();

        Assert.Equal(LocationStatus.Free, location.Status);
    }
}
