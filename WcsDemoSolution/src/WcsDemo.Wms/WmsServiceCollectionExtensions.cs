using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wms;

/// <summary>WMS 模块服务注册。</summary>
public static class WmsServiceCollectionExtensions
{
    /// <summary>向 DI 容器注册 WMS 仓储编排、分配策略、可达性/清障规划及 WCS 任务回调服务。</summary>
    public static IServiceCollection AddWcsWms(this IServiceCollection services)
    {
        // 允许宿主应用在调用 AddWcsWms 前注册自定义监控通知器（如 SignalR 推送）
        services.TryAddSingleton<IWcsMonitorNotifier, NullWcsMonitorNotifier>();
        services.AddScoped<IReachabilityService, ReachabilityService>();
        services.AddScoped<ILayoutService, LayoutService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IItemService, ItemService>();
        services.AddScoped<ILocationAllocationStrategy, DefaultLocationAllocationStrategy>();
        services.AddScoped<IOutboundAllocationStrategy, FifoOutboundAllocationStrategy>();
        services.AddScoped<IConveyorAllocationStrategy, DefaultConveyorAllocationStrategy>();
        services.AddScoped<ILocationService, LocationService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<IRelocationService, RelocationService>();
        services.AddScoped<IInboundService, InboundService>();
        services.AddScoped<IOutboundService, OutboundService>();
        services.AddScoped<ITaskCompletionCallback, WmsTaskCompletionCallback>();
        return services;
    }
}
