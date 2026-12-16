using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Infrastructure.Persistence.Repositories;

namespace WcsDemo.Infrastructure;

/// <summary>基础设施层依赖注入注册：DbContext、仓储、工作单元与 Identity。</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>注册 MySQL <see cref="WcsDbContext"/>、<see cref="IUnitOfWork"/> 与各业务域仓储实现。</summary>
    /// <param name="services">依赖注入服务集合。</param>
    /// <param name="connectionString">MySQL 数据库连接字符串。</param>
    /// <returns>配置后的 <see cref="IServiceCollection"/>。</returns>
    public static IServiceCollection AddWcsInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("数据库连接串不能为空", nameof(connectionString));

        services.AddDbContext<WcsDbContext>(options =>
            options.UseMySql(connectionString, WcsDbContextFactory.ServerVersion));
        // 将 IUnitOfWork 解析到同一 Scoped WcsDbContext，确保同一次请求/作业周期内的仓储共享同一变更追踪与事务边界
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<WcsDbContext>());
        services.AddScoped<IItemRepository, ItemRepository>();
        services.AddScoped<ILocationRepository, LocationRepository>();
        services.AddScoped<IContainerRepository, ContainerRepository>();
        services.AddScoped<IInventoryTransactionRepository, InventoryTransactionRepository>();
        services.AddScoped<IMoveOrderRepository, MoveOrderRepository>();
        services.AddScoped<IInboundOrderRepository, InboundOrderRepository>();
        services.AddScoped<IOutboundOrderRepository, OutboundOrderRepository>();
        services.AddScoped<ITransferTaskRepository, TransferTaskRepository>();
        services.AddScoped<ITaskStepRepository, TaskStepRepository>();
        services.AddScoped<ITaskEventRepository, TaskEventRepository>();
        services.AddScoped<IDeviceStateSnapshotRepository, DeviceStateSnapshotRepository>();
        services.AddScoped<ILayoutRepository, LayoutRepository>();
        services.AddScoped<IChargingPolicyRepository, ChargingPolicyRepository>();
        services.AddScoped<ISimulationSettingRepository, SimulationSettingRepository>();
        services.AddScoped<IOperationLogRepository, OperationLogRepository>();

        return services;
    }

    /// <summary>注册 ASP.NET Core Identity 核心服务与 EF Core 存储。</summary>
    /// <remarks>使用 <c>AddIdentityCore</c> 而非 <c>AddIdentity</c>，避免在纯 Web API + JWT 认证模式下注入不必要的 Cookie 重定向中间件。</remarks>
    /// <param name="services">依赖注入服务集合。</param>
    /// <returns>可继续链式配置的 <see cref="IdentityBuilder"/>。</returns>
    public static IdentityBuilder AddWcsIdentity(this IServiceCollection services) =>
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                // 密码策略与默认种子账号（Admin@123）保持一致
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequiredLength = 6;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<WcsDbContext>();
}
