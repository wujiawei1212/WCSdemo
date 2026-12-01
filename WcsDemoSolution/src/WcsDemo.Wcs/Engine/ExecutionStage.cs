using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>任务逻辑执行阶段基类（由 WcsEngine 逐阶段按格展开下发）。</summary>
public abstract record ExecutionStage;

/// <summary>输送线分段搬运阶段。</summary>
public sealed record ConveyorTransferStage(
    string ConveyorId,
    int FromSegment,
    int ToSegment,
    GridCoord? VisualCoord,
    bool IsInbound = true) : ExecutionStage;

/// <summary>提升机空载或独立移动至目标层阶段。</summary>
public sealed record LiftMoveStage(
    string HoistId,
    int TargetLayer,
    GridCoord TargetAccessCoord,
    string? AllowedShuttleAtTargetAccess) : ExecutionStage;

/// <summary>穿梭车同层路径移动阶段。</summary>
public sealed record ShuttleMoveStage(
    string ShuttleId,
    GridCoord Target,
    bool IsLoaded) : ExecutionStage;

/// <summary>穿梭车取货/放货叉取动作阶段。</summary>
public sealed record ShuttleForkStage(
    string ShuttleId,
    GridCoord Target,
    bool IsFetch,
    bool TargetIsBuffer,
    string? ConveyorId = null) : ExecutionStage;

/// <summary>穿梭车乘提升机跨层阶段：进轿厢 → 提升机移动 → 出轿厢至目标层井道口。</summary>
public sealed record HoistTransferStage(
    string ShuttleId,
    string HoistId,
    int SourceLayer,
    int TargetLayer,
    GridCoord SourceAccess,
    GridCoord TargetAccess) : ExecutionStage;

/// <summary>WCS 重启恢复用：穿梭车当前仍在轿厢内时先驶出至所在层井道口。</summary>
public sealed record ShuttleExitHoistStage(
    string ShuttleId,
    string HoistId,
    GridCoord ExitAccessCoord) : ExecutionStage;

/// <summary>穿梭车乘提升机跨层子状态机。</summary>
public enum HoistTransferSubState
{
    NeedAcquire,
    CallingLiftToSource,
    EnteringHoist,
    WaitingLiftAcquire,
    MovingLift,
    ExitingHoist,
}

/// <summary>内存中的分段移动会话（对应设计 5.8.3）。</summary>
public sealed class MoveSession
{
    public MoveSession(
        string deviceId,
        GridCoord target,
        bool isLoaded,
        IReadOnlyList<GridCoord> fullPath)
    {
        DeviceId = deviceId;
        Target = target;
        IsLoaded = isLoaded;
        RemainingPath = new List<GridCoord>(fullPath);
    }

    public string DeviceId { get; }

    public GridCoord Target { get; }

    public bool IsLoaded { get; }

    public List<GridCoord> RemainingPath { get; set; }

    public bool IsWaiting { get; set; }

    public DateTimeOffset? WaitingSince { get; set; }

    public string? WaitingResourceKey { get; set; }

    public DateTimeOffset? LastWaitingNotifyAt { get; set; }
}

/// <summary>WcsEngine 内存中维护的单个运行中任务上下文。</summary>
public sealed class TaskExecutionContext
{
    public TaskExecutionContext(
        long taskId,
        string taskNo,
        TransferTaskType taskType,
        string assignedShuttleId,
        IEnumerable<ExecutionStage> stages)
    {
        TaskId = taskId;
        TaskNo = taskNo;
        TaskType = taskType;
        AssignedShuttleId = assignedShuttleId;
        StageQueue = new Queue<ExecutionStage>(stages);
    }

    public long TaskId { get; }

    public string TaskNo { get; }

    public TransferTaskType TaskType { get; }

    public string AssignedShuttleId { get; }

    public Queue<ExecutionStage> StageQueue { get; }

    public ExecutionStage? CurrentStage { get; set; }

    public MoveSession? ActiveMoveSession { get; set; }

    public HoistTransferSubState HoistSubState { get; set; }

    public long? InFlightStepId { get; set; }

    public string? InFlightDeviceId { get; set; }

    public string? InFlightCorrelationId { get; set; }

    public DateTimeOffset? InFlightDispatchedAt { get; set; }

    public int NextSegmentIndex { get; set; }

    public DateTimeOffset? ResourceWaitSince { get; set; }

    public string? ResourceWaitKey { get; set; }

    public DateTimeOffset? LastWaitNotifyAt { get; set; }

    public int RerouteCount { get; set; }

    /// <summary>当前任务持有的输送线口独占锁对应的设备编号。</summary>
    public string? HeldConveyorId { get; set; }

    /// <summary>最近一次已完成的任务步骤主键（用于状态推进事件上报）。</summary>
    public long? LastCompletedStepId { get; set; }
}
