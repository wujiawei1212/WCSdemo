using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class DeviceStateSnapshotRepositoryTests
{
    [Fact]
    public async Task Upsert_InsertsThenUpdates()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new DeviceStateSnapshotRepository(db);
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        snapshot.Update(DeviceRunState.Idle, 80, 1, 1, 1, false, false, null);

        await repository.UpsertAsync(snapshot);
        await db.SaveChangesAsync();

        var created = await repository.GetAsync("SHUTTLE-01");
        Assert.NotNull(created);
        Assert.Equal(DeviceRunState.Idle, created!.State);

        var changed = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        changed.Update(
            DeviceRunState.Charging, 79, 2, 2, 2, true, false, null,
            DeviceChargingState.Charging, DeviceKind.Lift);
        await repository.UpsertAsync(changed);
        await db.SaveChangesAsync();

        var updated = await repository.GetAsync("SHUTTLE-01");
        Assert.NotNull(updated);
        Assert.Equal(DeviceRunState.Charging, updated!.State);
        Assert.Equal(DeviceChargingState.Charging, updated.ChargingState);
        Assert.Equal(DeviceKind.Lift, updated.Kind);
        Assert.Equal(2, updated.Row);
        Assert.True(updated.IsLoaded);
        Assert.Single(await repository.ListAsync());
    }
}

public class LayoutRepositoryTests
{
    [Fact]
    public async Task GetLatestVersion_ReturnsHighestVersion()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();

        var repository = new LayoutRepository(db);
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 1, """{"v":1}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 3, """{"v":3}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 2, """{"v":2}"""));
        await db.SaveChangesAsync();

        var latest = await repository.GetLatestVersionAsync(warehouse.Id);

        Assert.NotNull(latest);
        Assert.Equal(3, latest!.VersionNumber);
    }

    [Fact]
    public async Task GetVersion_ReturnsRequestedVersion()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();
        var repository = new LayoutRepository(db);
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 1, """{"v":1}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 2, """{"v":2}"""));
        await db.SaveChangesAsync();

        var version = await repository.GetVersionAsync(warehouse.Id, 1);

        Assert.NotNull(version);
        Assert.Equal("""{"v":1}""", version!.SnapshotJson);
    }

    [Fact]
    public async Task ListChargingStationsAsync_AllowsMultiplePerLayerAndOrdersByLayerRowColumn()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 4, 6, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();

        var repository = new LayoutRepository(db);
        var version = new LayoutVersion(warehouse.Id, 1, """{"v":1}""");
        await repository.AddVersionAsync(version);
        await db.SaveChangesAsync();

        await repository.AddChargingStationsAsync(
        [
            new ChargingStation(version.Id, "CHG-L2-01", layer: 2, row: 1, column: 2),
            new ChargingStation(version.Id, "CHG-L1-02", layer: 1, row: 2, column: 4),
            new ChargingStation(version.Id, "CHG-L1-01", layer: 1, row: 1, column: 5),
            new ChargingStation(version.Id, "CHG-L1-03", layer: 1, row: 1, column: 2),
        ]);
        await db.SaveChangesAsync();

        var stations = await repository.ListChargingStationsAsync(version.Id);

        Assert.Equal(
            new[] { "CHG-L1-03", "CHG-L1-01", "CHG-L1-02", "CHG-L2-01" },
            stations.Select(x => x.Code).ToArray());
    }

    [Fact]
    public async Task ListBufferPositionsByIdsAsync_ReturnsAcrossLayoutVersionsAndHandlesEmptyInput()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();

        var repository = new LayoutRepository(db);
        var v1 = new LayoutVersion(warehouse.Id, 1, """{"v":1}""");
        var v2 = new LayoutVersion(warehouse.Id, 2, """{"v":2}""");
        await repository.AddVersionAsync(v1);
        await repository.AddVersionAsync(v2);
        await db.SaveChangesAsync();

        var bufV1 = new BufferPosition(v1.Id, "BUF-V1-L1", layer: 1, row: 3, column: 3, capacity: 1);
        var bufV2 = new BufferPosition(v2.Id, "BUF-V2-L1", layer: 1, row: 3, column: 4, capacity: 1);
        var bufUnused = new BufferPosition(v2.Id, "BUF-V2-L2", layer: 2, row: 3, column: 4, capacity: 1);
        await repository.AddBufferPositionsAsync([bufV1, bufV2, bufUnused]);
        await db.SaveChangesAsync();

        Assert.Empty(await repository.ListBufferPositionsByIdsAsync([]));

        var matched = await repository.ListBufferPositionsByIdsAsync([bufV2.Id, bufV1.Id, bufV1.Id, 999999]);
        Assert.Equal(new[] { "BUF-V1-L1", "BUF-V2-L1" }, matched.Select(x => x.Code).ToArray());
    }
}

public class OperationLogRepositoryTests
{
    [Fact]
    public async Task ListRecent_ReturnsNewestFirst()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new OperationLogRepository(db);
        await repository.AddAsync(new OperationLog("Clearance", "清障完成", "admin"));
        await repository.AddAsync(new OperationLog("Move", "移库完成", "admin"));
        await repository.AddAsync(new OperationLog("Fault", "设备故障", "system"));
        await db.SaveChangesAsync();

        var result = await repository.ListRecentAsync(2);

        Assert.Equal(2, result.Count);
        Assert.Equal("Fault", result[0].Category);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ListRecent_NonPositiveTake_Throws(int take)
    {
        using var db = TestDbContexts.InMemory();
        var repository = new OperationLogRepository(db);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => repository.ListRecentAsync(take));
    }
}
