using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>四向车充电策略实体映射配置。</summary>
public sealed class ChargingPolicyConfiguration : IEntityTypeConfiguration<ChargingPolicy>
{
    /// <summary>配置全局/单车策略唯一索引、字符串枚举及数据库默认值边界。</summary>
    public void Configure(EntityTypeBuilder<ChargingPolicy> builder)
    {
        builder.ToTable("ChargingPolicies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32);
        // DeviceId 为 null 表示全局默认策略，非空表示单车覆盖策略；唯一索引防止同设备出现多条策略
        builder.HasIndex(x => x.DeviceId).IsUnique();
        // 优先级枚举以 varchar(32) 字符串落库，便于新增枚举项时免迁移扩展
        builder.Property(x => x.ChargeTaskPriority).HasConversion<string>().HasMaxLength(32).IsRequired();
        // 配合 ValueGeneratedNever：保留表结构默认值兜底，同时确保插入时以领域实体自身赋值为准而非被 EF 当作数据库生成列忽略
        builder.Property(x => x.ChargeInterruptibleThreshold)
            .HasDefaultValue(50.0)
            .ValueGeneratedNever();
        builder.Property(x => x.IdleChargeTriggerThreshold)
            .HasDefaultValue(70.0)
            .ValueGeneratedNever();
        builder.Property(x => x.IdleChargeDelayMinutes)
            .HasDefaultValue(10)
            .ValueGeneratedNever();
    }
}

/// <summary>全局仿真参数实体映射配置。</summary>
public sealed class SimulationSettingConfiguration : IEntityTypeConfiguration<SimulationSetting>
{
    /// <summary>配置全局仿真参数表及列默认值（以领域层值为准）。</summary>
    public void Configure(EntityTypeBuilder<SimulationSetting> builder)
    {
        builder.ToTable("SimulationSettings");
        builder.HasKey(x => x.Id);
        // ValueGeneratedNever 确保当实体属性值恰好等于列默认值时仍由应用显式写入
        builder.Property(x => x.AutoConfirmOutboundPickup)
            .HasDefaultValue(true)
            .ValueGeneratedNever();
        builder.Property(x => x.StandbyBatteryDrainPerMinute)
            .HasDefaultValue(1.0)
            .ValueGeneratedNever();
    }
}
