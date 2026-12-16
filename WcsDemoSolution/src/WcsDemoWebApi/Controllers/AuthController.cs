using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>登录与当前用户信息接口。</summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    UserManager<ApplicationUser> userManager,
    JwtTokenService jwtTokenService,
    IOperationLogRepository operationLogRepository,
    IUnitOfWork unitOfWork) : ControllerBase
{
    /// <summary>账号密码登录请求。</summary>
    public sealed record LoginRequest(string UserName, string Password);

    /// <summary>登录成功响应，包含 JWT 访问令牌与角色列表。</summary>
    public sealed record LoginResponse(
        string Token,
        DateTime ExpiresAt,
        string UserName,
        string DisplayName,
        IReadOnlyList<string> Roles);

    /// <summary>当前登录用户信息响应视图。</summary>
    public sealed record CurrentUserResponse(
        string Id,
        string UserName,
        string DisplayName,
        bool IsActive,
        IReadOnlyList<string> Roles);

    /// <summary>校验用户名与密码并签发 JWT 访问令牌。</summary>
    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        // 对账号不存在与密码错误返回统一文案，避免暴露有效用户名枚举信息。
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Password))
            throw new UnauthorizedAccessException("用户名或密码错误");

        var user = await userManager.FindByNameAsync(request.UserName.Trim());
        if (user is null)
            throw new UnauthorizedAccessException("用户名或密码错误");

        if (!user.IsActive)
            throw new UnauthorizedAccessException("账号已停用");

        var passwordValid = await userManager.CheckPasswordAsync(user, request.Password);
        if (!passwordValid)
            throw new UnauthorizedAccessException("用户名或密码错误");

        var roles = (await userManager.GetRolesAsync(user)).ToArray();
        var tokenResult = jwtTokenService.GenerateToken(user, roles);

        await operationLogRepository.AddAsync(
            new OperationLog("Auth", $"用户 {user.UserName} 登录系统", user.UserName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(ApiResponse<LoginResponse>.Ok(new LoginResponse(
            tokenResult.Token,
            tokenResult.ExpiresAt,
            user.UserName ?? string.Empty,
            user.DisplayName,
            roles)));
    }

    /// <summary>获取当前已认证用户的最新档案与角色信息。</summary>
    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<CurrentUserResponse>>> Me()
    {
        // 优先按令牌 NameIdentifier（用户主键）回查，再回退用户名，确保实时读取最新的启用状态与角色变更。
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = !string.IsNullOrWhiteSpace(userId)
            ? await userManager.FindByIdAsync(userId)
            : await userManager.FindByNameAsync(User.Identity?.Name ?? string.Empty);

        if (user is null)
            throw new UnauthorizedAccessException("当前登录用户不存在");

        if (!user.IsActive)
            throw new UnauthorizedAccessException("账号已停用");

        var roles = (await userManager.GetRolesAsync(user)).ToArray();
        return Ok(ApiResponse<CurrentUserResponse>.Ok(new CurrentUserResponse(
            user.Id,
            user.UserName ?? string.Empty,
            user.DisplayName,
            user.IsActive,
            roles)));
    }
}
