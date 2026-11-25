using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class ContainerTests
{
    [Fact]
    public void Constructor_StartsInStockAtLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingLocationId);
    }

    [Fact]
    public void StageTo_SetsStagingFieldsAndLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.StageTo(99, 5, 42);

        Assert.Equal(ContainerStatus.Staged, container.Status);
        Assert.Equal(99L, container.LocationId);
        Assert.Equal(99L, container.StagingLocationId);
        Assert.Equal(5L, container.OriginalLocationId);
        Assert.Equal(42L, container.StagedByTaskId);
    }

    [Fact]
    public void RestoreTo_ClearsStagingFields()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        container.RestoreTo(5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingLocationId);
        Assert.Null(container.OriginalLocationId);
        Assert.Null(container.StagedByTaskId);
    }

    [Fact]
    public void StageTo_WhenAlreadyStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.StageTo(98, 5, 43));
    }

    [Fact]
    public void StageTo_WithWrongOriginalLocation_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Throws<DomainException>(() => container.StageTo(99, 6, 42));
        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
    }

    [Fact]
    public void RestoreTo_WrongLocation_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.RestoreTo(6));
        Assert.Equal(ContainerStatus.Staged, container.Status);
        Assert.Equal(5L, container.OriginalLocationId);
    }

    [Fact]
    public void RestoreTo_WhenNotStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Throws<DomainException>(() => container.RestoreTo(5));
    }

    [Fact]
    public void MoveTo_ChangesLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.MoveTo(7);

        Assert.Equal(7L, container.LocationId);
    }

    [Fact]
    public void Ship_FromStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.Ship());
    }

    [Fact]
    public void Ship_ClearsLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.Ship();

        Assert.Equal(ContainerStatus.Outbound, container.Status);
        Assert.Null(container.LocationId);
    }

    [Theory]
    [InlineData("", 1, 10, 5)]
    [InlineData("TRAY-0001", 1, 0, 5)]
    [InlineData("TRAY-0001", 1, -1, 5)]
    [InlineData("TRAY-0001", 1, 10, 0)]
    public void Constructor_InvalidArguments_Throws(string barcode, long itemId, int quantity, long locationId)
    {
        Assert.Throws<DomainException>(() => new Container(barcode, itemId, quantity, locationId));
    }
}
