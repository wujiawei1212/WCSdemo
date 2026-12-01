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
    }
}
