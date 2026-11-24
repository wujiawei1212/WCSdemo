using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;

namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器服务注册。</summary>
public static class SimulatorServiceCollectionExtensions
{
    public static IServiceCollection AddDeviceSimulator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SimulatorOptions>(configuration.GetSection(SimulatorOptions.SectionName));

        services.AddSingleton(_ => new FaultInjector());

        services.AddSingleton<ILayoutSource>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SimulatorOptions>>().Value;
            // 与 appsettings.json 的加载基准一致：dotnet run 时内容根为项目目录；
            // 发布/直接运行 exe 时内容根默认即程序目录。
            var env = sp.GetRequiredService<IHostEnvironment>();
            var path = Path.GetFullPath(options.Layout.FilePath, env.ContentRootPath);
            return new FileLayoutSource(path);
        });

        services.AddSingleton<DeviceRegistry>();
        services.AddSingleton<IDeviceRegistry>(sp => sp.GetRequiredService<DeviceRegistry>());
        services.AddSingleton<DeviceTcpServer>();
        services.AddHostedService<SimulatorHostedService>();

        return services;
    }
}
