namespace WcsDemo.Domain.Common;

/// <summary>工作单元：统一提交当前仓储变更。</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
