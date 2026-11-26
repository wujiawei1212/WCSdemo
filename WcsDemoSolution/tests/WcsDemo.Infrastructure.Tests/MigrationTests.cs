using Microsoft.EntityFrameworkCore;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class MigrationTests
{
    [Fact]
    public void Migrations_ContainInitialCreate()
    {
        using var db = TestDbContexts.MySql();

        var migrations = db.Database.GetMigrations().ToList();

        Assert.Contains(migrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void CreateScript_ContainsAllTables()
    {
        using var db = TestDbContexts.MySql();
        var script = db.Database.GenerateCreateScript();

        var tables = new[]
        {
            "Items", "Locations", "Containers",
            "MoveOrders", "MoveOrderLines", "InventoryTransactions",
            "InboundOrders", "InboundOrderLines", "OutboundOrders", "OutboundOrderLines",
            "TransferTasks", "TaskSteps", "TaskEvents", "DeviceStateSnapshots",
            "Warehouses", "LayoutVersions", "GridCells", "DeviceInstances",
            "ChargingStations", "BufferPositions", "ChargingPolicies", "SimulationSettings",
            "OperationLogs",
        };

        foreach (var table in tables)
            Assert.Contains($"`{table}`", script);

        Assert.Contains("`StagingBufferId`", script);
        Assert.Contains("`ChargingState`", script);
        Assert.Contains("`IX_Locations_Row_Column_Layer`", script);
        Assert.Contains("`IX_ChargingStations_LayoutVersionId_Layer`", script);
        Assert.Contains("`IX_ChargingPolicies_DeviceId`", script);
    }
}
