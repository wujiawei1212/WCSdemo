namespace WcsDemo.Domain.Common;

/// <summary>工作单元：统一提交当前仓储变更。</summary>
public interface IUnitOfWork
{
    /// <summary>将当前工作单元内追踪的变更持久化保存。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>受影响的记录数。</returns>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>在数据库事务内执行多步持久化操作（非关系型提供程序时直接顺序执行）。</summary>
    /// <param name="action">事务内要执行的异步委托。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default);
}
