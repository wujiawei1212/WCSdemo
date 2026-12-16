using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>仓库库位查询、启禁用与人工介入恢复编辑接口。</summary>
[ApiController]
[Route("api/v1/locations")]
public sealed class LocationsController(
    ILocationService locationService,
    IWcsEngineControl engineControl) : ControllerBase
{
    /// <summary>库位响应视图。</summary>
    public sealed record LocationResponse(
        long Id,
        string Code,
        int Row,
        int Column,
        int Layer,
        LocationStatus Status);

    /// <summary>按状态与层号筛选库位列表。</summary>
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LocationResponse>>>> List(
        [FromQuery] LocationStatus? status = null,
        [FromQuery] int? layer = null,
        CancellationToken cancellationToken = default)
    {
        if (layer is <= 0)
            throw new DomainException("层号必须大于 0");

        var locations = await locationService.ListAsync(status, layer, cancellationToken);
        var result = locations.Select(ToResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<LocationResponse>>.Ok(result));
    }

    /// <summary>按主键查询库位详情。</summary>
    [HttpGet("{id:long}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<LocationResponse>>> GetById(
        long id,
        CancellationToken cancellationToken)
    {
        var location = await locationService.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException($"库位 {id} 不存在");
        return Ok(ApiResponse<LocationResponse>.Ok(ToResponse(location)));
    }

    /// <summary>启用已禁用的库位（操作员及以上）。</summary>
    [HttpPost("{id:long}/enable")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<LocationResponse>>> Enable(
        long id,
        CancellationToken cancellationToken)
    {
        var location = await locationService.EnableAsync(id, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<LocationResponse>.Ok(ToResponse(location), $"库位 {location.Code} 已启用"));
    }

    /// <summary>禁用空闲库位（操作员及以上）。</summary>
    [HttpPost("{id:long}/disable")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<LocationResponse>>> Disable(
        long id,
        CancellationToken cancellationToken)
    {
        var location = await locationService.DisableAsync(id, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<LocationResponse>.Ok(ToResponse(location), $"库位 {location.Code} 已禁用"));
    }

    /// <summary>人工介入修改库位信息（容器条码/物料/数量）与状态（操作员及以上）。</summary>
    /// <remarks>用于现场盘点纠偏或异常人工恢复；更新提交后会立即唤醒 WCS 调度循环重新评估受影响任务。</remarks>
    [HttpPut("{id:long}")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<LocationResponse>>> UpdateManually(
        long id,
        [FromBody] UpdateLocationManualRequest request,
        CancellationToken cancellationToken)
    {
        var location = await locationService.UpdateManuallyAsync(id, request, User.Identity?.Name, cancellationToken);
        // 人工释放或改写库位占用后主动唤醒调度循环，避免挂起任务等待定时轮询才恢复。
        engineControl.NotifyWakeup("LocationManualUpdated");
        return Ok(ApiResponse<LocationResponse>.Ok(ToResponse(location), $"库位 {location.Code} 已手动更新"));
    }

    private static LocationResponse ToResponse(Location location) =>
        new(location.Id, location.Code, location.Row, location.Column, location.Layer, location.Status);
}
