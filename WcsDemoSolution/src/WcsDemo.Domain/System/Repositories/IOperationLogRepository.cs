namespace WcsDemo.Domain.System.Repositories;

/// <summary>操作日志仓储。</summary>
public interface IOperationLogRepository
{
    /// <summary>新增操作审计日志。</summary>
    Task AddAsync(OperationLog log, CancellationToken cancellationToken = default);

    /// <summary>按时间倒序获取最近指定条数的操作日志。</summary>
    /// <param name="take">最大返回条数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作日志只读列表。</returns>
    Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
