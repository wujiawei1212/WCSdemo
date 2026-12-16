using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>入库单管理与收货下发接口。</summary>
[ApiController]
[Route("api/v1/inbound-orders")]
public sealed class InboundOrdersController(IInboundService inboundService) : ControllerBase
{
    /// <summary>入库单明细输入。</summary>
    public sealed record CreateInboundOrderLineRequest(long ItemId, int Quantity);

    /// <summary>创建入库单请求。</summary>
    /// <param name="OrderNo">可选入库单号；为空时由服务端自动生成。</param>
    /// <param name="Lines">入库单明细列表（至少一条）。</param>
    /// <param name="SourceConveyorId">可选指定入库输送线设备编号；为空时自动分配默认入口。</param>
    public sealed record CreateInboundOrderRequest(
        string? OrderNo,
        IReadOnlyList<CreateInboundOrderLineRequest> Lines,
        string? SourceConveyorId = null);

    /// <summary>入库单明细响应视图。</summary>
    public sealed record InboundOrderLineResponse(
        long Id,
        long ItemId,
        int Quantity,
        long? TargetLocationId);

    /// <summary>入库单响应视图。</summary>
    public sealed record InboundOrderResponse(
        long Id,
        string OrderNo,
        InboundOrderStatus Status,
        DateTime CreatedAt,
        IReadOnlyList<InboundOrderLineResponse> Lines,
        string? SourceConveyorId = null);

    /// <summary>按状态查询入库单列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<InboundOrderResponse>>>> List(
        [FromQuery] InboundOrderStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var orders = await inboundService.ListAsync(status, cancellationToken);
        var result = orders.Select(ToResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<InboundOrderResponse>>.Ok(result));
    }

    /// <summary>创建入库单（操作员及以上）。</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<InboundOrderResponse>>> Create(
        [FromBody] CreateInboundOrderRequest request,
        CancellationToken cancellationToken)
    {
        // 在模型绑定后提前拦截空明细/空条目并抛出 DomainException，确保统一返回 400 ProblemDetails。
        if (request.Lines is null || request.Lines.Count == 0)
            throw new DomainException("入库单明细不能为空");
        if (request.Lines.Any(l => l is null))
            throw new DomainException("单据明细包含空条目");

        var lines = request.Lines.Select(l => new OrderLineInput(l.ItemId, l.Quantity)).ToArray();
        var created = await inboundService.CreateAsync(
            request.OrderNo,
            lines,
            request.SourceConveyorId,
            User.Identity?.Name,
            cancellationToken);

        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<InboundOrderResponse>.Ok(ToResponse(created), "入库单创建成功"));
    }

    /// <summary>按入库单号查询详情。</summary>
    [HttpGet("{orderNo}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<InboundOrderResponse>>> GetByNo(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await inboundService.GetByNoAsync(orderNo, cancellationToken)
            ?? throw new KeyNotFoundException($"入库单 {orderNo} 不存在");
        return Ok(ApiResponse<InboundOrderResponse>.Ok(ToResponse(order)));
    }

    /// <summary>开始收货并分配目标库位与生成入库任务（操作员及以上）。</summary>
    [HttpPost("{orderNo}/receive")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<InboundOrderResponse>>> Receive(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await inboundService.ReceiveAsync(orderNo, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<InboundOrderResponse>.Ok(ToResponse(order), $"入库单 {order.OrderNo} 已开始收货"));
    }

    /// <summary>取消入库单（操作员及以上）。</summary>
    [HttpPost("{orderNo}/cancel")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<InboundOrderResponse>>> Cancel(
        string orderNo,
        CancellationToken cancellationToken)
    {
        var order = await inboundService.CancelAsync(orderNo, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<InboundOrderResponse>.Ok(ToResponse(order), $"入库单 {order.OrderNo} 已取消"));
    }

    private static InboundOrderResponse ToResponse(InboundOrder order) =>
        new(
            order.Id,
            order.OrderNo,
            order.Status,
            order.CreatedAt,
            order.Lines.Select(l => new InboundOrderLineResponse(l.Id, l.ItemId, l.Quantity, l.TargetLocationId)).ToArray(),
            order.SourceConveyorId);
}
