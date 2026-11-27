using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemoWebApi.Tests;

/// <summary>WebApi 集成测试工厂（使用独立内存数据库与测试 JWT 配置）。</summary>
public sealed class WcsWebApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"webapi-tests-{Guid.NewGuid():N}";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "wcsdemo-test-signing-key-at-least-32-bytes!",
                ["Jwt:Issuer"] = "WcsDemo.Tests",
                ["Jwt:Audience"] = "WcsDemo.Tests.Client",
                ["Jwt:ExpireMinutes"] = "60",
                ["Identity:SeedDefaultAdmin"] = "true",
                ["Serilog:ConsoleOnly"] = "true",
            });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<WcsDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<IDbContextOptionsConfiguration<WcsDbContext>>();

            services.AddDbContext<WcsDbContext>(options =>
                options.UseInMemoryDatabase(_dbName));
        });
    }

    /// <summary>在测试库中创建指定角色的用户（幂等检查）。</summary>
    public async Task<ApplicationUser> SeedUserAsync(
        string userName,
        string password,
        string role,
        bool isActive = true,
        string? displayName = null)
    {
        using var scope = Services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        if (!await roleManager.RoleExistsAsync(role))
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole(role));
            if (!roleResult.Succeeded)
                throw new InvalidOperationException(string.Join("; ", roleResult.Errors.Select(e => e.Description)));
        }

        var existing = await userManager.FindByNameAsync(userName);
        if (existing is not null)
            return existing;

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = $"{userName}@wcsdemo.local",
            EmailConfirmed = true,
            DisplayName = displayName ?? userName,
            IsActive = isActive,
            CreatedAt = DateTime.UtcNow,
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
            throw new InvalidOperationException(string.Join("; ", createResult.Errors.Select(e => e.Description)));

        var addRoleResult = await userManager.AddToRoleAsync(user, role);
        if (!addRoleResult.Succeeded)
            throw new InvalidOperationException(string.Join("; ", addRoleResult.Errors.Select(e => e.Description)));

        return user;
    }

    /// <summary>创建已携带指定账号 JWT 的 HttpClient。</summary>
    public async Task<HttpClient> CreateAuthenticatedClientAsync(string userName, string password)
    {
        var client = CreateClient();
        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName, password });
        loginResp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await loginResp.Content.ReadAsStreamAsync());
        var token = doc.RootElement
            .GetProperty("data")
            .GetProperty("token")
            .GetString();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("登录响应未包含有效的 JWT Token");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
