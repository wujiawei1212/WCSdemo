using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class DbContextModelTests
{
    [Fact]
    public void Model_ContainsAllTwentyThreeEntities()
    {
        using var db = TestDbContexts.MySql();

        var types = db.Model.GetEntityTypes().Select(t => t.ClrType).ToHashSet();

        var expected = new[]
        {
            typeof(Item), typeof(Location), typeof(Container),
            typeof(MoveOrder), typeof(MoveOrderLine), typeof(InventoryTransaction),
            typeof(InboundOrder), typeof(InboundOrderLine),
            typeof(OutboundOrder), typeof(OutboundOrderLine),
            typeof(TransferTask), typeof(TaskStep), typeof(TaskEvent), typeof(DeviceStateSnapshot),
            typeof(Warehouse), typeof(LayoutVersion), typeof(GridCell), typeof(DeviceInstance),
            typeof(ChargingStation), typeof(BufferPosition), typeof(ChargingPolicy),
            typeof(SimulationSetting), typeof(OperationLog),
        };

        foreach (var type in expected)
            Assert.Contains(type, types);
    }

    [Fact]
    public void Context_UsesPomeloProvider()
    {
        using var db = TestDbContexts.MySql();

        Assert.Equal("Pomelo.EntityFrameworkCore.MySql", db.Database.ProviderName);
    }
}
