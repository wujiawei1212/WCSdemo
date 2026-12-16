namespace WcsDemo.Domain.Layout;

/// <summary>充电任务调度优先级。</summary>
public enum ChargingPriority
{
    /// <summary>低优先级（排在常规搬运任务之后）。</summary>
    Low,

    /// <summary>普通优先级。</summary>
    Normal,

    /// <summary>高优先级（优先于常规搬运任务调度）。</summary>
    High,
}
