using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class FileLayoutSourceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wcs-layout-{Guid.NewGuid():N}.json");

    private const string ValidLayout = """
        {
          "version": 3,
          "warehouse": { "rows": 2, "columns": 10, "layers": 5 },
          "devices": [
            { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 1, "column": 1, "layer": 1, "initialBattery": 80 },
            { "deviceId": "SHUTTLE-02", "deviceType": "Shuttle", "port": 5102, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
            { "deviceId": "CONVEYOR-01", "deviceType": "Conveyor", "port": 5201 },
            { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 }
          ],
          "chargingStations": [ { "layer": 1, "column": 10 } ],
          "simulation": {
            "travelSecondsPerCell": 0.8,
            "forkSecondsPerOperation": 1.5,
            "targetChargeLevel": 85,
            "faultInjection": { "randomFailureRate": 0.02 }
          }
        }
        """;

    [Fact]
    public async Task LoadAsync_ValidFile_ReturnsLayout()
    {
        await File.WriteAllTextAsync(_path, ValidLayout);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(3, layout!.Version);
        Assert.Equal(4, layout.Devices.Count);
        Assert.Equal(DeviceType.Shuttle, layout.Devices[0].DeviceType);
        Assert.Equal(80, layout.Devices[0].InitialBattery);
        Assert.Single(layout.ChargingStations);
    }

    [Fact]
    public async Task LoadAsync_SimulationSection_OverridesDefaults()
    {
        await File.WriteAllTextAsync(_path, ValidLayout);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(0.8, layout!.Simulation.TravelSecondsPerCell);
        Assert.Equal(1.5, layout.Simulation.ForkSecondsPerOperation);
        Assert.Equal(85, layout.Simulation.TargetChargeLevel);
        Assert.Equal(0.02, layout.Simulation.FaultInjection.RandomFailureRate);
        // 未配置的字段保持默认值
        Assert.Equal(4.0, layout.Simulation.LiftSecondsPerLayer);
    }

    [Fact]
    public async Task LoadAsync_WithoutSimulationSection_UsesDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": []
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(1.0, layout!.Simulation.TravelSecondsPerCell);
    }

    [Fact]
    public async Task LoadAsync_NullChargingStations_NormalizesToEmpty()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": null
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.NotNull(layout!.ChargingStations);
        Assert.Empty(layout.ChargingStations);
    }

    [Fact]
    public async Task LoadAsync_NullSimulation_NormalizesToDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": [],
              "simulation": null
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(1.0, layout!.Simulation.TravelSecondsPerCell);
        Assert.NotNull(layout.Simulation.FaultInjection);
    }

    [Fact]
    public async Task LoadAsync_NullFaultInjection_NormalizesToDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": [],
              "simulation": { "faultInjection": null }
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(0.01, layout!.Simulation.FaultInjection.RandomFailureRate);
    }

    [Fact]
    public async Task LoadAsync_NullDeviceEntry_Throws()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ null ],
              "chargingStations": []
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsNull()
    {
        var source = new FileLayoutSource(_path);

        Assert.Null(await source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DuplicateDeviceId_Throws()
    {
        await File.WriteAllTextAsync(_path, ValidLayout.Replace("\"CONVEYOR-01\"", "\"SHUTTLE-01\""));
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DuplicatePort_Throws()
    {
        await File.WriteAllTextAsync(_path, ValidLayout.Replace("\"port\": 5201", "\"port\": 5101"));
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_MultipleChargingStationsOnSameLayerDifferentCoords_Succeeds()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101 } ],
              "chargingStations": [ { "layer": 1, "column": 5 }, { "layer": 1, "column": 4 } ]
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(2, layout!.ChargingStations.Count);
    }

    [Fact]
    public async Task LoadAsync_DuplicateChargingCoordinates_Throws()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 2, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101 } ],
              "chargingStations": [ { "layer": 1, "row": 1, "column": 5 }, { "layer": 1, "row": 1, "column": 5 } ]
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DevicePositionOutOfBounds_Throws()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 2, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 3, "column": 1, "layer": 1 } ],
              "chargingStations": []
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    public void Dispose()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }
}
