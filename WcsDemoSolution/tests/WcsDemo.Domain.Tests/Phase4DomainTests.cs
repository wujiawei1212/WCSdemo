using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class Phase4DomainTests
{
    [Fact]
    public void Item_Update_ChangesNameAndSpecification()
    {
        var item = new Item("SKU-001", "标准托盘", "1200x1000");

        item.Update("重型托盘", "1200x1200");

        Assert.Equal("重型托盘", item.Name);
        Assert.Equal("1200x1200", item.Specification);
    }

    [Theory]
    [InlineData(65, 10)]
    [InlineData(10, 129)]
    public void Item_ExceedingMaxLength_ThrowsDomainException(int skuLength, int nameLength)
    {
        var sku = new string('A', skuLength);
        var name = new string('B', nameLength);

        Assert.Throws<DomainException>(() => new Item(sku, name));
    }

    [Fact]
    public void Item_SpecificationExceedingMaxLength_ThrowsDomainException()
    {
        var spec = new string('S', 257);

        Assert.Throws<DomainException>(() => new Item("SKU-001", "标准托盘", spec));

        var item = new Item("SKU-001", "标准托盘", "1200x1000");
        Assert.Throws<DomainException>(() => item.Update("标准托盘", spec));
    }

    [Fact]
    public void Item_Update_TrimsAndNormalizesBlankSpecification()
    {
        var item = new Item("  SKU-001  ", "  标准托盘  ", "  1200x1000  ");
        Assert.Equal("SKU-001", item.Sku);
        Assert.Equal("标准托盘", item.Name);
        Assert.Equal("1200x1000", item.Specification);

        item.Update("  重型托盘  ", "   ");
        Assert.Equal("重型托盘", item.Name);
        Assert.Null(item.Specification);
    }

    [Fact]
    public void Warehouse_UpdateDimensions_UpdatesFields()
    {
        var warehouse = new Warehouse("一号库", 3, 4, 2);

        warehouse.UpdateDimensions("智能立库", 5, 8, 4);

        Assert.Equal("智能立库", warehouse.Name);
        Assert.Equal(5, warehouse.Rows);
        Assert.Equal(8, warehouse.Columns);
        Assert.Equal(4, warehouse.Layers);
    }

    [Fact]
    public void Warehouse_InvalidNameOrDimensions_ThrowsDomainException()
    {
        Assert.Throws<DomainException>(() => new Warehouse(new string('W', 65), 3, 4, 2));

        var warehouse = new Warehouse("一号库", 3, 4, 2);
        Assert.Throws<DomainException>(() => warehouse.UpdateDimensions(new string('W', 65), 3, 4, 2));
        Assert.Throws<DomainException>(() => warehouse.UpdateDimensions("一号库", 0, 4, 2));
    }

    [Fact]
    public void OrdersAndContainer_ExceedingCodeLength_ThrowDomainException()
    {
        Assert.Throws<DomainException>(() => new Location(new string('L', 33), 1, 1, 1));
        Assert.Throws<DomainException>(() => new Container(new string('C', 65), 1, 10, 1));
        Assert.Throws<DomainException>(() => new InboundOrder(new string('I', 33)));
        Assert.Throws<DomainException>(() => new OutboundOrder(new string('O', 33)));
        Assert.Throws<DomainException>(() => new MoveOrder(new string('M', 33)));
    }
}
