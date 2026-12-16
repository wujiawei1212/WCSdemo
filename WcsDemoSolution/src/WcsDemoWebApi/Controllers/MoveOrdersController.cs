using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>移库单管理与下发接口。</summary>
[ApiController]
[Route("api/v1/move-orders")]
public sealed class MoveOrdersController(
    IRelocationService relocationService,
    ILocationRepository locations,
    ILayoutRepository layouts,
    ITransferTaskRepository transferTasks) : ControllerBase
{
    /// <summary>创建移库单请求。</summary>
    public sealed record CreateMoveOrderRequest(long ContainerId, long TargetLocationId);

    /// <summary>移库单明细响应视图。</summary>
    /// <remarks>
    /// <c>SourceLocationCode</c>、<c>SourceBufferCode</c>、<c>TargetLocationCode</c>、<c>TargetBufferCode</c>
    /// 为向后兼容的可选展示编码；当历史布局重建导致主键失效时，单行移库单会自动从关联任务回溯编码。
    /// </remarks>
    public sealed record MoveOrderLineResponse(
        long Id,
        long ContainerId,
        long? SourceLocationId,
        long? SourceBufferId,
        long? TargetLocationId,
        long? TargetBufferId,
        string? SourceLocationCode = null,
        string? SourceBufferCode = null,
        string? TargetLocationCode = null,
        string? TargetBufferCode = null);

    /// <summary>移库单响应视图。</summary>
    /// <remarks><c>ParentTaskNo</c> 为向后兼容的可选展示字段，用于将清障/恢复移库单关联回触发它的主搬运任务号。</remarks>
    public sealed record MoveOrderResponse(
        long Id,
        string OrderNo,
        MoveOrderStatus Status,
        long? ParentTaskId,
        DateTime CreatedAt,
        IReadOnlyList<MoveOrderLineResponse> Lines,
        string? ParentTaskNo = null);

    /// <summary>按状态查询移库单列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<MoveOrderResponse>>>> List(
        [FromQuery] MoveOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var orders = await relocationService.ListAsync(status, cancellationToken);
        var result = await ToResponsesAsync(orders, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<MoveOrderResponse>>.Ok(result));
    }

    /// <summary>创建并立即启动业务移库单（操作员及以上）。</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<MoveOrderResponse>>> Create(
        [FromBody] CreateMoveOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ContainerId < 1 || request.TargetLocationId < 1)
            throw new DomainException("容器编号与目标库位编号必须大于 0");

        var created = await relocationService.CreateAndStartAsync(
            request.ContainerId,
            request.TargetLocationId,
            User.Identity?.Name,
            cancellationToken);

        var response = await ToResponseAsync(created, cancellationToken);
        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<MoveOrderResponse>.Ok(response, $"移库单 {created.OrderNo} 创建并启动成功"));
    }

    /// <summary>按移库单号查询详情。</summary>
    [HttpGet("{orderNo}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<MoveOrderResponse>>> GetByNo(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await relocationService.GetByNoAsync(orderNo, cancellationToken)
            ?? throw new KeyNotFoundException($"移库单 {orderNo} 不存在");
        var response = await ToResponseAsync(order, cancellationToken);
        return Ok(ApiResponse<MoveOrderResponse>.Ok(response));
    }

    private async Task<MoveOrderResponse> ToResponseAsync(MoveOrder order, CancellationToken ct) =>
        (await ToResponsesAsync([order], ct))[0];

    private async Task<IReadOnlyList<MoveOrderResponse>> ToResponsesAsync(
        IReadOnlyList<MoveOrder> orders,
        CancellationToken ct)
    {
        if (orders.Count == 0)
            return [];

        var locationById = await LoadEntityLookupAsync(
            orders.SelectMany(o => o.Lines).SelectMany(l => new[] { l.SourceLocationId, l.TargetLocationId }),
            locations.ListByIdsAsync,
            ct);
        var bufferById = await LoadEntityLookupAsync(
            orders.SelectMany(o => o.Lines).SelectMany(l => new[] { l.SourceBufferId, l.TargetBufferId }),
            layouts.ListBufferPositionsByIdsAsync,
            ct);
        var parentTaskNoById = (await LoadEntityLookupAsync(
            orders.Select(o => o.ParentTaskId),
            transferTasks.ListByIdsAsync,
            ct)).ToDictionary(kv => kv.Key, kv => kv.Value.TaskNo);

        // 历史布局重建会重置 Locations 主键；对单行移库单未命中库位/缓冲位时，按 OrderNo 从关联唯一 TransferTask 回溯真实编码
        var fallbackOrderNos = orders
            .Where(o => o.Lines.Count == 1 && o.Lines.Any(l =>
                (l.SourceLocationId.HasValue && !locationById.ContainsKey(l.SourceLocationId.Value))
                || (l.TargetLocationId.HasValue && !locationById.ContainsKey(l.TargetLocationId.Value))
                || (l.SourceBufferId.HasValue && !bufferById.ContainsKey(l.SourceBufferId.Value))
                || (l.TargetBufferId.HasValue && !bufferById.ContainsKey(l.TargetBufferId.Value))))
            .Select(o => o.OrderNo)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Dictionary<string, TransferTask> fallbackTaskByOrderNo = [];
        if (fallbackOrderNos.Count > 0)
        {
            var matchedTasks = await transferTasks.ListByOrderNosAsync(fallbackOrderNos, ct);
            fallbackTaskByOrderNo = matchedTasks
                .Where(t => !string.IsNullOrWhiteSpace(t.OrderNo))
                .GroupBy(t => t.OrderNo!, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        }

        return orders.Select(order =>
        {
            string? parentTaskNo = null;
            if (order.ParentTaskId.HasValue)
                parentTaskNoById.TryGetValue(order.ParentTaskId.Value, out parentTaskNo);

            TransferTask? fallbackTask = null;
            if (order.Lines.Count == 1)
                fallbackTaskByOrderNo.TryGetValue(order.OrderNo, out fallbackTask);

            var lineResponses = order.Lines.Select(l => new MoveOrderLineResponse(
                l.Id,
                l.ContainerId,
                l.SourceLocationId,
                l.SourceBufferId,
                l.TargetLocationId,
                l.TargetBufferId,
                ResolveCode(l.SourceLocationId, locationById, loc => loc.Code, fallbackTask?.SourceCode),
                ResolveCode(l.SourceBufferId, bufferById, buf => buf.Code, fallbackTask?.SourceCode),
                ResolveCode(l.TargetLocationId, locationById, loc => loc.Code, fallbackTask?.TargetCode),
                ResolveCode(l.TargetBufferId, bufferById, buf => buf.Code, fallbackTask?.TargetCode))).ToArray();

            return new MoveOrderResponse(
                order.Id,
                order.OrderNo,
                order.Status,
                order.ParentTaskId,
                order.CreatedAt,
                lineResponses,
                parentTaskNo);
        }).ToArray();
    }

    private static async Task<Dictionary<long, TEntity>> LoadEntityLookupAsync<TEntity>(
        IEnumerable<long?> nullableIds,
        Func<IEnumerable<long>, CancellationToken, Task<IReadOnlyList<TEntity>>> batchLoader,
        CancellationToken ct)
        where TEntity : Entity
    {
        var ids = nullableIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        return ids.Count > 0
            ? (await batchLoader(ids, ct)).ToDictionary(e => e.Id)
            : [];
    }

    private static string? ResolveCode<TEntity>(
        long? id,
        IReadOnlyDictionary<long, TEntity> lookup,
        Func<TEntity, string> codeSelector,
        string? fallbackCode)
        where TEntity : Entity =>
        id.HasValue
            ? (lookup.TryGetValue(id.Value, out var entity) ? codeSelector(entity) : fallbackCode)
            : null;
}
