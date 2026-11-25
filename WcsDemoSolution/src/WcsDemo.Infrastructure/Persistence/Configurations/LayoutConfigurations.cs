using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Name);
    }
}

public sealed class LayoutVersionConfiguration : IEntityTypeConfiguration<LayoutVersion>
{
    public void Configure(EntityTypeBuilder<LayoutVersion> builder)
    {
        builder.ToTable("LayoutVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SnapshotJson).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.PublishedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => new { x.WarehouseId, x.VersionNumber }).IsUnique();
        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GridCellConfiguration : IEntityTypeConfiguration<GridCell>
{
    public void Configure(EntityTypeBuilder<GridCell> builder)
    {
        builder.ToTable("GridCells");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Connectivity).HasConversion<int>();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DeviceInstanceConfiguration : IEntityTypeConfiguration<DeviceInstance>
{
    public void Configure(EntityTypeBuilder<DeviceInstance> builder)
    {
        builder.ToTable("DeviceInstances");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.DeviceId }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Port }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ChargingStationConfiguration : IEntityTypeConfiguration<ChargingStation>
{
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

public sealed class BufferPositionConfiguration : IEntityTypeConfiguration<BufferPosition>
{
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
