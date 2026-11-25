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
    }
}
