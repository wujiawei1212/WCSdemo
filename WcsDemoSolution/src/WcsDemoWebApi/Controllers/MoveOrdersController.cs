using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>移库单管理与下发接口。</summary>
[ApiController]
[Route("api/v1/move-orders")]
public sealed class MoveOrdersController(IRelocationService relocationService) : ControllerBase
{
    /// <summary>创建移库单请求。</summary>
    public sealed record CreateMoveOrderRequest(long ContainerId, long TargetLocationId);

    /// <summary>移库单明细响应视图。</summary>
    public sealed record MoveOrderLineResponse(
        long Id,
        long ContainerId,
        long? SourceLocationId,
        long? SourceBufferId,
        long? TargetLocationId,
        long? TargetBufferId);

    /// <summary>移库单响应视图。</summary>
    public sealed record MoveOrderResponse(
        long Id,
        string OrderNo,
        MoveOrderStatus Status,
        long? ParentTaskId,
        DateTime CreatedAt,
        IReadOnlyList<MoveOrderLineResponse> Lines);

    /// <summary>按状态查询移库单列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<MoveOrderResponse>>>> List(
        [FromQuery] MoveOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var orders = await relocationService.ListAsync(status, cancellationToken);
        var result = orders.Select(ToResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<MoveOrderResponse>>.Ok(result));
    }

    /// <summary>创建并立即启动业务移库单。</summary>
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

        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<MoveOrderResponse>.Ok(ToResponse(created), $"移库单 {created.OrderNo} 创建并启动成功"));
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
        return Ok(ApiResponse<MoveOrderResponse>.Ok(ToResponse(order)));
    }

    private static MoveOrderResponse ToResponse(MoveOrder order) =>
        new(
            order.Id,
            order.OrderNo,
            order.Status,
            order.ParentTaskId,
            order.CreatedAt,
            order.Lines.Select(l => new MoveOrderLineResponse(
                l.Id,
                l.ContainerId,
                l.SourceLocationId,
                l.SourceBufferId,
                l.TargetLocationId,
                l.TargetBufferId)).ToArray());
}
