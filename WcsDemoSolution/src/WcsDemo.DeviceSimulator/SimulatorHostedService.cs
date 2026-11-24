using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;

namespace WcsDemo.DeviceSimulator;

/// <summary>
/// 模拟器主循环：推进设备仿真、发送周期心跳、轮询布局并热重载（含仿真参数）。
/// </summary>
public sealed class SimulatorHostedService : BackgroundService
{
    private readonly SimulatorOptions _options;
    private readonly ILayoutSource _layoutSource;
    private readonly DeviceRegistry _registry;
    private readonly DeviceTcpServer _server;
    private readonly FaultInjector _faultInjector;
    private readonly ILogger<SimulatorHostedService> _logger;
    private int _layoutVersion;

    public SimulatorHostedService(
        IOptions<SimulatorOptions> options,
        ILayoutSource layoutSource,
        DeviceRegistry registry,
        DeviceTcpServer server,
        FaultInjector faultInjector,
        ILogger<SimulatorHostedService> logger)
    {
        _options = options.Value;
        _layoutSource = layoutSource;
        _registry = registry;
        _server = server;
        _faultInjector = faultInjector;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var layout = await _layoutSource.LoadAsync(stoppingToken)
            ?? throw new InvalidOperationException($"未找到布局文件：{_options.Layout.FilePath}");

        ApplyLayout(layout);
        await _server.StartAsync(_registry.Ports.ToList());
        _logger.LogInformation(
            "模拟器已启动：{DeviceCount} 台设备，监听端口 {Ports}",
            _registry.All.Count, string.Join(", ", _server.BoundPorts));

        var tick = TimeSpan.FromMilliseconds(_options.TickIntervalMilliseconds);
        var heartbeatEvery = TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds);
        var pollEvery = TimeSpan.FromSeconds(_options.LayoutPollIntervalSeconds);
        var sinceHeartbeat = TimeSpan.Zero;
        var sincePoll = TimeSpan.Zero;

        using var timer = new PeriodicTimer(tick);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var device in _registry.All)
            {
                var events = device.Tick(tick);
                if (events.Count > 0)
                    Dispatch(device.DeviceId, events);
            }

            sinceHeartbeat += tick;
            if (sinceHeartbeat >= heartbeatEvery)
            {
                _server.BroadcastHeartbeat();
                sinceHeartbeat = TimeSpan.Zero;
            }

            sincePoll += tick;
            if (sincePoll >= pollEvery)
            {
                sincePoll = TimeSpan.Zero;
                await TryReloadLayoutAsync(stoppingToken);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _server.StopAsync();
    }

    private void Dispatch(string deviceId, IReadOnlyList<DeviceEvent> events)
    {
        var binding = _registry.FindBinding(deviceId);
        if (binding is null)
            return;

        foreach (var deviceEvent in events)
        {
            var envelope = deviceEvent switch
            {
                TaskCompletedEvent completed => Envelope.Create(
                    MessageType.TaskCompleted, deviceId,
                    new TaskCompletedPayload(completed.StepId), completed.StepId),
                TaskFailedEvent failed => Envelope.Create(
                    MessageType.TaskFailed, deviceId,
                    new TaskFailedPayload(failed.StepId, failed.ErrorCode, failed.Message), failed.StepId),
                DeviceStatusChangedEvent status => Envelope.Create(
                    MessageType.StatusReport, deviceId,
                    new StatusReportPayload(status.Status)),
                _ => null,
            };

            if (envelope is not null)
                _server.SendToPort(binding.Port, envelope);
        }
    }

    private async Task TryReloadLayoutAsync(CancellationToken cancellationToken)
    {
        SimulatorLayout? layout;
        try
        {
            layout = await _layoutSource.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            _logger.LogWarning(ex, "读取布局失败，保留当前布局");
            return;
        }

        if (layout is null || layout.Version == _layoutVersion)
            return;

        if (_registry.All.Any(d => d.IsBusy))
        {
            _logger.LogInformation("布局版本 {Version} 待设备空闲后热重载", layout.Version);
            return;
        }

        var oldPorts = _registry.Ports.OrderBy(p => p).ToArray();
        ApplyLayout(layout);
        var newPorts = _registry.Ports.OrderBy(p => p).ToArray();

        if (!oldPorts.SequenceEqual(newPorts))
        {
            _logger.LogInformation("端口集合变化，重启监听器");
            await _server.StopAsync();
            await _server.StartAsync(newPorts);
        }

        _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
    }

    private void ApplyLayout(SimulatorLayout layout)
    {
        _faultInjector.Update(layout.Simulation.FaultInjection);
        _registry.Replace(DeviceFactory.Create(layout, _faultInjector));
        _layoutVersion = layout.Version;
    }
}
