using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.System;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>系统操作审计日志实体映射配置。</summary>
public sealed class OperationLogConfiguration : IEntityTypeConfiguration<OperationLog>
{
    /// <summary>配置 <see cref="OperationLog"/> 字段长度、可空操作人及发生时间索引。</summary>
    public void Configure(EntityTypeBuilder<OperationLog> builder)
    {
        builder.ToTable("OperationLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Category).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(1024).IsRequired();
        // 后台自动调度或系统任务触发的日志允许不关联具体登录用户名
        builder.Property(x => x.UserName).HasMaxLength(64);
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        // 支撑按发生时间倒序分页读取最近审计日志
        builder.HasIndex(x => x.OccurredAt);
    }
}
