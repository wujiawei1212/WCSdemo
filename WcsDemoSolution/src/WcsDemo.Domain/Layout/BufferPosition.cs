using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的缓冲位（清障暂存）。</summary>
public sealed class BufferPosition : Entity
{
    private BufferPosition()
    {
    }

    /// <summary>创建布局缓冲位。</summary>
    /// <param name="layoutVersionId">所属布局版本编号。</param>
    /// <param name="code">缓冲位业务编码。</param>
    /// <param name="layer">层坐标（从 1 开始）。</param>
    /// <param name="row">排坐标（从 1 开始）。</param>
    /// <param name="column">列坐标（从 1 开始）。</param>
    /// <param name="capacity">最大可暂存容器数量。</param>
    public BufferPosition(
        long layoutVersionId,
        string code,
        int layer,
        int row,
        int column,
        int capacity)
    {
        if (layoutVersionId < 1)
            throw new DomainException("缓冲位必须关联布局版本");
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("缓冲位编号不能为空");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("缓冲位坐标必须从 1 开始");
        if (capacity < 1)
            throw new DomainException("缓冲位容量必须大于 0");

        LayoutVersionId = layoutVersionId;
        Code = code;
        Layer = layer;
        Row = row;
        Column = column;
        Capacity = capacity;
    }

    public long LayoutVersionId { get; private set; }

    public string Code { get; private set; } = null!;

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    /// <summary>最大可暂存容器数量。</summary>
    public int Capacity { get; private set; }
}
