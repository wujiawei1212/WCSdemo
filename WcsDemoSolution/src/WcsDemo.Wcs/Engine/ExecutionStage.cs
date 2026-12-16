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

/// <summary>内存中的分段移动会话（按逐格/滑动窗口下发同层移动指令并跟踪等待态）。</summary>
public sealed class MoveSession
{
    /// <summary>创建同层分段移动会话。</summary>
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

    /// <summary>执行移动的穿梭车设备编号。</summary>
    public string DeviceId { get; }

    /// <summary>本段移动的目标坐标。</summary>
    public GridCoord Target { get; }

    /// <summary>本段移动是否处于载货状态（决定改道时是否避让有货库位）。</summary>
    public bool IsLoaded { get; }

    /// <summary>当前剩余未完成路径（索引 0 为车辆当前已确认物理位置）。</summary>
    public List<GridCoord> RemainingPath { get; set; }

    /// <summary>是否正因前方空间资源冲突而处于等待状态。</summary>
    public bool IsWaiting { get; set; }

    /// <summary>开始等待资源的时间戳（用于判定是否触发改道或让道）。</summary>
    public DateTimeOffset? WaitingSince { get; set; }

    /// <summary>当前导致阻塞的空间预约资源键。</summary>
    public string? WaitingResourceKey { get; set; }

    /// <summary>最近一次向前端推送等待事件的时间（用于节流防刷屏）。</summary>
    public DateTimeOffset? LastWaitingNotifyAt { get; set; }
}

/// <summary>WcsEngine 内存中维护的单个运行中任务上下文。</summary>
public sealed class TaskExecutionContext
{
    /// <summary>初始化任务运行时执行上下文。</summary>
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

    /// <summary>搬运任务数据库主键。</summary>
    public long TaskId { get; }

    /// <summary>搬运任务业务编号。</summary>
    public string TaskNo { get; }

    /// <summary>搬运任务类型。</summary>
    public TransferTaskType TaskType { get; }

    /// <summary>分配执行本任务的穿梭车设备编号。</summary>
    public string AssignedShuttleId { get; }

    /// <summary>尚未开始执行的后续阶段队列。</summary>
    public Queue<ExecutionStage> StageQueue { get; }

    /// <summary>当前正在推进的执行阶段。</summary>
    public ExecutionStage? CurrentStage { get; set; }

    /// <summary>当前同层移动阶段对应的分段移动会话。</summary>
    public MoveSession? ActiveMoveSession { get; set; }

    /// <summary>跨层阶段（<see cref="HoistTransferStage"/>）当前的 6 态子状态。</summary>
    public HoistTransferSubState HoistSubState { get; set; }

    /// <summary>当前任务在途步骤集合（按 CorrelationId 索引，支持同一任务同时驱动穿梭车与提升机）。</summary>
    public Dictionary<string, InFlightStep> InFlightSteps { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前是否存在任意尚未收到终态回报的在途设备指令。</summary>
    public bool HasAnyInFlight => InFlightSteps.Count > 0;

    /// <summary>判断指定设备在本任务下是否已有在途指令（防止同设备并发重复下发）。</summary>
    public bool HasInFlightForDevice(string deviceId) =>
        InFlightSteps.Values.Any(s => string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>按关联号查找在途指令记录。</summary>
    public bool TryGetInFlightByCorrelation(string correlationId, out InFlightStep step) =>
        InFlightSteps.TryGetValue(correlationId, out step!);

    /// <summary>登记一条新下发的在途设备指令。</summary>
    public void AddInFlight(InFlightStep step) =>
        InFlightSteps[step.CorrelationId] = step;

    /// <summary>移除并返回已完结（完成/失败/超时）的在途指令记录。</summary>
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

    /// <summary>任务步骤落库使用的下一个递增段序号。</summary>
    public int NextSegmentIndex { get; set; }

    /// <summary>非移动类阶段（如等待提升机/输送线口）开始等待资源的时间戳。</summary>
    public DateTimeOffset? ResourceWaitSince { get; set; }

    /// <summary>非移动类阶段当前等待的资源标识键。</summary>
    public string? ResourceWaitKey { get; set; }

    /// <summary>最近一次推送资源等待通知的时间（用于节流）。</summary>
    public DateTimeOffset? LastWaitNotifyAt { get; set; }

    /// <summary>累计改道成功次数（记录历史调度调整次数）。</summary>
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
