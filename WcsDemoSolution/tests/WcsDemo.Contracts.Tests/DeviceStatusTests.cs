using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class DeviceStatusTests
{
    [Fact]
    public void DeviceStatus_RoundTripsLoadedAndHoistFields()
    {
        var status = new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Busy,
            new Position(1, 2, 1), 80, ChargingState.NotCharging,
            IsLoaded: true, InHoist: true, HoistId: "LIFT-01");

        var json = JsonSerializer.Serialize(status, ProtocolJson.Options);
        var back = JsonSerializer.Deserialize<DeviceStatus>(json, ProtocolJson.Options)!;

        Assert.True(back.IsLoaded);
        Assert.True(back.InHoist);
        Assert.Equal("LIFT-01", back.HoistId);
    }

    [Fact]
    public void DeviceStatus_MissingNewFields_DefaultsToEmpty()
    {
        const string json = """{"deviceId":"SHUTTLE-01","deviceType":"Shuttle","state":"Idle"}""";

        var status = JsonSerializer.Deserialize<DeviceStatus>(json, ProtocolJson.Options)!;

        Assert.False(status.IsLoaded);
        Assert.False(status.InHoist);
        Assert.Null(status.HoistId);
    }
}
