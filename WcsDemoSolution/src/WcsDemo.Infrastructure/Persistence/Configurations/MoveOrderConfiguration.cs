using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>移库单聚合根实体映射配置。</summary>
public sealed class MoveOrderConfiguration : IEntityTypeConfiguration<MoveOrder>
{
    /// <summary>配置 <see cref="MoveOrder"/> 唯一单号、状态/父任务索引及明细集合私有字段绑定。</summary>
    public void Configure(EntityTypeBuilder<MoveOrder> builder)
    {
        builder.ToTable("MoveOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.ParentTaskId);
        // 明细行完全从属于移库单聚合根，主单删除时级联清理明细
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.MoveOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        // 直接绑定私有支撑字段 _lines，维护领域层 IReadOnlyCollection 封装不变量
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>移库单明细行实体映射配置。</summary>
public sealed class MoveOrderLineConfiguration : IEntityTypeConfiguration<MoveOrderLine>
{
    /// <summary>配置 <see cref="MoveOrderLine"/> 关联索引，加速按单据、容器及源/目标缓存位查询。</summary>
    public void Configure(EntityTypeBuilder<MoveOrderLine> builder)
    {
        builder.ToTable("MoveOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.MoveOrderId);
        builder.HasIndex(x => x.ContainerId);
        builder.HasIndex(x => x.SourceBufferId);
        builder.HasIndex(x => x.TargetBufferId);
    }
}
