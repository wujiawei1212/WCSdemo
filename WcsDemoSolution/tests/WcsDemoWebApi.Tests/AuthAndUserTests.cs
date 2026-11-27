using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemoWebApi.Tests;

/// <summary>认证、RBAC 授权、用户/角色管理与健康检查集成测试。</summary>
public class AuthAndUserTests : IClassFixture<WcsWebApiFactory>
{
    private readonly WcsWebApiFactory _factory;

    public AuthAndUserTests(WcsWebApiFactory factory)
    {
        _factory = factory;
    }

    private sealed record ApiEnvelope<T>(bool Success, T? Data, string? Message);

    private sealed record LoginPayload(
        string Token,
        DateTime ExpiresAt,
        string UserName,
        string DisplayName,
        IReadOnlyList<string> Roles);

    private sealed record CurrentUserPayload(
        string Id,
        string UserName,
        string DisplayName,
        bool IsActive,
        IReadOnlyList<string> Roles);

    private sealed record UserSummaryPayload(
        string Id,
        string UserName,
        string DisplayName,
        bool IsActive,
        DateTime CreatedAt,
        IReadOnlyList<string> Roles);

    private sealed record RolePayload(string Id, string Name);

    private sealed record OperationLogPayload(
        long Id,
        string Category,
        string Message,
        string? UserName,
        DateTime OccurredAt);

