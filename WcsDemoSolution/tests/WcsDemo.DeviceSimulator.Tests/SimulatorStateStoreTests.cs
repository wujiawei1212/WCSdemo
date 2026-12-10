using Microsoft.Extensions.Logging.Abstractions;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class SimulatorStateStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"wcs-state-store-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void LayoutFingerprint_IgnoresSimulationParametersAndDetectsTopologyChanges()
    {
        var baseLayout = CreateLayout(travelSeconds: 1.0, standbyDrain: 1.0, shuttleColumn: 1);
        var differentSim = CreateLayout(travelSeconds: 0.25, standbyDrain: 5.0, shuttleColumn: 1);
        var differentDevicePos = CreateLayout(travelSeconds: 1.0, standbyDrain: 1.0, shuttleColumn: 2);

        var fpBase = LayoutFingerprintCalculator.Compute(baseLayout);
        var fpSim = LayoutFingerprintCalculator.Compute(differentSim);
        var fpPos = LayoutFingerprintCalculator.Compute(differentDevicePos);

        Assert.False(string.IsNullOrWhiteSpace(fpBase));
        Assert.Equal(64, fpBase.Length);
        Assert.Equal(fpBase, fpSim);
        Assert.NotEqual(fpBase, fpPos);
    }

    [Fact]
    public void JsonFileStore_RoundTripsSnapshotAtomicallyAndCreatesDirectory()
    {
        var statePath = Path.Combine(_tempDir, "nested", "simulator-state.json");
        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);

        Assert.True(store.IsEnabled);
        Assert.Null(store.Load());

        var expected = new SimulatorStateSnapshot(
            SchemaVersion: SimulatorStateSnapshot.CurrentSchemaVersion,
            LayoutVersion: 3,
            LayoutFingerprint: "abcdef0123456789",
            SavedAt: new DateTimeOffset(2026, 12, 10, 16, 30, 0, TimeSpan.FromHours(8)),
            Devices:
            [
                new DeviceRuntimeSnapshot(
                    DeviceId: "SHUTTLE-01",
                    DeviceType: DeviceType.Shuttle,
                    State: DeviceState.Charging,
                    Position: new Position(1, 4, 2),
                    BatteryLevel: 63.5,
                    ChargingState: ChargingState.Charging,
                    IsLoaded: true,
                    InHoist: false,
                    HoistId: null,
                    ChargingSuppressedAtStation: false,
                    HasCargo: false),
                new DeviceRuntimeSnapshot(
                    DeviceId: "LIFT-01",
                    DeviceType: DeviceType.Lift,
                    State: DeviceState.Idle,
                    Position: new Position(1, 2, 2),
                    HasCargo: true),
                new DeviceRuntimeSnapshot(
                    DeviceId: "CONVEYOR-01",
                    DeviceType: DeviceType.Conveyor,
                    State: DeviceState.Fault,
                    Position: new Position(1, 1, 1),
                    IsLoaded: true),
            ]);

        store.Save(expected);

        Assert.True(File.Exists(statePath));
        Assert.False(File.Exists(statePath + ".tmp"));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(expected.SchemaVersion, loaded!.SchemaVersion);
        Assert.Equal(expected.LayoutVersion, loaded.LayoutVersion);
        Assert.Equal(expected.LayoutFingerprint, loaded.LayoutFingerprint);
        Assert.Equal(expected.SavedAt, loaded.SavedAt);
        Assert.Equal(expected.Devices, loaded.Devices);
    }

    [Fact]
    public void JsonFileStore_ReturnsNullWhenFileIsCorrupted()
    {
        Directory.CreateDirectory(_tempDir);
        var statePath = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(statePath, "{ broken json");

        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);

        Assert.Null(store.Load());
    }

    [Fact]
    public void NullStore_IsDisabledAndNoOp()
    {
        var store = NullSimulatorStateStore.Instance;

        Assert.False(store.IsEnabled);
        Assert.Null(store.Load());
        store.Save(new SimulatorStateSnapshot(1, 1, "fp", DateTimeOffset.UtcNow, []));
    }

    private static SimulatorLayout CreateLayout(double travelSeconds, double standbyDrain, int shuttleColumn) =>
        new SimulatorLayout(
            Version: 1,
            Warehouse: new WarehouseSpec(Rows: 1, Columns: 6, Layers: 2),
            Devices:
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: shuttleColumn, Layer: 1, InitialBattery: 80),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 6, Layer: 1),
            ],
            ChargingStations:
            [
                new ChargingStationSpec(Layer: 1, Column: 5, Row: 1),
                new ChargingStationSpec(Layer: 2, Column: 5, Row: 1),
            ])
        {
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = travelSeconds,
                StandbyBatteryDrainPerMinute = standbyDrain,
            },
        };
}
