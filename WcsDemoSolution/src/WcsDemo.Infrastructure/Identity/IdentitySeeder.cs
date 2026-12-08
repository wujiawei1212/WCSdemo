using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>幂等初始化系统角色与默认管理员账号（admin / Admin@123）。</summary>
public static class IdentitySeeder
{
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
