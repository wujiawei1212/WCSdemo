using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Wcs.Engine;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>WCS 搬运任务、步骤与事件查询及失败任务重发接口。</summary>
[ApiController]
[Route("api/v1/tasks")]
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class TasksController(
    ITransferTaskRepository transferTasks,
    ITaskStepRepository taskSteps,
    ITaskEventRepository taskEvents,
    IWcsControlService wcsControl) : ControllerBase
{
    /// <summary>搬运任务响应视图。</summary>
    /// <remarks><c>ParentTaskNo</c> 为向后兼容的可选展示字段，用于将避让/清障/恢复子任务关联回主搬运任务号。</remarks>
    public sealed record TransferTaskResponse(
        long Id,
        string TaskNo,
        TransferTaskType Type,
        int Priority,
        TransferTaskStatus Status,
        string SourceCode,
        string TargetCode,
        string? OrderNo,
        long? ParentTaskId,
        int RerouteCount,
        bool WaitingForClearance,
        string? ErrorCode,
        DateTime CreatedAt,
        DateTime? StartedAt,
        DateTime? FinishedAt,
        string? ParentTaskNo = null);

    /// <summary>任务步骤响应视图。</summary>
    public sealed record TaskStepResponse(
        long Id,
        long TransferTaskId,
        string DeviceId,
        string Command,
        string ArgsJson,
        int SegmentIndex,
        string? ResourceKey,
        int? FromRow,
        int? FromColumn,
        int? FromLayer,
        int? ToRow,
        int? ToColumn,
        int? ToLayer,
        TaskStepStatus Status,
        string? ErrorCode,
        DateTime CreatedAt,
        DateTime? StartedAt,
        DateTime? FinishedAt);

    /// <summary>任务事件响应视图。</summary>
    public sealed record TaskEventResponse(
        long Id,
        long TransferTaskId,
        TaskEventType Type,
        string Detail,
        DateTime OccurredAt);

    /// <summary>按状态与任务类型查询搬运任务列表（单次限制 1–500 条）。</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TransferTaskResponse>>>> List(
        [FromQuery] TransferTaskStatus? status = null,
        [FromQuery] TransferTaskType? type = null,
        [FromQuery] int take = 200,
        CancellationToken cancellationToken = default)
    {
        if (take is <= 0 or > 500)
            throw new DomainException("单次查询条数必须在 1–500 之间");

        var tasks = await transferTasks.ListAllAsync(status, type, take, cancellationToken);
        var result = await ToTaskResponsesAsync(tasks, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<TransferTaskResponse>>.Ok(result));
    }

    /// <summary>按任务号查询搬运任务详情。</summary>
    [HttpGet("{taskNo}")]
    public async Task<ActionResult<ApiResponse<TransferTaskResponse>>> GetByNo(
        string taskNo,
        CancellationToken cancellationToken)
    {
        var task = await transferTasks.GetByNoAsync(taskNo, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {taskNo} 不存在");
        var response = await ToTaskResponseAsync(task, cancellationToken);
        return Ok(ApiResponse<TransferTaskResponse>.Ok(response));
    }

    /// <summary>按任务主键查询任务步骤列表。</summary>
    [HttpGet("{id:long}/steps")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskStepResponse>>>> ListSteps(
        long id,
        CancellationToken cancellationToken)
    {
        _ = await transferTasks.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {id} 不存在");

        var steps = await taskSteps.ListByTaskAsync(id, cancellationToken);
        var result = steps.Select(ToStepResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<TaskStepResponse>>.Ok(result));
    }

    /// <summary>按任务主键查询任务事件时间线。</summary>
    [HttpGet("{id:long}/events")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskEventResponse>>>> ListEvents(
        long id,
        CancellationToken cancellationToken)
    {
        _ = await transferTasks.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"搬运任务 {id} 不存在");

        var events = await taskEvents.ListByTaskAsync(id, cancellationToken);
        var result = events.Select(ToEventResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<TaskEventResponse>>.Ok(result));
    }

    /// <summary>人工清障后重新下发失败任务（操作员及以上）。</summary>
    [HttpPost("{id:long}/requeue")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<TransferTaskResponse>>> Requeue(
        long id,
        CancellationToken cancellationToken)
    {
        var task = await wcsControl.RequeueTaskAsync(id, User.Identity?.Name, cancellationToken);
        var response = await ToTaskResponseAsync(task, cancellationToken);
        return Ok(ApiResponse<TransferTaskResponse>.Ok(response, "任务已重新排队等待调度"));
    }

    /// <summary>人工确认出库货物已从输送线搬离（操作员及以上）。</summary>
    [HttpPost("{id:long}/confirm-pickup")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<TransferTaskResponse>>> ConfirmPickup(
        long id,
        CancellationToken cancellationToken)
    {
        var task = await wcsControl.ConfirmTaskPickupAsync(id, User.Identity?.Name, cancellationToken);
        var response = await ToTaskResponseAsync(task, cancellationToken);
        return Ok(ApiResponse<TransferTaskResponse>.Ok(response, "已确认出库货物搬离，任务已完成"));
    }

    private async Task<IReadOnlyList<TransferTaskResponse>> ToTaskResponsesAsync(
        IReadOnlyList<TransferTask> tasks,
        CancellationToken ct)
    {
        if (tasks.Count == 0)
            return [];

        // 优先复用当前结果集内已查出的 TaskNo 映射，仅对跨页或超出截断上限的父任务主键执行一次批量回查，避免 N+1 查询。
        var taskNoById = tasks.ToDictionary(t => t.Id, t => t.TaskNo);
        var missingParentIds = tasks
            .Where(t => t.ParentTaskId.HasValue && !taskNoById.ContainsKey(t.ParentTaskId.Value))
            .Select(t => t.ParentTaskId!.Value)
            .Distinct()
            .ToList();

        if (missingParentIds.Count > 0)
        {
            var parents = await transferTasks.ListByIdsAsync(missingParentIds, ct);
            foreach (var parent in parents)
                taskNoById[parent.Id] = parent.TaskNo;
        }

        return tasks.Select(t =>
        {
            string? parentTaskNo = null;
            if (t.ParentTaskId.HasValue)
                taskNoById.TryGetValue(t.ParentTaskId.Value, out parentTaskNo);
            return ToTaskResponse(t, parentTaskNo);
        }).ToArray();
    }

    private async Task<TransferTaskResponse> ToTaskResponseAsync(TransferTask task, CancellationToken ct)
    {
        string? parentTaskNo = null;
        if (task.ParentTaskId.HasValue)
            parentTaskNo = (await transferTasks.GetByIdAsync(task.ParentTaskId.Value, ct))?.TaskNo;

        return ToTaskResponse(task, parentTaskNo);
    }

    internal static TransferTaskResponse ToTaskResponse(TransferTask task, string? parentTaskNo = null) =>
        new(
            task.Id,
            task.TaskNo,
            task.Type,
            task.Priority,
            task.Status,
            task.SourceCode,
            task.TargetCode,
            task.OrderNo,
            task.ParentTaskId,
            task.RerouteCount,
            task.WaitingForClearance,
            task.ErrorCode,
            task.CreatedAt,
            task.StartedAt,
            task.FinishedAt,
            parentTaskNo);

    private static TaskStepResponse ToStepResponse(TaskStep step) =>
        new(
            step.Id,
            step.TransferTaskId,
            step.DeviceId,
            step.Command,
            step.ArgsJson,
            step.SegmentIndex,
            step.ResourceKey,
            step.FromRow,
            step.FromColumn,
            step.FromLayer,
            step.ToRow,
            step.ToColumn,
            step.ToLayer,
            step.Status,
            step.ErrorCode,
            step.CreatedAt,
            step.StartedAt,
            step.FinishedAt);

    private static TaskEventResponse ToEventResponse(TaskEvent taskEvent) =>
        new(
            taskEvent.Id,
            taskEvent.TransferTaskId,
            taskEvent.Type,
            taskEvent.Detail,
            taskEvent.OccurredAt);
}
