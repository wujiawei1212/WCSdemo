using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.System;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class OperationLogConfiguration : IEntityTypeConfiguration<OperationLog>
{
    public void Configure(EntityTypeBuilder<OperationLog> builder)
    {
        builder.ToTable("OperationLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Category).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(1024).IsRequired();
        builder.Property(x => x.UserName).HasMaxLength(64);
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.OccurredAt);
    }
}
