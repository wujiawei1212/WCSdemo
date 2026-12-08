using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class ChargingPolicyConfiguration : IEntityTypeConfiguration<ChargingPolicy>
{
    public void Configure(EntityTypeBuilder<ChargingPolicy> builder)
    {
        builder.ToTable("ChargingPolicies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32);
        builder.HasIndex(x => x.DeviceId).IsUnique();
        builder.Property(x => x.ChargeTaskPriority).HasConversion<string>().HasMaxLength(32).IsRequired();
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

public sealed class SimulationSettingConfiguration : IEntityTypeConfiguration<SimulationSetting>
{
    public void Configure(EntityTypeBuilder<SimulationSetting> builder)
    {
        builder.ToTable("SimulationSettings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.AutoConfirmOutboundPickup)
            .HasDefaultValue(true)
            .ValueGeneratedNever();
        builder.Property(x => x.StandbyBatteryDrainPerMinute)
            .HasDefaultValue(1.0)
            .ValueGeneratedNever();
    }
}
