using Microsoft.Extensions.Diagnostics.HealthChecks;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemoWebApi.Common;

/// <summary>轻量数据库连通性健康检查。</summary>
public sealed class DatabaseHealthCheck(WcsDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);
        return canConnect
            ? HealthCheckResult.Healthy("数据库连接正常")
            : HealthCheckResult.Unhealthy("无法连接到数据库");
    }
}
