using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wms;

/// <summary>WMS 模块服务注册。</summary>
public static class WmsServiceCollectionExtensions
{
    public static IServiceCollection AddWcsWms(this IServiceCollection services)
    {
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
