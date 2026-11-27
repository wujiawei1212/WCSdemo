using Microsoft.AspNetCore.Identity;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>系统用户（ASP.NET Core Identity）。</summary>
public sealed class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
