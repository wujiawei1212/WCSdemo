using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>仓库主数据：尺寸与当前布局版本号。</summary>
public sealed class Warehouse : Entity
{
    private Warehouse()
    {
    }

    /// <summary>创建仓库主数据实例。</summary>
    public Warehouse(string name, int rows, int columns, int layers)
    {
        UpdateDimensions(name, rows, columns, layers);
    }

    public string Name { get; private set; } = null!;

    public int Rows { get; private set; }

    public int Columns { get; private set; }

    public int Layers { get; private set; }

    /// <summary>当前发布的布局版本号；0 表示未发布。</summary>
    public int CurrentVersionNumber { get; private set; }

    /// <summary>更新仓库名称与排/列/层尺寸。</summary>
    public void UpdateDimensions(string name, int rows, int columns, int layers)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("仓库名称不能为空");
        if (name.Length > 64)
            throw new DomainException("仓库名称长度不能超过 64");
        if (rows < 1 || columns < 1 || layers < 1)
            throw new DomainException("仓库排/列/层必须大于 0");

        Name = name.Trim();
        Rows = rows;
        Columns = columns;
        Layers = layers;
    }

    /// <summary>设置当前发布生效的布局版本号。</summary>
    public void SetCurrentVersion(int versionNumber)
    {
        if (versionNumber < 1)
            throw new DomainException("布局版本号必须大于 0");
        CurrentVersionNumber = versionNumber;
    }
}
