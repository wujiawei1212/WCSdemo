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

/// <summary>基础设施注册：DbContext、仓储、工作单元与 Identity。</summary>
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
    public static IdentityBuilder AddWcsIdentity(this IServiceCollection services) =>
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequiredLength = 6;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<WcsDbContext>();
}
