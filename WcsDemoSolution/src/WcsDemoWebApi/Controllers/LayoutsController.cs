using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>仓库布局发布、版本回滚与模拟器布局导出接口。</summary>
[ApiController]
[Route("api/v1/layouts")]
public sealed class LayoutsController(
    ILayoutService layoutService,
    IOptions<SimulatorApiKeyOptions> simulatorKeyOptions,
    IWcsEngineControl engineControl,
    IWcsMonitorNotifier monitorNotifier) : ControllerBase
{
    /// <summary>获取当前已发布布局详情。</summary>
    [HttpGet("current")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> GetCurrent(
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.GetCurrentLayoutAsync(cancellationToken)
            ?? throw new KeyNotFoundException("仓库尚未发布有效布局");
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout));
    }

    /// <summary>查询全部已发布布局版本摘要列表。</summary>
    [HttpGet("versions")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LayoutVersionSummary>>>> ListVersions(
        CancellationToken cancellationToken)
    {
        var versions = await layoutService.ListVersionsAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<LayoutVersionSummary>>.Ok(versions));
    }

    /// <summary>按版本号查询指定布局详情。</summary>
    [HttpGet("versions/{version:int}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> GetVersion(
        int version,
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.GetVersionAsync(version, cancellationToken)
            ?? throw new KeyNotFoundException($"布局版本 {version} 不存在");
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout));
    }

    /// <summary>校验并发布新布局版本（仅管理员）。</summary>
    [HttpPost("publish")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> Publish(
        [FromBody] LayoutDraft request,
        CancellationToken cancellationToken)
    {
        var published = await layoutService.PublishAsync(
            request, User.Identity?.Name, cancellationToken);
        await engineControl.RequestLayoutReloadAsync(cancellationToken);
        await monitorNotifier.NotifyLayoutPublishedAsync(
            new LayoutPublishedEvent(published.WarehouseId, published.CurrentVersionNumber, published.PublishedAt),
            cancellationToken);
        return Ok(ApiResponse<PublishedLayoutView>.Ok(published, "布局发布成功"));
    }

    /// <summary>回滚至指定历史布局版本并设为当前生效版本（仅管理员）。</summary>
    [HttpPost("rollback/{version:int}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> Rollback(
        int version,
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.RollbackAsync(
            version, User.Identity?.Name, cancellationToken);
        await engineControl.RequestLayoutReloadAsync(cancellationToken);
        await monitorNotifier.NotifyLayoutPublishedAsync(
            new LayoutPublishedEvent(layout.WarehouseId, layout.CurrentVersionNumber, layout.PublishedAt),
            cancellationToken);
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout, $"已回滚至版本 {version}"));
    }

    /// <summary>供 DeviceSimulator ApiLayoutSource 轮询拉取的裸 JSON 契约接口。</summary>
    [HttpGet("simulator")]
    [AllowAnonymous]
    public async Task<ActionResult<SimulatorLayoutExportDto>> ExportForSimulator(
        CancellationToken cancellationToken)
    {
        var expectedKey = simulatorKeyOptions.Value.ApiKey;
        if (!string.IsNullOrWhiteSpace(expectedKey))
        {
            if (!Request.Headers.TryGetValue("X-Simulator-Key", out var provided)
                || !FixedTimeEquals(provided.ToString(), expectedKey))
            {
                throw new UnauthorizedAccessException("模拟器访问密钥无效或缺失");
            }
        }

        var export = await layoutService.ExportForSimulatorAsync(cancellationToken)
            ?? throw new KeyNotFoundException("仓库尚未发布有效布局");
        return Ok(export);
    }

    private static bool FixedTimeEquals(string actual, string expected)
    {
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(actual));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }
}
