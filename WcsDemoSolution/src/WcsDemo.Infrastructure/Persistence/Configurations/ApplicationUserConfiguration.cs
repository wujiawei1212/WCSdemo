using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>系统用户实体附加字段映射配置（补充 ASP.NET Core Identity 默认 <c>AspNetUsers</c> 表）。</summary>
public sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    /// <summary>配置 <see cref="ApplicationUser"/> 的展示名称长度、启用状态与创建时间列类型。</summary>
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.Property(x => x.DisplayName).HasMaxLength(64).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
    }
}
