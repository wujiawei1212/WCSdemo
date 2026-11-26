using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>任务步骤：一条设备命令及其起终点。</summary>
public sealed class TaskStep : Entity
{
    private TaskStep()
    {
    }

    public TaskStep(
        long transferTaskId,
        string deviceId,
        string command,
        string argsJson,
        int segmentIndex,
        string? resourceKey,
        int? fromRow,
        int? fromColumn,
        int? fromLayer,
        int? toRow,
        int? toColumn,
        int? toLayer)
    {
        if (transferTaskId < 1)
            throw new DomainException("任务步骤必须关联任务");
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("任务步骤必须指定设备");
        if (string.IsNullOrWhiteSpace(command))
            throw new DomainException("任务步骤必须指定命令");
        if (string.IsNullOrWhiteSpace(argsJson))
            throw new DomainException("任务步骤参数不能为空");
        if (segmentIndex < 0)
            throw new DomainException("分段序号不能为负");
        EnsureCoordinate(fromRow, "起点排");
        EnsureCoordinate(fromColumn, "起点列");
        EnsureCoordinate(fromLayer, "起点层");
        EnsureCoordinate(toRow, "终点排");
        EnsureCoordinate(toColumn, "终点列");
        EnsureCoordinate(toLayer, "终点层");

        TransferTaskId = transferTaskId;
        DeviceId = deviceId;
        Command = command;
        ArgsJson = argsJson;
        SegmentIndex = segmentIndex;
        ResourceKey = resourceKey;
        FromRow = fromRow;
        FromColumn = fromColumn;
        FromLayer = fromLayer;
        ToRow = toRow;
        ToColumn = toColumn;
        ToLayer = toLayer;
        CreatedAt = DateTime.UtcNow;
    }

    public long TransferTaskId { get; private set; }

    public string DeviceId { get; private set; } = null!;

    public string Command { get; private set; } = null!;

    public string ArgsJson { get; private set; } = null!;

    public int SegmentIndex { get; private set; }

    /// <summary>空间预约资源键（格/轿厢/井道口）。</summary>
    public string? ResourceKey { get; private set; }

    public int? FromRow { get; private set; }

    public int? FromColumn { get; private set; }

    public int? FromLayer { get; private set; }

    public int? ToRow { get; private set; }

    public int? ToColumn { get; private set; }

    public int? ToLayer { get; private set; }

    public TaskStepStatus Status { get; private set; } = TaskStepStatus.Pending;

    public string? ErrorCode { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime? StartedAt { get; private set; }

    public DateTime? FinishedAt { get; private set; }

    public void Dispatch()
    {
        Require(TaskStepStatus.Pending, "下发");
        Status = TaskStepStatus.Dispatching;
    }

    public void Accept()
    {
        Require(TaskStepStatus.Dispatching, "受理");
        Status = TaskStepStatus.Accepted;
    }

    public void Start()
    {
        Require(TaskStepStatus.Accepted, "开始执行");
        Status = TaskStepStatus.Running;
        StartedAt = DateTime.UtcNow;
    }

    public void Complete()
    {
        Require(TaskStepStatus.Running, "完成");
        Status = TaskStepStatus.Completed;
        FinishedAt = DateTime.UtcNow;
    }

    public void Fail(string errorCode)
    {
        if (Status is not (TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running))
            throw new DomainException($"步骤当前状态 {Status} 不能标记失败");
        if (string.IsNullOrWhiteSpace(errorCode))
            throw new DomainException("失败必须记录故障码");

        Status = TaskStepStatus.Failed;
        ErrorCode = errorCode;
        FinishedAt = DateTime.UtcNow;
    }

    public void Timeout()
    {
        if (Status is not (TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running))
            throw new DomainException($"步骤当前状态 {Status} 不能超时");

        Status = TaskStepStatus.TimedOut;
        FinishedAt = DateTime.UtcNow;
    }

    private void Require(TaskStepStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"步骤当前状态 {Status} 不能{action}");
    }

    private static void EnsureCoordinate(int? value, string name)
    {
        if (value is < 1)
            throw new DomainException($"{name}必须从 1 开始");
    }
}
