using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;

namespace WcsDemo.Wcs;

/// <summary>WCS 引擎与设备驱动依赖注入扩展。</summary>
public static class WcsServiceCollectionExtensions
{
    public static IServiceCollection AddWcsEngine(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<WcsOptions>(configuration.GetSection(WcsOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWcsMonitorNotifier, NullWcsMonitorNotifier>();

        services.AddSingleton<DeviceStateStore>();
        services.AddSingleton<SpaceReservationManager>();
        services.AddSingleton<RoutePlanner>();
        services.AddSingleton<HoistScheduler>();
        services.AddSingleton<TransferTaskOrchestrator>();
        services.AddSingleton<BatteryChargeScheduler>();
        services.AddSingleton<IDeviceClientManager, DeviceClientManager>();

        services.AddSingleton<WcsEngine>();
        services.AddSingleton<IWcsEngineControl>(sp => sp.GetRequiredService<WcsEngine>());
        services.AddHostedService(sp => sp.GetRequiredService<WcsEngine>());

        services.AddScoped<IWcsControlService, WcsControlService>();
        return services;
    }
}
