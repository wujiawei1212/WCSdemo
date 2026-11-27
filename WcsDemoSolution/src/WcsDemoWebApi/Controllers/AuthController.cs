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
    public sealed record LoginRequest(string UserName, string Password);

    public sealed record LoginResponse(
        string Token,
        DateTime ExpiresAt,
        string UserName,
        string DisplayName,
        IReadOnlyList<string> Roles);

    public sealed record CurrentUserResponse(
        string Id,
        string UserName,
        string DisplayName,
        bool IsActive,
        IReadOnlyList<string> Roles);

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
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

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<CurrentUserResponse>>> Me()
    {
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
