using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class DeviceRegistryTests
{
    private static SimulatorLayout Layout => new(
        Version: 1,
        Warehouse: new WarehouseSpec(2, 10, 5),
        Devices:
        [
            new DeviceSpec("SHUTTLE-01", Contracts.Devices.DeviceType.Shuttle, 5101, Row: 1),
            new DeviceSpec("SHUTTLE-02", Contracts.Devices.DeviceType.Shuttle, 5102, Row: 2),
            new DeviceSpec("LIFT-01", Contracts.Devices.DeviceType.Lift, 5301),
        ],
        ChargingStations: [new ChargingStationSpec(1, 10)])
    {
        Simulation = new SimulationParameters { TravelSecondsPerCell = 0.5 },
    };

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    [Fact]
    public void DeviceFactory_CreatesDevicesAndPortBindings()
    {
        var bindings = DeviceFactory.Create(Layout, NoFaults());

        Assert.Equal(3, bindings.Count);
        Assert.Equal(5102, bindings["SHUTTLE-02"].Port);
        Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
    }

    [Fact]
    public void DeviceFactory_PassesSimulationParameters()
    {
        var bindings = DeviceFactory.Create(Layout, NoFaults());
        var shuttle = (ShuttleSimulator)bindings["SHUTTLE-01"].Device;

        shuttle.HandleCommand("step-1", "MoveTo",
            System.Text.Json.JsonSerializer.SerializeToElement(new { column = 3, layer = 1 }));

        // 2 格 × 0.5s = 1s（布局中的自定义参数生效）
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Registry_Replace_UpdatesLookupsAndPorts()
    {
        var registry = new DeviceRegistry();
        registry.Replace(DeviceFactory.Create(Layout, NoFaults()));

        Assert.Equal(3, registry.All.Count);
        Assert.Equal(new[] { 5101, 5102, 5301 }, registry.Ports);
        Assert.NotNull(registry.Find("SHUTTLE-02"));
        Assert.Equal(5101, registry.FindBinding("SHUTTLE-01")!.Port);
        Assert.Single(registry.FindByPort(5101));
        Assert.Equal("SHUTTLE-01", registry.FindByPort(5101)[0].DeviceId);
        Assert.Empty(registry.FindByPort(5999));
        Assert.Null(registry.Find("UNKNOWN"));
    }
}
