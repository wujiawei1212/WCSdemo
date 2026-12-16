using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>仓库库位。状态迁移必须经由本类方法。</summary>
public sealed class Location : Entity
{
    private Location()
    {
    }

    /// <summary>创建仓库库位（初始状态为 <see cref="LocationStatus.Free"/>）。</summary>
    public Location(string code, int row, int column, int layer)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("库位编码不能为空");
        if (code.Length > 32)
            throw new DomainException("库位编码长度不能超过 32");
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

    /// <summary>分配锁位：仅空闲库位可锁定（用于入库/移库目标）。</summary>
    public void Lock()
    {
        Require(LocationStatus.Free, "锁定");
        Status = LocationStatus.Locked;
    }

    /// <summary>库存预留：仅已占用库位可预留（用于出库/移库/清障源库位）。</summary>
    public void Reserve()
    {
        Require(LocationStatus.Occupied, "预留");
        Status = LocationStatus.Reserved;
    }

    /// <summary>取消预留：仅已预留库位可还原为占用。</summary>
    public void CancelReservation()
    {
        Require(LocationStatus.Reserved, "取消预留");
        Status = LocationStatus.Occupied;
    }

    /// <summary>放置容器：空闲或已锁定的库位可占用。</summary>
    public void Occupy()
    {
        if (Status is not (LocationStatus.Free or LocationStatus.Locked))
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能占用");
        Status = LocationStatus.Occupied;
    }

    /// <summary>释放库位：占用、已锁定或已预留的库位可释放。</summary>
    public void Release()
    {
        if (Status is not (LocationStatus.Occupied or LocationStatus.Locked or LocationStatus.Reserved))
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

    /// <summary>人工介入恢复：强制设置库位状态（由应用服务保证与容器及活跃任务的一致性）。</summary>
    public void SetStatusManually(LocationStatus status) => Status = status;

    private void Require(LocationStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能{action}");
    }
}
