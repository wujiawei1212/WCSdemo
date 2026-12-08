using System.Net.Sockets;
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
    private SimulatorLayout? _currentLayout;
    private int[] _currentPorts = Array.Empty<int>();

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
        var layout = await WaitForInitialLayoutAsync(stoppingToken);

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
                foreach (var deviceEvent in device.Tick(tick))
                    Dispatch(deviceEvent);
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

    private bool IsApiLayoutSource() =>
        string.Equals(_options.Layout.Type, "Api", StringComparison.OrdinalIgnoreCase);

    private async Task<SimulatorLayout> WaitForInitialLayoutAsync(CancellationToken stoppingToken)
    {
        if (!IsApiLayoutSource())
        {
            return await _layoutSource.LoadAsync(stoppingToken)
                ?? throw new InvalidOperationException($"未找到布局文件：{_options.Layout.FilePath}");
        }

        var retryDelay = TimeSpan.FromSeconds(Math.Max(1, _options.LayoutPollIntervalSeconds));
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                var layout = await _layoutSource.LoadAsync(stoppingToken);
                if (layout is not null)
                    return layout;

                _logger.LogInformation(
                    "WebApi 尚未发布布局，{DelaySeconds} 秒后重试拉取 ({EndpointUrl})",
                    retryDelay.TotalSeconds, _options.Layout.EndpointUrl);
            }
            catch (Exception ex) when (ex is HttpRequestException
                || (ex is TaskCanceledException && !stoppingToken.IsCancellationRequested))
            {
                _logger.LogWarning(
                    ex,
                    "连接 WebApi 获取初始布局失败，{DelaySeconds} 秒后重试 ({EndpointUrl})",
                    retryDelay.TotalSeconds, _options.Layout.EndpointUrl);
            }

            await Task.Delay(retryDelay, stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _server.StopAsync();
    }

    /// <summary>按事件自身的设备标识路由：提升机移动后上报的穿梭车状态须发往穿梭车端口。</summary>
    private void Dispatch(DeviceEvent deviceEvent)
    {
        var binding = _registry.FindBinding(deviceEvent.DeviceId);
        if (binding is null)
            return;

        var envelope = deviceEvent switch
        {
            TaskCompletedEvent completed => Envelope.Create(
                MessageType.TaskCompleted, completed.DeviceId,
                new TaskCompletedPayload(completed.StepId), completed.StepId),
            TaskFailedEvent failed => Envelope.Create(
                MessageType.TaskFailed, failed.DeviceId,
                new TaskFailedPayload(failed.StepId, failed.ErrorCode, failed.Message), failed.StepId),
            DeviceStatusChangedEvent status => Envelope.Create(
                MessageType.StatusReport, status.Status.DeviceId,
                new StatusReportPayload(status.Status)),
            _ => null,
        };

        if (envelope is not null)
            _server.SendToPort(binding.Port, envelope);
    }

    private async Task TryReloadLayoutAsync(CancellationToken cancellationToken)
    {
        SimulatorLayout? layout;
        try
        {
            layout = await _layoutSource.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or HttpRequestException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning(ex, "读取布局失败，保留当前布局");
            return;
        }

        if (layout is null)
            return;

        var versionChanged = layout.Version != _layoutVersion;
        var simulationChanged = !SimulationEquals(_currentLayout?.Simulation, layout.Simulation);
        if (!versionChanged && !simulationChanged)
            return;

        if (_registry.All.Any(d => d.IsBusy))
        {
            _logger.LogInformation("布局版本 {Version} 待设备空闲后热重载", layout.Version);
            return;
        }

        var previousLayout = _currentLayout;
        var oldPorts = _currentPorts;
        var newPorts = layout.Devices.Select(d => d.Port).Distinct().OrderBy(p => p).ToArray();

        if (oldPorts.SequenceEqual(newPorts))
        {
            ApplyLayout(layout);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
            return;
        }

        _logger.LogInformation("端口集合变化，重启监听器");
        await _server.StopAsync();
        ApplyLayout(layout);

        try
        {
            await _server.StartAsync(newPorts);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            _logger.LogError(ex, "新端口 {Ports} 启动失败，回滚到版本 {Version}",
                string.Join(", ", newPorts), previousLayout?.Version);

            if (previousLayout is null)
                throw;

            ApplyLayout(previousLayout);
            try
            {
                await _server.StartAsync(oldPorts);
            }
            catch (Exception rollbackEx) when (rollbackEx is SocketException or IOException)
            {
                _logger.LogCritical(rollbackEx, "回滚监听端口失败，模拟器当前无可用端口");
            }
        }
    }

    private void ApplyLayout(SimulatorLayout layout)
    {
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        _faultInjector.Update(normalized.Simulation.FaultInjection);
        _registry.Replace(DeviceFactory.Create(normalized, _faultInjector));
        _layoutVersion = normalized.Version;
        _currentLayout = normalized;
        _currentPorts = _registry.Ports.OrderBy(p => p).ToArray();
    }

    internal static bool SimulationEquals(SimulationParameters? a, SimulationParameters? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;

        return a.TravelSecondsPerCell == b.TravelSecondsPerCell
            && a.ForkSecondsPerOperation == b.ForkSecondsPerOperation
            && a.ConveyorSecondsPerSegment == b.ConveyorSecondsPerSegment
            && a.LiftSecondsPerLayer == b.LiftSecondsPerLayer
            && a.BatteryDrainPerCell == b.BatteryDrainPerCell
            && a.ForkBatteryDrain == b.ForkBatteryDrain
            && a.StandbyBatteryDrainPerMinute == b.StandbyBatteryDrainPerMinute
            && a.ChargeRatePerSecond == b.ChargeRatePerSecond
            && a.TargetChargeLevel == b.TargetChargeLevel
            && a.StatusReportIntervalSeconds == b.StatusReportIntervalSeconds
            && FaultInjectionEquals(a.FaultInjection, b.FaultInjection);
    }

    private static bool FaultInjectionEquals(FaultInjectionOptions? a, FaultInjectionOptions? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;

        return a.RandomFailureRate == b.RandomFailureRate
            && a.FailOnTaskNumber == b.FailOnTaskNumber;
    }
}
