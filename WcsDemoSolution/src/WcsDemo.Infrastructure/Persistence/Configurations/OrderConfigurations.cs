using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class InboundOrderConfiguration : IEntityTypeConfiguration<InboundOrder>
{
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
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class InboundOrderLineConfiguration : IEntityTypeConfiguration<InboundOrderLine>
{
    public void Configure(EntityTypeBuilder<InboundOrderLine> builder)
    {
        builder.ToTable("InboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.InboundOrderId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class OutboundOrderConfiguration : IEntityTypeConfiguration<OutboundOrder>
{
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

public sealed class OutboundOrderLineConfiguration : IEntityTypeConfiguration<OutboundOrderLine>
{
    public void Configure(EntityTypeBuilder<OutboundOrderLine> builder)
    {
        builder.ToTable("OutboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TargetConveyorId).HasMaxLength(32);
        builder.HasIndex(x => x.OutboundOrderId);
        builder.HasIndex(x => x.ContainerId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