    [Fact]
    public async Task HealthEndpoint_AllowsAnonymousAndReturns200()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AuthMe_AnonymousRequest_Returns401Unauthorized()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminLogin_AndGetMe_ReturnsJwtAndAdminProfile()
    {
        using var client = _factory.CreateClient();

        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName = "admin", password = "Admin@123" });

        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginEnvelope = await loginResp.Content.ReadFromJsonAsync<ApiEnvelope<LoginPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(loginEnvelope);
        Assert.True(loginEnvelope!.Success);
        Assert.NotNull(loginEnvelope.Data);
        Assert.False(string.IsNullOrWhiteSpace(loginEnvelope.Data!.Token));
        Assert.Equal("admin", loginEnvelope.Data.UserName);
        Assert.Contains(AppRoles.Admin, loginEnvelope.Data.Roles);

        using var authedClient = await _factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        var meResp = await authedClient.GetAsync("/api/v1/auth/me");

        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);
        var meEnvelope = await meResp.Content.ReadFromJsonAsync<ApiEnvelope<CurrentUserPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(meEnvelope);
        Assert.True(meEnvelope!.Success);
        Assert.Equal("admin", meEnvelope.Data!.UserName);
        Assert.Equal(new[] { AppRoles.Admin }, meEnvelope.Data.Roles);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401ProblemDetails()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName = "admin", password = "WrongPassword@1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(problem);
        Assert.Equal(401, problem!.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
    }

    [Fact]
    public async Task Login_WithInactiveUser_Returns401ProblemDetails()
    {
        var userName = $"disabled_{Guid.NewGuid():N}"[..16];
        await _factory.SeedUserAsync(userName, "Pass@123", AppRoles.Viewer, isActive: false);

        using var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName, password = "Pass@123" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.NotNull(problem);
        Assert.Equal(401, problem!.Status);
    }

    [Fact]
    public async Task ViewerUser_AccessingUsersEndpoint_Returns403Forbidden()
    {
        var viewerName = $"viewer_{Guid.NewGuid():N}"[..16];
        await _factory.SeedUserAsync(viewerName, "Viewer@123", AppRoles.Viewer);

        using var viewerClient = await _factory.CreateAuthenticatedClientAsync(viewerName, "Viewer@123");
        var usersResp = await viewerClient.GetAsync("/api/v1/users");

        Assert.Equal(HttpStatusCode.Forbidden, usersResp.StatusCode);

        var logsResp = await viewerClient.GetAsync("/api/v1/operation-logs?take=10");
        Assert.Equal(HttpStatusCode.OK, logsResp.StatusCode);
    }

    [Fact]
    public async Task Admin_CanCreateOperator_UpdateRoles_ResetPassword_AndQueryLogs()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        var operatorName = $"op_{Guid.NewGuid():N}"[..14];

        // 1. 查询内置角色
        var rolesResp = await adminClient.GetAsync("/api/v1/roles");
        Assert.Equal(HttpStatusCode.OK, rolesResp.StatusCode);
        var rolesEnvelope = await rolesResp.Content.ReadFromJsonAsync<ApiEnvelope<List<RolePayload>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(rolesEnvelope?.Data);
        Assert.Contains(rolesEnvelope!.Data!, r => r.Name == AppRoles.Admin);
        Assert.Contains(rolesEnvelope.Data!, r => r.Name == AppRoles.Operator);
        Assert.Contains(rolesEnvelope.Data!, r => r.Name == AppRoles.Viewer);

        // 2. 创建 Operator 用户
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = operatorName,
                password = "OpUser@123",
                displayName = "操作员甲",
                roles = new[] { AppRoles.Operator },
            });
        Assert.True(createResp.IsSuccessStatusCode);
        var createEnvelope = await createResp.Content.ReadFromJsonAsync<ApiEnvelope<UserSummaryPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(createEnvelope?.Data);
        var createdUser = createEnvelope!.Data!;
        Assert.Equal(operatorName, createdUser.UserName);
        Assert.Equal("操作员甲", createdUser.DisplayName);
        Assert.Equal(new[] { AppRoles.Operator }, createdUser.Roles);

        // 3. 修改显示名与启用状态
        var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{createdUser.Id}",
            new { displayName = "操作员乙", isActive = true });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updatedEnvelope = await updateResp.Content.ReadFromJsonAsync<ApiEnvelope<UserSummaryPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal("操作员乙", updatedEnvelope!.Data!.DisplayName);

        // 4. 修改角色为 Viewer
        var updateRolesResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{createdUser.Id}/roles",
            new { roles = new[] { AppRoles.Viewer } });
        Assert.Equal(HttpStatusCode.OK, updateRolesResp.StatusCode);
        var rolesUpdatedEnvelope = await updateRolesResp.Content.ReadFromJsonAsync<ApiEnvelope<UserSummaryPayload>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Equal(new[] { AppRoles.Viewer }, rolesUpdatedEnvelope!.Data!.Roles);

        // 5. 重置密码并用新密码登录
        var resetPwdResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{createdUser.Id}/password",
            new { newPassword = "NewOpUser@456" });
        Assert.Equal(HttpStatusCode.OK, resetPwdResp.StatusCode);

        using var newUserClient = await _factory.CreateAuthenticatedClientAsync(operatorName, "NewOpUser@456");
        var meResp = await newUserClient.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        // 6. 查询用户列表包含新建用户
        var listResp = await adminClient.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var listEnvelope = await listResp.Content.ReadFromJsonAsync<ApiEnvelope<List<UserSummaryPayload>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.Contains(listEnvelope!.Data!, u => u.UserName == operatorName);

        // 7. 查询操作日志包含登录与用户管理记录
        var logsResp = await adminClient.GetAsync("/api/v1/operation-logs?take=50");
        Assert.Equal(HttpStatusCode.OK, logsResp.StatusCode);
        var logsEnvelope = await logsResp.Content.ReadFromJsonAsync<ApiEnvelope<List<OperationLogPayload>>>(
            WcsWebApiFactory.JsonOptions);
        Assert.NotNull(logsEnvelope?.Data);
        Assert.Contains(logsEnvelope!.Data!, l => l.Category == "Auth");
        Assert.Contains(logsEnvelope.Data!, l => l.Category == "User" && l.Message.Contains(operatorName));
    }

    [Fact]
    public async Task UsersAndLogs_InvalidRequestsAndRbac_ReturnExpectedProblemDetails()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        // 重复用户名 -> 409 Conflict
        var dupResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = "admin",
                password = "Admin@123",
                displayName = "重复管理员",
                roles = new[] { AppRoles.Admin },
            });
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);
        var dupProblem = await dupResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(409, dupProblem!.Status);

        // 不存在的角色 -> 400 BadRequest
        var badRoleResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = $"badrole_{Guid.NewGuid():N}"[..16],
                password = "User@123",
                displayName = "无效角色用户",
                roles = new[] { "SuperAdmin" },
            });
        Assert.Equal(HttpStatusCode.BadRequest, badRoleResp.StatusCode);
        var badRoleProblem = await badRoleResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(400, badRoleProblem!.Status);

        // 不存在的用户 Id -> 404 NotFound
        var notFoundResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{Guid.NewGuid():N}",
            new { displayName = "不存在", isActive = true });
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
        var notFoundProblem = await notFoundResp.Content.ReadFromJsonAsync<ProblemDetails>(WcsWebApiFactory.JsonOptions);
        Assert.Equal(404, notFoundProblem!.Status);

        // 查询操作日志 take <= 0 -> 400 BadRequest
        var badTakeResp = await adminClient.GetAsync("/api/v1/operation-logs?take=0");
        Assert.Equal(HttpStatusCode.BadRequest, badTakeResp.StatusCode);

        // Operator 访问用户管理 -> 403，访问操作日志 -> 200
        var opName = $"oprbac_{Guid.NewGuid():N}"[..16];
        await _factory.SeedUserAsync(opName, "OpRbac@123", AppRoles.Operator);
        using var opClient = await _factory.CreateAuthenticatedClientAsync(opName, "OpRbac@123");

        Assert.Equal(HttpStatusCode.Forbidden, (await opClient.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await opClient.GetAsync("/api/v1/operation-logs?take=10")).StatusCode);
    }

    [Fact]
    public async Task DeactivatedUser_ExistingJwtImmediatelyReturns401()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        var opName = $"op_deact_{Guid.NewGuid():N}"[..16];
        var createResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = opName,
                password = "OpUser@123",
                displayName = "待停用操作员",
                roles = new[] { AppRoles.Operator },
            });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<ApiEnvelope<UserSummaryPayload>>(
            WcsWebApiFactory.JsonOptions))!.Data!;

        using var opClient = await _factory.CreateAuthenticatedClientAsync(opName, "OpUser@123");
        Assert.Equal(HttpStatusCode.OK, (await opClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await opClient.GetAsync("/api/v1/items")).StatusCode);

        // 管理员停用该用户
        var deactivateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{created.Id}",
            new { displayName = created.DisplayName, isActive = false });
        Assert.Equal(HttpStatusCode.OK, deactivateResp.StatusCode);

        // 已签发的 JWT 应立即在 OnTokenValidated 被拒绝并返回 401 Unauthorized
        Assert.Equal(HttpStatusCode.Unauthorized, (await opClient.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await opClient.GetAsync("/api/v1/items")).StatusCode);
    }

    [Fact]
    public async Task UsersManagement_AdminCannotRemoveOwnAdminRole_AndLengthValidationReturns400()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin", "Admin@123");

        var meEnvelope = await (await adminClient.GetAsync("/api/v1/auth/me"))
            .Content.ReadFromJsonAsync<ApiEnvelope<CurrentUserPayload>>(WcsWebApiFactory.JsonOptions);
        var adminId = meEnvelope!.Data!.Id;

        // 管理员不能移除自身的 Admin 角色
        var removeSelfAdminResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{adminId}/roles",
            new { roles = new[] { AppRoles.Operator } });
        Assert.Equal(HttpStatusCode.BadRequest, removeSelfAdminResp.StatusCode);

        // 用户名或显示名超过 64 字符 -> 400 BadRequest
        var tooLong65 = new string('a', 65);
        var longUserNameResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = tooLong65,
                password = "User@123",
                displayName = "正常显示名",
                roles = new[] { AppRoles.Viewer },
            });
        Assert.Equal(HttpStatusCode.BadRequest, longUserNameResp.StatusCode);

        var longDisplayResp = await adminClient.PostAsJsonAsync(
            "/api/v1/users",
            new
            {
                userName = $"valid_{Guid.NewGuid():N}"[..16],
                password = "User@123",
                displayName = tooLong65,
                roles = new[] { AppRoles.Viewer },
            });
        Assert.Equal(HttpStatusCode.BadRequest, longDisplayResp.StatusCode);

        var updateLongDisplayResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/users/{adminId}",
            new { displayName = tooLong65, isActive = true });
        Assert.Equal(HttpStatusCode.BadRequest, updateLongDisplayResp.StatusCode);
    }
}
