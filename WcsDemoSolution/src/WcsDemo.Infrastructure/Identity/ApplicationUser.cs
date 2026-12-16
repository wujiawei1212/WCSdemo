using Microsoft.AspNetCore.Identity;
using WcsDemo.Domain.Common;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>系统用户实体（基于 ASP.NET Core Identity 扩展）。</summary>
public sealed class ApplicationUser : IdentityUser
{
    /// <summary>界面展示名称。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>账号是否启用；设为 <c>false</c> 时禁止登录但保留操作审计与创建记录。</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>账号创建时间（北京时间 UTC+8）。</summary>
    public DateTime CreatedAt { get; set; } = BeijingTime.Now;
}
