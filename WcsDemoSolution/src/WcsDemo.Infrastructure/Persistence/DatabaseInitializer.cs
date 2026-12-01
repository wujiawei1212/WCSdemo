using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>启动时自动执行 EF Core 关系型数据库迁移（带指数退避重试，兼容容器冷启动）。</summary>
public static class DatabaseInitializer
{
    /// <summary>
    /// 若底层为关系型数据库则执行 <see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/> 并返回 <c>true</c>；
    /// 非关系型（如测试 InMemory）直接跳过并返回 <c>false</c>。
    /// </summary>
    public static async Task<bool> MigrateAsync(
        IServiceProvider serviceProvider,
        int maxRetries = 5,
        TimeSpan? initialDelay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetries, 1);

        var delay = initialDelay ?? TimeSpan.FromSeconds(2);
        if (delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(initialDelay), "初始退避时间不能为负数");

        var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("DatabaseInitializer");

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            if (!db.Database.IsRelational())
                return false;

            try
            {
                logger?.LogInformation("正在检查并应用数据库迁移（第 {Attempt}/{MaxRetries} 次尝试）...", attempt, maxRetries);
                await db.Database.MigrateAsync(cancellationToken);
                logger?.LogInformation("数据库迁移检查完成");
                return true;
            }
            catch (Exception ex) when (attempt < maxRetries && ex is not OperationCanceledException)
            {
                logger?.LogWarning(
                    ex,
                    "数据库迁移第 {Attempt}/{MaxRetries} 次失败，将在 {DelaySeconds:F1} 秒后重试",
                    attempt,
                    maxRetries,
                    delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 15_000));
            }
        }

        return false;
    }
}
