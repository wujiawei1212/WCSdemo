using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class DeviceStateSnapshotConfiguration : IEntityTypeConfiguration<DeviceStateSnapshot>
{
    public void Configure(EntityTypeBuilder<DeviceStateSnapshot> builder)
    {
        builder.ToTable("DeviceStateSnapshots");
        builder.HasKey(x => x.DeviceId);
        builder.Property(x => x.DeviceId).HasMaxLength(32);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ChargingState).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.HoistId).HasMaxLength(32);
        builder.Property(x => x.UpdatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.UpdatedAt);
    }
}
