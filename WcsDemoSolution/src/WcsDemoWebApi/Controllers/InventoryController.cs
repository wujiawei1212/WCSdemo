using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>库存容器与库存流水只读查询接口。</summary>
[ApiController]
[Route("api/v1/inventory")]
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class InventoryController(IInventoryService inventoryService) : ControllerBase
{
    /// <summary>按物料 SKU、物料编号、容器状态或批次号筛选容器列表。</summary>
    /// <param name="sku">可选物料 SKU 精确筛选。</param>
    /// <param name="itemId">可选物料主键筛选。</param>
    /// <param name="status">可选容器状态筛选。</param>
    /// <param name="batchNo">可选批次号；支持带 <c>-</c> 或 <c>/</c> 分隔符的兼容格式（如 <c>2026-12-16</c>），将由服务层规范化为 <c>yyyyMMdd</c> 后匹配。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    [HttpGet("containers")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ContainerView>>>> ListContainers(
        [FromQuery] string? sku = null,
        [FromQuery] long? itemId = null,
        [FromQuery] ContainerStatus? status = null,
        [FromQuery] string? batchNo = null,
        CancellationToken cancellationToken = default)
    {
        var containers = await inventoryService.ListContainersAsync(sku, itemId, status, batchNo, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ContainerView>>.Ok(containers));
    }

    /// <summary>按主键查询容器详情。</summary>
    [HttpGet("containers/{id:long}")]
    public async Task<ActionResult<ApiResponse<ContainerView>>> GetContainerById(
        long id,
        CancellationToken cancellationToken)
    {
        var container = await inventoryService.GetContainerByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"容器 {id} 不存在");
        return Ok(ApiResponse<ContainerView>.Ok(container));
    }

    /// <summary>查询库存变动流水（可按容器筛选，单次限制 1–500 条）。</summary>
    [HttpGet("transactions")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<InventoryTransactionView>>>> ListTransactions(
        [FromQuery] long? containerId = null,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default)
    {
        if (take is <= 0 or > 500)
            throw new DomainException("单次查询条数必须在 1–500 之间");

        var transactions = await inventoryService.ListTransactionsAsync(containerId, take, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<InventoryTransactionView>>.Ok(transactions));
    }
}
