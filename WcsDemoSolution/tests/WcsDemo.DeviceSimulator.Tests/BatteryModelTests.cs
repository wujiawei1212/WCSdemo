using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class BatteryModelTests
{
    [Fact]
    public void Drain_SubtractsAndClampsAtZero()
    {
        Assert.Equal(54.0, BatteryModel.Drain(60, 6));
        Assert.Equal(0.0, BatteryModel.Drain(3, 10));
    }

    [Fact]
    public void Charge_AddsRateTimesSeconds()
    {
        Assert.Equal(45.0, BatteryModel.Charge(40, 0.5, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Charge_ClampsAtHundred()
    {
        Assert.Equal(100.0, BatteryModel.Charge(99, 0.5, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void DrainStandby_SubtractsRatePerMinuteAndClampsAtZero()
    {
        Assert.Equal(79.0, BatteryModel.DrainStandby(80.0, 1.0, TimeSpan.FromSeconds(60)), 6);
        Assert.Equal(79.5, BatteryModel.DrainStandby(80.0, 1.0, TimeSpan.FromSeconds(30)), 6);
        Assert.Equal(0.0, BatteryModel.DrainStandby(0.5, 1.0, TimeSpan.FromSeconds(60)), 6);
    }

    [Fact]
    public void DrainStandby_ZeroOrNonPositiveRateOrDelta_DoesNotDrain()
    {
        Assert.Equal(80.0, BatteryModel.DrainStandby(80.0, 0.0, TimeSpan.FromSeconds(60)), 6);
        Assert.Equal(80.0, BatteryModel.DrainStandby(80.0, -1.0, TimeSpan.FromSeconds(60)), 6);
        Assert.Equal(80.0, BatteryModel.DrainStandby(80.0, 1.0, TimeSpan.Zero), 6);
        Assert.Equal(80.0, BatteryModel.DrainStandby(80.0, 1.0, TimeSpan.FromSeconds(-5)), 6);
    }
}
