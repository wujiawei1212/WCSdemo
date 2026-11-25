using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemo.Infrastructure;

/// <summary>基础设施注册：DbContext、仓储与工作单元。</summary>
public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddWcsInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("数据库连接串不能为空", nameof(connectionString));

        services.AddDbContext<WcsDbContext>(options =>
            options.UseMySql(connectionString, WcsDbContextFactory.ServerVersion));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<WcsDbContext>());

        return services;
    }
}
