using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class DeviceStateSnapshotTests
{
    [Fact]
    public void Update_SetsAllFields()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        snapshot.Update(
            DeviceRunState.Busy, 80.5, row: 2, column: 3, layer: 1,
            isLoaded: true, inHoist: true, hoistId: "LIFT-01");

        Assert.Equal(DeviceRunState.Busy, snapshot.State);
        Assert.Equal(80.5, snapshot.BatteryLevel);
        Assert.Equal(2, snapshot.Row);
        Assert.Equal(3, snapshot.Column);
        Assert.Equal(1, snapshot.Layer);
        Assert.True(snapshot.IsLoaded);
        Assert.True(snapshot.InHoist);
        Assert.Equal("LIFT-01", snapshot.HoistId);
    }

    [Fact]
    public void Update_LeavingHoist_ClearsHoistId()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        snapshot.Update(DeviceRunState.Busy, 80, 1, 1, 1, true, true, "LIFT-01");

        snapshot.Update(DeviceRunState.Idle, 80, 2, 1, 2, true, false, "LIFT-01");

        Assert.False(snapshot.InHoist);
        Assert.Null(snapshot.HoistId);
    }

    [Fact]
    public void Update_InHoistWithoutHoistId_Throws()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        Assert.Throws<DomainException>(() =>
            snapshot.Update(DeviceRunState.Busy, 80, 1, 1, 1, true, true, null));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void Update_BatteryOutOfRange_Throws(double battery)
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        Assert.Throws<DomainException>(() =>
            snapshot.Update(DeviceRunState.Idle, battery, 1, 1, 1, false, false, null));
    }

    [Fact]
    public void Constructor_InvalidDeviceId_Throws()
    {
        Assert.Throws<DomainException>(() => new DeviceStateSnapshot("", DeviceKind.Shuttle));
    }

    [Fact]
    public void Update_SetsChargingStateAndKind()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        snapshot.Update(
            DeviceRunState.Charging, 65.5, 1, 3, 1,
            isLoaded: false, inHoist: false, hoistId: null,
            chargingState: DeviceChargingState.Charging,
            kind: DeviceKind.Lift);

        Assert.Equal(DeviceChargingState.Charging, snapshot.ChargingState);
        Assert.Equal(DeviceKind.Lift, snapshot.Kind);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Update_NonFiniteBattery_Throws(double battery)
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        Assert.Throws<DomainException>(() =>
            snapshot.Update(DeviceRunState.Idle, battery, 1, 1, 1, false, false, null));
    }
}
