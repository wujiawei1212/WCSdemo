using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>用户管理接口（仅管理员）。</summary>
[ApiController]
[Route("api/v1/users")]
[Authorize(Policy = AuthPolicies.AdminOnly)]
public sealed class UsersController(
    UserManager<ApplicationUser> userManager,
    IOperationLogRepository operationLogRepository,
    IUnitOfWork unitOfWork) : ControllerBase
{
    /// <summary>用户摘要响应视图。</summary>
    public sealed record UserSummaryResponse(
        string Id,
        string UserName,
        string DisplayName,
        bool IsActive,
        DateTime CreatedAt,
        IReadOnlyList<string> Roles);

    /// <summary>创建用户请求。</summary>
    public sealed record CreateUserRequest(
        string UserName,
        string Password,
        string DisplayName,
        IReadOnlyList<string> Roles,
        string? Email = null);

    /// <summary>更新用户基础信息与启停状态请求。</summary>
    public sealed record UpdateUserRequest(string DisplayName, bool IsActive);

    /// <summary>重置用户角色集合请求。</summary>
    public sealed record UpdateUserRolesRequest(IReadOnlyList<string> Roles);

    /// <summary>管理员重置用户密码请求。</summary>
    public sealed record ResetUserPasswordRequest(string NewPassword);

    /// <summary>查询全部系统用户及其角色列表（仅管理员）。</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<UserSummaryResponse>>>> List(
        CancellationToken cancellationToken)
    {
        var users = await userManager.Users
            .OrderBy(u => u.UserName)
            .ToListAsync(cancellationToken);

        var result = new List<UserSummaryResponse>(users.Count);
        foreach (var user in users)
        {
            var roles = (await userManager.GetRolesAsync(user)).ToArray();
            result.Add(ToSummary(user, roles));
        }

        return Ok(ApiResponse<IReadOnlyList<UserSummaryResponse>>.Ok(result));
    }

    /// <summary>创建新用户并分配初始角色（仅管理员）。</summary>
    [HttpPost]
    public async Task<ActionResult<ApiResponse<UserSummaryResponse>>> Create(
        [FromBody] CreateUserRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.UserName))
            throw new DomainException("用户名不能为空");
        if (string.IsNullOrWhiteSpace(request.Password))
            throw new DomainException("密码不能为空");
        if (string.IsNullOrWhiteSpace(request.DisplayName))
            throw new DomainException("显示名不能为空");

        var roles = ValidateRoles(request.Roles);
        var userName = request.UserName.Trim();
        if (userName.Length > 64)
            throw new DomainException("用户名长度不能超过 64");

        var displayName = request.DisplayName.Trim();
        if (displayName.Length > 64)
            throw new DomainException("显示名长度不能超过 64");

        if (await userManager.FindByNameAsync(userName) is not null)
            throw new InvalidOperationException($"用户名 {userName} 已存在");

        var user = new ApplicationUser
        {
            UserName = userName,
            DisplayName = displayName,
            Email = string.IsNullOrWhiteSpace(request.Email) ? $"{userName}@wcsdemo.local" : request.Email.Trim(),
            EmailConfirmed = true,
            IsActive = true,
            CreatedAt = BeijingTime.Now,
        };

        EnsureIdentitySucceeded(await userManager.CreateAsync(user, request.Password));
        EnsureIdentitySucceeded(await userManager.AddToRolesAsync(user, roles));

        await operationLogRepository.AddAsync(
            new OperationLog("User", $"创建用户 {user.UserName}（角色：{string.Join(",", roles)}）", User.Identity?.Name),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<UserSummaryResponse>.Ok(ToSummary(user, roles)));
    }

    /// <summary>更新用户显示名或启用/停用状态（仅管理员）。</summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<ApiResponse<UserSummaryResponse>>> Update(
        string id,
        [FromBody] UpdateUserRequest request,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(id)
            ?? throw new KeyNotFoundException($"用户 {id} 不存在");

        if (string.IsNullOrWhiteSpace(request.DisplayName))
            throw new DomainException("显示名不能为空");

        var displayName = request.DisplayName.Trim();
        if (displayName.Length > 64)
            throw new DomainException("显示名长度不能超过 64");

        // 防止当前管理员误停用自身账号导致失去管理入口。
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (user.Id == currentUserId && !request.IsActive)
            throw new DomainException("不能停用当前登录账号");

        user.DisplayName = displayName;
        user.IsActive = request.IsActive;

        EnsureIdentitySucceeded(await userManager.UpdateAsync(user));
        var roles = (await userManager.GetRolesAsync(user)).ToArray();

        await operationLogRepository.AddAsync(
            new OperationLog(
                "User",
                $"更新用户 {user.UserName}（显示名：{user.DisplayName}，启用：{user.IsActive}）",
                User.Identity?.Name),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<UserSummaryResponse>.Ok(ToSummary(user, roles)));
    }

    /// <summary>全量替换用户所属角色（仅管理员）。</summary>
    [HttpPut("{id}/roles")]
    public async Task<ActionResult<ApiResponse<UserSummaryResponse>>> UpdateRoles(
        string id,
        [FromBody] UpdateUserRolesRequest request,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(id)
            ?? throw new KeyNotFoundException($"用户 {id} 不存在");

        var targetRoles = ValidateRoles(request.Roles);
        // 防止当前管理员剥夺自身 Admin 权限导致系统陷入无管理员可用状态。
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (user.Id == currentUserId && !targetRoles.Contains(AppRoles.Admin, StringComparer.Ordinal))
            throw new DomainException("不能移除当前登录管理员自身的 Admin 角色");

        var currentRoles = (await userManager.GetRolesAsync(user)).ToArray();

        var toRemove = currentRoles.Except(targetRoles, StringComparer.Ordinal).ToArray();
        var toAdd = targetRoles.Except(currentRoles, StringComparer.Ordinal).ToArray();

        if (toRemove.Length > 0)
            EnsureIdentitySucceeded(await userManager.RemoveFromRolesAsync(user, toRemove));

        if (toAdd.Length > 0)
            EnsureIdentitySucceeded(await userManager.AddToRolesAsync(user, toAdd));

        await operationLogRepository.AddAsync(
            new OperationLog(
                "User",
                $"修改用户 {user.UserName} 角色为：{string.Join(",", targetRoles)}",
                User.Identity?.Name),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<UserSummaryResponse>.Ok(ToSummary(user, targetRoles)));
    }

    /// <summary>强制重置指定用户的登录密码（仅管理员）。</summary>
    [HttpPut("{id}/password")]
    public async Task<ActionResult<ApiResponse<string>>> ResetPassword(
        string id,
        [FromBody] ResetUserPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(id)
            ?? throw new KeyNotFoundException($"用户 {id} 不存在");

        if (string.IsNullOrWhiteSpace(request.NewPassword))
            throw new DomainException("新密码不能为空");

        var resetToken = await userManager.GeneratePasswordResetTokenAsync(user);
        EnsureIdentitySucceeded(await userManager.ResetPasswordAsync(user, resetToken, request.NewPassword));

        await operationLogRepository.AddAsync(
            new OperationLog("User", $"重置用户 {user.UserName} 密码", User.Identity?.Name),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<string>.Ok(user.Id, "密码已重置"));
    }

    private static string[] ValidateRoles(IReadOnlyList<string>? roles)
    {
        if (roles is null || roles.Count == 0)
            throw new DomainException("至少需要指定一个角色");

        var normalized = roles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length == 0)
            throw new DomainException("至少需要指定一个角色");

        foreach (var role in normalized)
        {
            if (!AppRoles.All.Contains(role, StringComparer.Ordinal))
                throw new DomainException($"角色 {role} 不存在");
        }

        return normalized;
    }

    private static void EnsureIdentitySucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new DomainException(string.Join("; ", result.Errors.Select(e => e.Description)));
    }

    private static UserSummaryResponse ToSummary(ApplicationUser user, IReadOnlyList<string> roles) =>
        new(
            user.Id,
            user.UserName ?? string.Empty,
            user.DisplayName,
            user.IsActive,
            user.CreatedAt,
            roles);
}
