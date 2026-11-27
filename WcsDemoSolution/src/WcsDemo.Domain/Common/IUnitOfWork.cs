namespace WcsDemo.Domain.Common;

/// <summary>工作单元：统一提交当前仓储变更。</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>在数据库事务内执行多步持久化操作（非关系型提供程序时直接顺序执行）。</summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default);
}
