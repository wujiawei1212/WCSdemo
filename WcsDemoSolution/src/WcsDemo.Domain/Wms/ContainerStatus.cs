namespace WcsDemo.Domain.Wms;

/// <summary>容器状态：在库/清障暂存/移库途中/已出库。</summary>
public enum ContainerStatus
{
    InStock,
    Staged,
    InTransit,
    Outbound,
}
