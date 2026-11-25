namespace WcsDemo.Domain.System.Repositories;

/// <summary>操作日志仓储。</summary>
public interface IOperationLogRepository
{
    Task AddAsync(OperationLog log, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
