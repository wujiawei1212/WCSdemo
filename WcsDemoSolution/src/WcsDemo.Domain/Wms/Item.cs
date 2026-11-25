using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>物料主数据。</summary>
public sealed class Item : Entity
{
    private Item()
    {
    }

    public Item(string sku, string name, string? specification = null)
    {
        if (string.IsNullOrWhiteSpace(sku))
            throw new DomainException("SKU 不能为空");
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("物料名称不能为空");

        Sku = sku;
        Name = name;
        Specification = specification;
    }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Specification { get; private set; }
}
