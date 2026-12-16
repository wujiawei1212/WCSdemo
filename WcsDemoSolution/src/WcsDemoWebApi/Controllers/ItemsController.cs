using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>物料主数据管理接口。</summary>
[ApiController]
[Route("api/v1/items")]
public sealed class ItemsController(IItemService itemService) : ControllerBase
{
    /// <summary>创建物料请求。</summary>
    public sealed record CreateItemRequest(string Sku, string Name, string? Specification = null);

    /// <summary>更新物料请求。</summary>
    public sealed record UpdateItemRequest(string Name, string? Specification = null);

    /// <summary>物料响应视图。</summary>
    public sealed record ItemResponse(long Id, string Sku, string Name, string? Specification);

    /// <summary>查询全部物料列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ItemResponse>>>> List(
        CancellationToken cancellationToken)
    {
        var items = await itemService.ListAsync(cancellationToken);
        var result = items.Select(ToResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<ItemResponse>>.Ok(result));
    }

    /// <summary>创建物料主数据（操作员及以上）。</summary>
    [HttpPost]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<ItemResponse>>> Create(
        [FromBody] CreateItemRequest request,
        CancellationToken cancellationToken)
    {
        var created = await itemService.CreateAsync(
            request.Sku,
            request.Name,
            request.Specification,
            User.Identity?.Name,
            cancellationToken);
        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<ItemResponse>.Ok(ToResponse(created), "物料创建成功"));
    }

    /// <summary>按主键查询物料详情。</summary>
    [HttpGet("{id:long}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<ItemResponse>>> GetById(
        long id,
        CancellationToken cancellationToken)
    {
        var item = await itemService.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"物料 {id} 不存在");
        return Ok(ApiResponse<ItemResponse>.Ok(ToResponse(item)));
    }

    /// <summary>更新物料名称与规格（操作员及以上）。</summary>
    [HttpPut("{id:long}")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<ItemResponse>>> Update(
        long id,
        [FromBody] UpdateItemRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await itemService.UpdateAsync(
            id,
            request.Name,
            request.Specification,
            User.Identity?.Name,
            cancellationToken);
        return Ok(ApiResponse<ItemResponse>.Ok(ToResponse(updated), "物料更新成功"));
    }

    private static ItemResponse ToResponse(Item item) =>
        new(item.Id, item.Sku, item.Name, item.Specification);
}
