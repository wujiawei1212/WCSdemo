using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>搬运/充电任务实体映射配置。</summary>
public sealed class TransferTaskConfiguration : IEntityTypeConfiguration<TransferTask>
{
    /// <summary>配置 <see cref="TransferTask"/> 唯一任务号、调度优先级复合索引及父子任务自引用限制外键。</summary>
    public void Configure(EntityTypeBuilder<TransferTask> builder)
    {
        builder.ToTable("TransferTasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TaskNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.TaskNo).IsUnique();
        // 任务类型与状态以 varchar(32) 落库，新增任务类型或状态时无需修改列枚举定义
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.SourceCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.TargetCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.OrderNo).HasMaxLength(32);
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.Property(x => x.StartedAt).HasColumnType(DbTypes.Timestamp);
        builder.Property(x => x.FinishedAt).HasColumnType(DbTypes.Timestamp);
        // 复合索引 (Status, Priority) 直接覆盖调度循环按 Queued + Priority 排序拉取待派发任务
        builder.HasIndex(x => new { x.Status, x.Priority });
        builder.HasIndex(x => x.ParentTaskId);
        builder.HasIndex(x => x.OrderNo);
        builder.HasIndex(x => x.CreatedAt);
        // 自引用父任务采用 Restrict：避免 MySQL 自引用级联限制并防止误删复合父任务导致子任务静默丢失
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.ParentTaskId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>任务分段步骤实体映射配置。</summary>
public sealed class TaskStepConfiguration : IEntityTypeConfiguration<TaskStep>
{
    /// <summary>配置 <see cref="TaskStep"/> 分段顺序复合索引、长文本指令参数及随任务级联删除。</summary>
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
        // 匹配按任务依次顺序读取分段步骤（SegmentIndex 升序）的查询模式
        builder.HasIndex(x => new { x.TransferTaskId, x.SegmentIndex });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>任务生命周期事件实体映射配置。</summary>
public sealed class TaskEventConfiguration : IEntityTypeConfiguration<TaskEvent>
{
    /// <summary>配置 <see cref="TaskEvent"/> 时间线复合索引、长文本详情及随任务级联删除。</summary>
    public void Configure(EntityTypeBuilder<TaskEvent> builder)
    {
        builder.ToTable("TaskEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Detail).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        // 匹配按任务查询事件时间线（OccurredAt 升序）的访问模式
        builder.HasIndex(x => new { x.TransferTaskId, x.OccurredAt });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
