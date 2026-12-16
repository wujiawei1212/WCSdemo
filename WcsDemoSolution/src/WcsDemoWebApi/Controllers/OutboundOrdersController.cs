using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>出库单管理、整托分配与拣货下发接口。</summary>
[ApiController]
[Route("api/v1/outbound-orders")]
public sealed class OutboundOrdersController(IOutboundService outboundService) : ControllerBase
{
    /// <summary>出库单明细输入。</summary>
    public sealed record CreateOutboundOrderLineRequest(long ItemId, int Quantity);

    /// <summary>创建出库单请求。</summary>
    public sealed record CreateOutboundOrderRequest(
        string? OrderNo,
        IReadOnlyList<CreateOutboundOrderLineRequest> Lines);

    /// <summary>出库单明细响应视图。</summary>
    public sealed record OutboundOrderLineResponse(
        long Id,
        long ItemId,
        int Quantity,
        long? ContainerId,
        long? SourceLocationId,
        string? TargetConveyorId = null);

    /// <summary>出库单响应视图。</summary>
    public sealed record OutboundOrderResponse(
        long Id,
        string OrderNo,
        OutboundOrderStatus Status,
        DateTime CreatedAt,
        IReadOnlyList<OutboundOrderLineResponse> Lines);

    /// <summary>按状态查询出库单列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<OutboundOrderResponse>>>> List(
        [FromQuery] OutboundOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var orders = await outboundService.ListAsync(status, cancellationToken);
        var result = orders.Select(ToResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<OutboundOrderResponse>>.Ok(result));
    }

    /// <summary>创建出库单（操作员及以上）。</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<OutboundOrderResponse>>> Create(
        [FromBody] CreateOutboundOrderRequest request,
        CancellationToken cancellationToken)
    {
        // 在模型绑定后提前拦截空明细/空条目并抛出 DomainException，确保统一返回 400 ProblemDetails。
        if (request.Lines is null || request.Lines.Count == 0)
            throw new DomainException("出库单明细不能为空");
        if (request.Lines.Any(l => l is null))
            throw new DomainException("单据明细包含空条目");

        var lines = request.Lines.Select(l => new OrderLineInput(l.ItemId, l.Quantity)).ToArray();
        var created = await outboundService.CreateAsync(
            request.OrderNo,
            lines,
            User.Identity?.Name,
            cancellationToken);

        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<OutboundOrderResponse>.Ok(ToResponse(created), "出库单创建成功"));
    }

    /// <summary>按出库单号查询详情。</summary>
    [HttpGet("{orderNo}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<OutboundOrderResponse>>> GetByNo(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await outboundService.GetByNoAsync(orderNo, cancellationToken)
            ?? throw new KeyNotFoundException($"出库单 {orderNo} 不存在");
        return Ok(ApiResponse<OutboundOrderResponse>.Ok(ToResponse(order)));
    }

    /// <summary>执行整托库存匹配并预留源库位（操作员及以上）。</summary>
    [HttpPost("{orderNo}/allocate")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<OutboundOrderResponse>>> Allocate(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await outboundService.AllocateAsync(orderNo, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<OutboundOrderResponse>.Ok(ToResponse(order), $"出库单 {order.OrderNo} 已完成整托分配"));
    }

    /// <summary>开始拣货并生成出库搬运任务（操作员及以上）。</summary>
    [HttpPost("{orderNo}/pick")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<OutboundOrderResponse>>> StartPicking(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await outboundService.StartPickingAsync(orderNo, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<OutboundOrderResponse>.Ok(ToResponse(order), $"出库单 {order.OrderNo} 已开始拣货"));
    }

    /// <summary>取消出库单（操作员及以上）。</summary>
    [HttpPost("{orderNo}/cancel")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<OutboundOrderResponse>>> Cancel(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await outboundService.CancelAsync(orderNo, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<OutboundOrderResponse>.Ok(ToResponse(order), $"出库单 {order.OrderNo} 已取消"));
    }

    private static OutboundOrderResponse ToResponse(OutboundOrder order) =>
        new(
            order.Id,
            order.OrderNo,
            order.Status,
            order.CreatedAt,
            order.Lines.Select(l => new OutboundOrderLineResponse(
                l.Id,
                l.ItemId,
                l.Quantity,
                l.ContainerId,
                l.SourceLocationId,
                l.TargetConveyorId)).ToArray());
}
