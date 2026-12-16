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
    /// <summary>
    /// 注册 WCS 调度引擎、设备通信驱动、内存状态/预约组件及面向 API 的控制服务。
    /// </summary>
    /// <remarks>
    /// <see cref="WcsEngine"/> 同时以单例、<see cref="IWcsEngineControl"/> 与后台托管服务三种角色暴露同一实例，
    /// 保证 API 控制指令与单调度循环共享同一内存状态。
    /// </remarks>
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
