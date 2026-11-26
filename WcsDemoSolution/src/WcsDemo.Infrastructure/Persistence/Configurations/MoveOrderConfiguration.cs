using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class MoveOrderConfiguration : IEntityTypeConfiguration<MoveOrder>
{
    public void Configure(EntityTypeBuilder<MoveOrder> builder)
    {
        builder.ToTable("MoveOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.ParentTaskId);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.MoveOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class MoveOrderLineConfiguration : IEntityTypeConfiguration<MoveOrderLine>
{
    public void Configure(EntityTypeBuilder<MoveOrderLine> builder)
    {
        builder.ToTable("MoveOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.MoveOrderId);
        builder.HasIndex(x => x.ContainerId);
        builder.HasIndex(x => x.SourceBufferId);
        builder.HasIndex(x => x.TargetBufferId);
    }
}
