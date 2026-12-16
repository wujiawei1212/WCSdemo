using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>入库单聚合根实体映射配置。</summary>
public sealed class InboundOrderConfiguration : IEntityTypeConfiguration<InboundOrder>
{
    /// <summary>配置 <see cref="InboundOrder"/> 唯一单号、字符串状态、级联明细与私有字段访问模式。</summary>
    public void Configure(EntityTypeBuilder<InboundOrder> builder)
    {
        builder.ToTable("InboundOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.SourceConveyorId).HasMaxLength(32);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.InboundOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        // 通过私有字段回填集合，避免绕过领域聚合方法修改明细
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>入库单明细行实体映射配置。</summary>
public sealed class InboundOrderLineConfiguration : IEntityTypeConfiguration<InboundOrderLine>
{
    /// <summary>配置 <see cref="InboundOrderLine"/> 主单索引与物料限制外键。</summary>
    public void Configure(EntityTypeBuilder<InboundOrderLine> builder)
    {
        builder.ToTable("InboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.InboundOrderId);
        // 限制删除物料，防止入库单明细出现悬空 ItemId
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>出库单聚合根实体映射配置。</summary>
public sealed class OutboundOrderConfiguration : IEntityTypeConfiguration<OutboundOrder>
{
    /// <summary>配置 <see cref="OutboundOrder"/> 唯一单号、字符串状态、级联明细与私有字段访问模式。</summary>
    public void Configure(EntityTypeBuilder<OutboundOrder> builder)
    {
        builder.ToTable("OutboundOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.OutboundOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>出库单明细行实体映射配置。</summary>
public sealed class OutboundOrderLineConfiguration : IEntityTypeConfiguration<OutboundOrderLine>
{
    /// <summary>配置 <see cref="OutboundOrderLine"/> 主单/容器索引及物料限制外键。</summary>
    public void Configure(EntityTypeBuilder<OutboundOrderLine> builder)
    {
        builder.ToTable("OutboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TargetConveyorId).HasMaxLength(32);
        builder.HasIndex(x => x.OutboundOrderId);
        // 加速按指定出库容器反查占用状态
        builder.HasIndex(x => x.ContainerId);
        // 限制删除物料，保留历史出库单据可追溯性
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
