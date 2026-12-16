using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.System;

/// <summary>操作日志（审计）。</summary>
public sealed class OperationLog : Entity
{
    private OperationLog()
    {
    }

    /// <summary>创建操作审计日志。</summary>
    public OperationLog(string category, string message, string? userName = null)
    {
        if (string.IsNullOrWhiteSpace(category))
            throw new DomainException("操作日志分类不能为空");
        if (string.IsNullOrWhiteSpace(message))
            throw new DomainException("操作日志内容不能为空");

        Category = category;
        Message = message;
        UserName = userName;
        OccurredAt = BeijingTime.Now;
    }

    public string Category { get; private set; } = null!;

    public string Message { get; private set; } = null!;

    public string? UserName { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
