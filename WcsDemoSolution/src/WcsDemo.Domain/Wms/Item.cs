using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>物料主数据。</summary>
public sealed class Item : Entity
{
    private Item()
    {
    }

    /// <summary>创建物料主数据。</summary>
    public Item(string sku, string name, string? specification = null)
    {
        if (string.IsNullOrWhiteSpace(sku))
            throw new DomainException("SKU 不能为空");
        if (sku.Length > 64)
            throw new DomainException("SKU 长度不能超过 64");

        Sku = sku.Trim();
        Update(name, specification);
    }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Specification { get; private set; }

    /// <summary>更新物料名称与规格。</summary>
    public void Update(string name, string? specification = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("物料名称不能为空");
        if (name.Length > 128)
            throw new DomainException("物料名称长度不能超过 128");
        if (specification is { Length: > 256 })
            throw new DomainException("物料规格长度不能超过 256");

        Name = name.Trim();
        Specification = string.IsNullOrWhiteSpace(specification) ? null : specification.Trim();
    }
}
