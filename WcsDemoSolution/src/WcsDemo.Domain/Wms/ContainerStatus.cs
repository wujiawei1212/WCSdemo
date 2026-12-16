namespace WcsDemo.Domain.Wms;

/// <summary>容器状态：在库/清障暂存/移库途中/已出库。</summary>
public enum ContainerStatus
{
    /// <summary>正常在库，位于货位上。</summary>
    InStock,

    /// <summary>清障暂存中，位于同层缓冲位。</summary>
    Staged,

    /// <summary>移库搬运途中。</summary>
    InTransit,

    /// <summary>已出库或人工清空离开仓库。</summary>
    Outbound,
}
