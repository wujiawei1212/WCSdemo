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
    public sealed record RoleResponse(string Id, string Name);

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
