using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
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

/// <summary>提升机空箱、载车或独立载货（预留）移动至目标层阶段。</summary>
public sealed record LiftMoveStage(
    string HoistId,
    int TargetLayer,
    GridCoord TargetAccessCoord,
    string? AllowedShuttleAtTargetAccess,
    LiftTaskKind Kind = LiftTaskKind.EmptyMove,
    string? ExpectedShuttleId = null) : ExecutionStage;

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

/// <summary>穿梭车乘提升机跨层阶段：外侧等候与异步呼梯 → 1 格进轿厢 → 载车升降 → 1 格出轿厢至目标层外侧格。</summary>
public sealed record HoistTransferStage(
    string ShuttleId,
    string HoistId,
    int SourceLayer,
    int TargetLayer,
    GridCoord SourceAccess,
    GridCoord SourceWaitingCoord,
    GridCoord TargetAccess,
    GridCoord TargetExitCoord,
    bool IsLoaded) : ExecutionStage;

/// <summary>WCS 重启恢复用：穿梭车当前仍在轿厢内时先 1 格驶出至所在层外侧非井道格。</summary>
public sealed record ShuttleExitHoistStage(
    string ShuttleId,
    string HoistId,
    GridCoord ExitCoord) : ExecutionStage;

/// <summary>穿梭车乘提升机跨层 6 态子状态机。</summary>
public enum HoistTransferSubState
{
    /// <summary>尚未占用提升机：原地等待并动态选取空闲未占用提升机，占用成功前不移动穿梭车。</summary>
    WaitingHoistAcquire,

    /// <summary>已独占占用提升机：异步并发推进穿梭车到源层外侧等候格，同时提升机空箱升降到源层。</summary>
    ApproachingAndCallingLift,

    /// <summary>双到位后下发 1 格进梯指令。</summary>
    EnteringHoist,

    /// <summary>穿梭车已入梯且空闲，锁定井道、目标层井道口及可用外侧出梯格。</summary>
    WaitingLiftAcquire,

    /// <summary>提升机载车升降至目标层。</summary>
    MovingLift,

    /// <summary>提升机到达并空闲后，穿梭车 1 格驶出至目标层外侧格，出梯完成后释放提升机占用。</summary>
    ExitingHoist,
}

/// <summary>单个在途设备指令步骤跟踪记录。</summary>
public sealed record InFlightStep(
    long StepId,
    string DeviceId,
    string CorrelationId,
    string Command,
    DateTimeOffset DispatchedAt);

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

    /// <summary>当前任务在途步骤集合（按 CorrelationId 索引，支持同一任务同时驱动穿梭车与提升机）。</summary>
    public Dictionary<string, InFlightStep> InFlightSteps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasAnyInFlight => InFlightSteps.Count > 0;

    public bool HasInFlightForDevice(string deviceId) =>
        InFlightSteps.Values.Any(s => string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

    public bool TryGetInFlightByCorrelation(string correlationId, out InFlightStep step) =>
        InFlightSteps.TryGetValue(correlationId, out step!);

    public void AddInFlight(InFlightStep step) =>
        InFlightSteps[step.CorrelationId] = step;

    public bool RemoveInFlight(string correlationId, out InFlightStep? removed)
    {
        if (InFlightSteps.Remove(correlationId, out var step))
        {
            removed = step;
            return true;
        }

        removed = null;
        return false;
    }

    public int NextSegmentIndex { get; set; }

    public DateTimeOffset? ResourceWaitSince { get; set; }

    public string? ResourceWaitKey { get; set; }

    public DateTimeOffset? LastWaitNotifyAt { get; set; }

    public int RerouteCount { get; set; }

    /// <summary>本次任务执行周期内改道失败次数（不含改道成功与切梯成功）。</summary>
    public int RerouteFailureCount { get; set; }

    /// <summary>当前任务持有的输送线口独占锁对应的设备编号。</summary>
    public string? HeldConveyorId { get; set; }

    /// <summary>最近一次已完成的任务步骤主键（用于状态推进事件上报）。</summary>
    public long? LastCompletedStepId { get; set; }

    /// <summary>闲时补电任务是否已收到业务任务抢占取消请求（将在当前安全点后取消）。</summary>
    public bool PreemptRequested { get; set; }

    /// <summary>闲时补电任务抢占取消原因码。</summary>
    public string? PreemptReason { get; set; }

    /// <summary>本次任务已触发空闲车让道的累计次数（防死循环上限保护）。</summary>
    public int YieldTriggerCount { get; set; }

    /// <summary>当前正在等待完成的让道任务主键。</summary>
    public long? ActiveYieldTaskId { get; set; }

    /// <summary>当前正在让道的挡路空闲穿梭车编号。</summary>
    public string? ActiveYieldShuttleId { get; set; }

    /// <summary>当前等待周期内让道失败过的挡路穿梭车集合（防止异常让道车无限重刷，交由正常超时重试失败兜底）。</summary>
    public HashSet<string> FailedYieldBlockerIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>最近一次探测让道目标失败的时间戳（用于无安全格时轻量节流，避免每 200ms 高频查询）。</summary>
    public DateTimeOffset? LastYieldProbeAt { get; set; }
}
