namespace WcsDemo.Domain.Wms;

/// <summary>移库单状态。</summary>
public enum MoveOrderStatus
{
    /// <summary>已创建，等待开始执行。</summary>
    Created,

    /// <summary>移库任务执行中。</summary>
    Executing,

    /// <summary>移库已完成。</summary>
    Completed,

    /// <summary>移库执行失败（支持人工修复后重发恢复）。</summary>
    Failed,

    /// <summary>已取消。</summary>
    Cancelled,
}
