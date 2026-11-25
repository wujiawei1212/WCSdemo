using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class TransferTaskConfiguration : IEntityTypeConfiguration<TransferTask>
{
    public void Configure(EntityTypeBuilder<TransferTask> builder)
    {
        builder.ToTable("TransferTasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TaskNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.TaskNo).IsUnique();
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.SourceCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.TargetCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.OrderNo).HasMaxLength(32);
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.Property(x => x.StartedAt).HasColumnType(DbTypes.Timestamp);
        builder.Property(x => x.FinishedAt).HasColumnType(DbTypes.Timestamp);
        builder.HasIndex(x => new { x.Status, x.Priority });
        builder.HasIndex(x => x.ParentTaskId);
        builder.HasIndex(x => x.OrderNo);
        builder.HasIndex(x => x.CreatedAt);
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.ParentTaskId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TaskStepConfiguration : IEntityTypeConfiguration<TaskStep>
{
    public void Configure(EntityTypeBuilder<TaskStep> builder)
    {
        builder.ToTable("TaskSteps");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Command).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ArgsJson).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.ResourceKey).HasMaxLength(64);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.Property(x => x.StartedAt).HasColumnType(DbTypes.Timestamp);
        builder.Property(x => x.FinishedAt).HasColumnType(DbTypes.Timestamp);
        builder.HasIndex(x => new { x.TransferTaskId, x.SegmentIndex });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TaskEventConfiguration : IEntityTypeConfiguration<TaskEvent>
{
    public void Configure(EntityTypeBuilder<TaskEvent> builder)
    {
        builder.ToTable("TaskEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Detail).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => new { x.TransferTaskId, x.OccurredAt });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
