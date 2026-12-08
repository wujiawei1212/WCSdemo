using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("Items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Sku).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Sku).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Specification).HasMaxLength(256);
    }
}

public sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.ToTable("Locations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasIndex(x => new { x.Row, x.Column, x.Layer }).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.Status);
    }
}

public sealed class ContainerConfiguration : IEntityTypeConfiguration<Container>
{
    public void Configure(EntityTypeBuilder<Container> builder)
    {
        builder.ToTable("Containers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Barcode).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Barcode).IsUnique();
        builder.Property(x => x.BatchNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.BatchNo);
        builder.Property(x => x.InboundAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.InboundAt);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.LocationId);
        builder.HasIndex(x => x.StagingBufferId);
        builder.HasIndex(x => x.StagedByTaskId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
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
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
