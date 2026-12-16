using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>物料主数据实体映射配置。</summary>
public sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    /// <summary>配置 <see cref="Item"/> 主键、全局唯一 SKU 索引及字段长度。</summary>
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("Items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Sku).HasMaxLength(64).IsRequired();
        // SKU 为业务唯一编码，数据库层兜底防止并发导入或重复建档
        builder.HasIndex(x => x.Sku).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Specification).HasMaxLength(256);
    }
}

/// <summary>货位实体映射配置。</summary>
public sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    /// <summary>配置 <see cref="Location"/> 双重唯一约束（编码与三维坐标）及状态索引。</summary>
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.ToTable("Locations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        // 货位编码与三维物理坐标 (Row, Column, Layer) 必须同时唯一，防止逻辑编码与物理格子错位冲突
        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasIndex(x => new { x.Row, x.Column, x.Layer }).IsUnique();
        // 状态枚举以 varchar(32) 落库，便于新增状态值时免迁移兼容，并加索引加速空闲货位分配查询
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.Status);
    }
}

/// <summary>容器库存实体映射配置。</summary>
public sealed class ContainerConfiguration : IEntityTypeConfiguration<Container>
{
    /// <summary>配置 <see cref="Container"/> 唯一条码、出入库/暂存索引及物料限制外键。</summary>
    public void Configure(EntityTypeBuilder<Container> builder)
    {
        builder.ToTable("Containers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Barcode).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Barcode).IsUnique();
        builder.Property(x => x.BatchNo).HasMaxLength(32).IsRequired();
        // BatchNo 与 InboundAt 索引支撑 FIFO / LIFO 及按批次出库分配排序
        builder.HasIndex(x => x.BatchNo);
        builder.Property(x => x.InboundAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.InboundAt);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        // Status / LocationId / StagingBufferId / StagedByTaskId 索引分别加速在库查询、货位反查与接驳暂存清理
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.LocationId);
        builder.HasIndex(x => x.StagingBufferId);
        builder.HasIndex(x => x.StagedByTaskId);
        // 限制删除：存在库存容器关联时禁止删除物料主数据，避免悬空库存引用
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>库存流水账实体映射配置。</summary>
public sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
    /// <summary>配置 <see cref="InventoryTransaction"/> 流水时间/容器/缓存位索引及物料审计外键。</summary>
    public void Configure(EntityTypeBuilder<InventoryTransaction> builder)
    {
        builder.ToTable("InventoryTransactions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.OrderNo).HasMaxLength(32);
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.OccurredAt);
        builder.HasIndex(x => x.ContainerId);
        builder.HasIndex(x => x.FromBufferId);
        builder.HasIndex(x => x.ToBufferId);
        // 限制删除：保留历史库存流水与物料主数据的审计完整性
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
