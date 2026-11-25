using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>仓库库位。状态迁移必须经由本类方法。</summary>
public sealed class Location : Entity
{
    private Location()
    {
    }

    public Location(string code, int row, int column, int layer)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("库位编码不能为空");
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("库位坐标必须从 1 开始");

        Code = code;
        Row = row;
        Column = column;
        Layer = layer;
    }

    public string Code { get; private set; } = null!;

    public int Row { get; private set; }

    public int Column { get; private set; }

    public int Layer { get; private set; }

    public LocationStatus Status { get; private set; } = LocationStatus.Free;

    /// <summary>分配锁位：仅空闲库位可锁定。</summary>
    public void Lock()
    {
        Require(LocationStatus.Free, "锁定");
        Status = LocationStatus.Locked;
    }

    /// <summary>放置容器：空闲或已锁定的库位可占用。</summary>
    public void Occupy()
    {
        if (Status is not (LocationStatus.Free or LocationStatus.Locked))
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能占用");
        Status = LocationStatus.Occupied;
    }

    /// <summary>释放库位：占用或已锁定的库位可释放。</summary>
    public void Release()
    {
        if (Status is not (LocationStatus.Occupied or LocationStatus.Locked))
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能释放");
        Status = LocationStatus.Free;
    }

    /// <summary>禁用库位：仅空闲库位可禁用。</summary>
    public void Disable()
    {
        Require(LocationStatus.Free, "禁用");
        Status = LocationStatus.Disabled;
    }

    /// <summary>启用库位：仅禁用的库位可启用。</summary>
    public void Enable()
    {
        Require(LocationStatus.Disabled, "启用");
        Status = LocationStatus.Free;
    }

    private void Require(LocationStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能{action}");
    }
}
