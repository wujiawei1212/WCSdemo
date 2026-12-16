using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>幂等初始化系统角色与默认管理员账号（admin / Admin@123）。</summary>
public static class IdentitySeeder
{
    /// <summary>确保内置角色及默认 <c>admin</c> 管理员账号存在并具备 <see cref="AppRoles.Admin"/> 角色。</summary>
    /// <remarks>在独立 DI 作用域内执行，重复调用不会产生重复记录；若 <c>admin</c> 已存在但缺少管理员角色会自动补齐。</remarks>
    /// <param name="serviceProvider">根或作用域服务提供程序。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task SeedAsync(
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        using var scope = serviceProvider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        foreach (var role in AppRoles.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await roleManager.RoleExistsAsync(role))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole(role));
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"初始化角色 {role} 失败：{string.Join("; ", roleResult.Errors.Select(e => e.Description))}");
                }
            }
        }

        var admin = await userManager.FindByNameAsync("admin");
        if (admin is null)
        {
            admin = new ApplicationUser
            {
                UserName = "admin",
                Email = "admin@wcsdemo.local",
                EmailConfirmed = true,
                DisplayName = "系统管理员",
                IsActive = true,
                CreatedAt = BeijingTime.Now,
            };

            var createResult = await userManager.CreateAsync(admin, "Admin@123");
            if (!createResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"初始化管理员失败：{string.Join("; ", createResult.Errors.Select(e => e.Description))}");
            }
        }

        // 即使历史库中已存在 admin 账号，也需兜底确保其保留 Admin 角色权限
        if (!await userManager.IsInRoleAsync(admin, AppRoles.Admin))
        {
            var addRoleResult = await userManager.AddToRoleAsync(admin, AppRoles.Admin);
            if (!addRoleResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"赋予管理员角色失败：{string.Join("; ", addRoleResult.Errors.Select(e => e.Description))}");
            }
        }
    }
}
