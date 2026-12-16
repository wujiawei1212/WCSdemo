using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器依赖注入服务注册扩展。</summary>
public static class SimulatorServiceCollectionExtensions
{
    /// <summary>注册模拟器配置、故障注入器、布局源、设备注册表、TCP 服务、运行态持久化与宿主后台服务。</summary>
    /// <param name="services">DI 服务集合。</param>
    /// <param name="configuration">应用配置根对象（读取 <c>Simulator</c> 配置节）。</param>
    /// <returns>链式调用的原 <see cref="IServiceCollection"/>。</returns>
    public static IServiceCollection AddDeviceSimulator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SimulatorOptions>(configuration.GetSection(SimulatorOptions.SectionName));

        // 全局共享单一故障注入实例，使 FailOnTaskNumber 按全仓任务序号计数
        services.AddSingleton(_ => new FaultInjector());

        services.AddSingleton<ILayoutSource>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SimulatorOptions>>().Value;
            if (string.Equals(options.Layout.Type, "Api", StringComparison.OrdinalIgnoreCase))
            {
                // 轮询拉取布局设置短超时，避免 WebApi 不可达时长期阻塞热重载循环
                var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                return new ApiLayoutSource(httpClient, options.Layout.EndpointUrl, options.Layout.ApiKey);
            }

            if (!string.Equals(options.Layout.Type, "File", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(options.Layout.Type))
            {
                throw new InvalidOperationException($"不支持的布局来源类型：{options.Layout.Type}");
            }

            var env = sp.GetRequiredService<IHostEnvironment>();
            var path = ResolveLayoutFilePath(options.Layout.FilePath, env.ContentRootPath, AppContext.BaseDirectory);
            return new FileLayoutSource(path);
        });

        services.AddSingleton<DeviceRegistry>();
        services.AddSingleton<IDeviceRegistry>(sp => sp.GetRequiredService<DeviceRegistry>());
        services.AddSingleton<DeviceTcpServer>();
        services.AddSingleton<ISimulatorStateStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SimulatorOptions>>().Value;
            if (!options.StatePersistence.Enabled)
                return NullSimulatorStateStore.Instance;

            var env = sp.GetRequiredService<IHostEnvironment>();
            var path = ResolveStateFilePath(options.StatePersistence.FilePath, env.ContentRootPath);
            var logger = sp.GetRequiredService<ILogger<JsonFileSimulatorStateStore>>();
            return new JsonFileSimulatorStateStore(path, logger);
        });
        services.AddHostedService<SimulatorHostedService>();

        return services;
    }

    /// <summary>
    /// 解析布局文件路径：绝对路径原样使用；相对路径优先查内容根，若不存在则回退程序目录（兼容从仓库根运行模拟器）。
    /// </summary>
    public static string ResolveLayoutFilePath(string filePath, string contentRootPath, string baseDirectory)
    {
        if (Path.IsPathRooted(filePath))
            return Path.GetFullPath(filePath);

        var contentPath = Path.GetFullPath(filePath, contentRootPath);
        if (File.Exists(contentPath))
            return contentPath;

        var basePath = Path.GetFullPath(filePath, baseDirectory);
        return File.Exists(basePath) ? basePath : contentPath;
    }

    /// <summary>解析持久化状态文件路径：绝对路径原样使用，相对路径以内容根为基准。</summary>
    public static string ResolveStateFilePath(string filePath, string contentRootPath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("已启用设备状态持久化，但未配置 StatePersistence.FilePath");

        return Path.IsPathRooted(filePath)
            ? Path.GetFullPath(filePath)
            : Path.GetFullPath(filePath, contentRootPath);
    }
}
