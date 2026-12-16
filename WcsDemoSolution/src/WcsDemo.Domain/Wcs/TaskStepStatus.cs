namespace WcsDemo.Domain.Wcs;

/// <summary>任务步骤状态机。</summary>
public enum TaskStepStatus
{
    /// <summary>待下发。</summary>
    Pending,

    /// <summary>已发送指令，等待设备回执受理。</summary>
    Dispatching,

    /// <summary>设备已受理，准备执行。</summary>
    Accepted,

    /// <summary>设备正在执行。</summary>
    Running,

    /// <summary>步骤执行完成。</summary>
    Completed,

    /// <summary>步骤执行失败。</summary>
    Failed,

    /// <summary>步骤等待或执行超时。</summary>
    TimedOut,
}
