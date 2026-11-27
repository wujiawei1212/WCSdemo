using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.System.Repositories;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>系统操作日志查询接口。</summary>
[ApiController]
[Route("api/v1/operation-logs")]
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class OperationLogsController(IOperationLogRepository operationLogRepository) : ControllerBase
{
    public sealed record OperationLogResponse(
        long Id,
        string Category,
        string Message,
        string? UserName,
        DateTime OccurredAt);

    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<OperationLogResponse>>>> ListRecent(
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default)
    {
        if (take is <= 0 or > 500)
            throw new ArgumentOutOfRangeException(nameof(take), "查询条数必须在 1 到 500 之间");

        var logs = await operationLogRepository.ListRecentAsync(take, cancellationToken);
        var result = logs
            .Select(x => new OperationLogResponse(x.Id, x.Category, x.Message, x.UserName, x.OccurredAt))
            .ToArray();

        return Ok(ApiResponse<IReadOnlyList<OperationLogResponse>>.Ok(result));
    }
}
