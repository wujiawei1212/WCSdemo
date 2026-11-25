namespace WcsDemo.Domain.Wcs;

/// <summary>任务步骤状态机。</summary>
public enum TaskStepStatus
{
    Pending,
    Dispatching,
    Accepted,
    Running,
    Completed,
    Failed,
    TimedOut,
}
