using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>仓库主实体映射配置。</summary>
public sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    /// <summary>配置 <see cref="Warehouse"/> 主键、名称长度与名称索引。</summary>
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Name);
    }
}

/// <summary>仓库布局版本实体映射配置。</summary>
public sealed class LayoutVersionConfiguration : IEntityTypeConfiguration<LayoutVersion>
{
    /// <summary>配置 <see cref="LayoutVersion"/> 快照 JSON 列、版本唯一索引及仓库限制外键。</summary>
    public void Configure(EntityTypeBuilder<LayoutVersion> builder)
    {
        builder.ToTable("LayoutVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SnapshotJson).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.PublishedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        // 同一仓库下版本号唯一递增，防止并发发布产生重复版本号
        builder.HasIndex(x => new { x.WarehouseId, x.VersionNumber }).IsUnique();
        // 限制删除仓库，避免误删仍挂有历史布局版本的仓库记录
        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>布局网格单元实体映射配置。</summary>
public sealed class GridCellConfiguration : IEntityTypeConfiguration<GridCell>
{
    /// <summary>配置 <see cref="GridCell"/> 单元类型字符串枚举、位掩码连通性、坐标唯一索引与级联删除。</summary>
    public void Configure(EntityTypeBuilder<GridCell> builder)
    {
        builder.ToTable("GridCells");
        builder.HasKey(x => x.Id);
        // 网格类型使用 varchar(32) 字符串枚举以便免迁移扩展
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        // Connectivity 为 [Flags] 方向位掩码枚举，按整型存储便于位运算与紧凑落库
        builder.Property(x => x.Connectivity).HasConversion<int>();
        // 同一布局版本下每个三维坐标最多存在一个网格定义
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        // 布局版本删除时级联清理其全部网格单元
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>布局设备实例实体映射配置。</summary>
public sealed class DeviceInstanceConfiguration : IEntityTypeConfiguration<DeviceInstance>
{
    /// <summary>配置 <see cref="DeviceInstance"/> 设备编码与监听端口双唯一约束及级联删除。</summary>
    public void Configure(EntityTypeBuilder<DeviceInstance> builder)
    {
        builder.ToTable("DeviceInstances");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        // 同一布局版本内设备编号与 TCP 模拟监听端口均不得冲突
        builder.HasIndex(x => new { x.LayoutVersionId, x.DeviceId }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Port }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>布局充电桩实体映射配置。</summary>
public sealed class ChargingStationConfiguration : IEntityTypeConfiguration<ChargingStation>
{
    /// <summary>配置 <see cref="ChargingStation"/> 编码/坐标双唯一索引及级联删除。</summary>
    public void Configure(EntityTypeBuilder<ChargingStation> builder)
    {
        builder.ToTable("ChargingStations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>布局缓存位实体映射配置。</summary>
public sealed class BufferPositionConfiguration : IEntityTypeConfiguration<BufferPosition>
{
    /// <summary>配置 <see cref="BufferPosition"/> 编码/坐标双唯一索引及级联删除。</summary>
    public void Configure(EntityTypeBuilder<BufferPosition> builder)
    {
        builder.ToTable("BufferPositions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
