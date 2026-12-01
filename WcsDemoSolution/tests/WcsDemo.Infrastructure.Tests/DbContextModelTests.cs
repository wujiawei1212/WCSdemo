using Microsoft.EntityFrameworkCore;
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

    [Fact]
    public void ChargingStation_HasCompositeCoordinateUniqueIndexInsteadOfLayerUniqueIndex()
    {
        using var db = TestDbContexts.MySql();
        var entity = db.Model.FindEntityType(typeof(ChargingStation))!;
        var uniqueIndexColumnSets = entity.GetIndexes()
            .Where(i => i.IsUnique)
            .Select(i => string.Join(",", i.Properties.Select(p => p.Name)))
            .ToHashSet();

        Assert.Contains("LayoutVersionId,Code", uniqueIndexColumnSets);
        Assert.Contains("LayoutVersionId,Layer,Row,Column", uniqueIndexColumnSets);
        Assert.DoesNotContain("LayoutVersionId,Layer", uniqueIndexColumnSets);
    }

    [Fact]
    public void Phase9Columns_HaveExpectedMaxLengthsAndDefaults()
    {
        using var db = TestDbContexts.MySql();

        var inboundProp = db.Model.FindEntityType(typeof(InboundOrder))!
            .FindProperty(nameof(InboundOrder.SourceConveyorId))!;
        Assert.Equal(32, inboundProp.GetMaxLength());
        Assert.True(inboundProp.IsNullable);

        var outboundLineProp = db.Model.FindEntityType(typeof(OutboundOrderLine))!
            .FindProperty(nameof(OutboundOrderLine.TargetConveyorId))!;
        Assert.Equal(32, outboundLineProp.GetMaxLength());
        Assert.True(outboundLineProp.IsNullable);

        var simProp = db.Model.FindEntityType(typeof(SimulationSetting))!
            .FindProperty(nameof(SimulationSetting.AutoConfirmOutboundPickup))!;
        Assert.Equal(true, simProp.GetDefaultValue());
    }
}
