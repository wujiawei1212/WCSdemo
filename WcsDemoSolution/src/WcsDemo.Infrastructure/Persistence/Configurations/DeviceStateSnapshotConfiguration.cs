using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>设备状态快照实体映射配置：每台设备保留一条最新快照，用于重启状态恢复与监控面板兜底。</summary>
public sealed class DeviceStateSnapshotConfiguration : IEntityTypeConfiguration<DeviceStateSnapshot>
{
    /// <summary>配置 <see cref="DeviceStateSnapshot"/> 主键、字符串枚举列与更新时间索引。</summary>
    public void Configure(EntityTypeBuilder<DeviceStateSnapshot> builder)
    {
        builder.ToTable("DeviceStateSnapshots");
        // 以设备自然编码作为主键，Upsert 时直接按 DeviceId 覆盖最新状态
        builder.HasKey(x => x.DeviceId);
        builder.Property(x => x.DeviceId).HasMaxLength(32);
        // 枚举统一以 varchar(32) 字符串落库，兼顾可读性并支持后续追加枚举值时免改表结构
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ChargingState).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.HoistId).HasMaxLength(32);
        builder.Property(x => x.UpdatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.UpdatedAt);
    }
}
