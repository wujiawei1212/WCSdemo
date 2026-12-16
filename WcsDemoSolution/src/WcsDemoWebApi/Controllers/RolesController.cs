using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>角色查询接口（仅管理员）。</summary>
[ApiController]
[Route("api/v1/roles")]
[Authorize(Policy = AuthPolicies.AdminOnly)]
public sealed class RolesController(RoleManager<IdentityRole> roleManager) : ControllerBase
{
    /// <summary>系统角色摘要响应视图。</summary>
    public sealed record RoleResponse(string Id, string Name);

    /// <summary>查询系统全部可用角色列表（仅管理员）。</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RoleResponse>>>> List(
        CancellationToken cancellationToken)
    {
        var roles = await roleManager.Roles
            .OrderBy(r => r.Name)
            .Select(r => new RoleResponse(r.Id, r.Name ?? string.Empty))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<RoleResponse>>.Ok(roles));
    }
}
