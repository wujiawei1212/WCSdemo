using WcsDemo.Domain.Layout;

namespace WcsDemo.Domain.Wcs;

/// <summary>设备状态变更实时事件。</summary>
public sealed record DeviceStatusChangedEvent(
    string DeviceId,
    DeviceKind Kind,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    int? Row,
    int? Column,
    int? Layer,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTime UpdatedAt);

/// <summary>任务步骤推进实时事件。</summary>
public sealed record TaskProgressEvent(
    long TaskId,
    string TaskNo,
    TransferTaskType TaskType,
    TransferTaskStatus TaskStatus,
    long StepId,
    string DeviceId,
    string Command,
    TaskStepStatus StepStatus,
    int SegmentIndex,
    DateTime OccurredAt);

/// <summary>任务终态实时事件（完成或失败）。</summary>
public sealed record TaskTerminalEvent(
    long TaskId,
    string TaskNo,
    TransferTaskType TaskType,
    TransferTaskStatus Status,
    string? ErrorCode,
    DateTime OccurredAt);

/// <summary>布局发布或回滚实时事件。</summary>
public sealed record LayoutPublishedEvent(
    long WarehouseId,
    int VersionNumber,
    DateTime PublishedAt);

/// <summary>任务等待空间预约实时事件。</summary>
public sealed record TaskWaitingEvent(
    long TaskId,
    string TaskNo,
    string DeviceId,
    string ResourceKey,
    int WaitedSeconds,
    DateTime OccurredAt);

/// <summary>任务等待超时改道实时事件。</summary>
public sealed record TaskReroutedEvent(
    long TaskId,
    string TaskNo,
    string DeviceId,
    int RerouteCount,
    bool Succeeded,
    string Detail,
    DateTime OccurredAt);

/// <summary>清障或恢复移库任务生成实时事件。</summary>
public sealed record RelocationCreatedEvent(
    long ParentTaskId,
    long ChildTaskId,
    string ChildTaskNo,
    TransferTaskType TaskType,
    string SourceCode,
    string TargetCode,
    DateTime OccurredAt,
    string? ParentTaskNo = null);

/// <summary>WCS / WMS 进程内实时监控通知抽象（WebApi 层由 SignalR 实现）。</summary>
public interface IWcsMonitorNotifier
{
    /// <summary>推送设备状态快照变更。</summary>
    Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default);

    /// <summary>推送任务步骤状态推进。</summary>
    Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default);

    /// <summary>推送任务完成终态。</summary>
    Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default);

    /// <summary>推送任务失败终态。</summary>
    Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default);

    /// <summary>推送布局发布或回滚事件。</summary>
    Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default);

    /// <summary>推送任务等待空间预约事件。</summary>
    Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default);

    /// <summary>推送任务等待超时改道事件。</summary>
    Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default);

    /// <summary>推送清障或恢复移库子任务创建事件。</summary>
    Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default);
}

/// <summary>默认空通知实现（无 SignalR 宿主场景如单测使用）。</summary>
public sealed class NullWcsMonitorNotifier : IWcsMonitorNotifier
{
    /// <summary>全局共享单例。</summary>
    public static readonly NullWcsMonitorNotifier Instance = new();

    /// <inheritdoc />
    public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
}
