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

    /// <summary>查询库存变动流水（可按容器筛选）。</summary>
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
