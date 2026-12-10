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
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator;

/// <summary>
/// 模拟器主循环：推进设备仿真、发送周期心跳、轮询布局并热重载（含仿真参数）。
/// </summary>
public sealed class SimulatorHostedService : BackgroundService
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    private readonly SimulatorOptions _options;
    private readonly ILayoutSource _layoutSource;
    private readonly DeviceRegistry _registry;
    private readonly DeviceTcpServer _server;
    private readonly FaultInjector _faultInjector;
    private readonly ISimulatorStateStore _stateStore;
    private readonly ILogger<SimulatorHostedService> _logger;
    private readonly object _persistGate = new();
    private int _layoutVersion;
    private string _layoutFingerprint = string.Empty;
    private SimulatorLayout? _currentLayout;
    private int[] _currentPorts = Array.Empty<int>();
    private DeviceRuntimeSnapshot[]? _lastSavedDevices;

    public SimulatorHostedService(
        IOptions<SimulatorOptions> options,
        ILayoutSource layoutSource,
        DeviceRegistry registry,
        DeviceTcpServer server,
        FaultInjector faultInjector,
        ILogger<SimulatorHostedService> logger,
        ISimulatorStateStore? stateStore = null)
    {
        _options = options.Value;
        _layoutSource = layoutSource;
        _registry = registry;
        _server = server;
        _faultInjector = faultInjector;
        _logger = logger;
        _stateStore = stateStore ?? NullSimulatorStateStore.Instance;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var layout = await WaitForInitialLayoutAsync(stoppingToken);
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        var restoredDevices = TryLoadMatchingPersistedDevices(normalized);

        ApplyLayout(normalized, restoredDevices);
        await _server.StartAsync(_registry.Ports.ToList());

        if (_stateStore.IsEnabled)
        {
            if (restoredDevices is not null)
            {
                // 若恢复过程中存在 Busy->Idle 规范化或异常降级，立即回写清洗后的快照；否则跳过冗余写盘
                _lastSavedDevices = restoredDevices
                    .OrderBy(d => d.DeviceId, StringComparer.Ordinal)
                    .ToArray();
                TryPersistCurrentState(force: false);
            }
            else
            {
                TryPersistCurrentState(force: true);
            }
        }

        _logger.LogInformation(
            "模拟器已启动：{DeviceCount} 台设备，监听端口 {Ports}（状态持久化：{PersistenceState}）",
            _registry.All.Count,
            string.Join(", ", _server.BoundPorts),
            _stateStore.IsEnabled ? (restoredDevices is not null ? "已恢复历史状态" : "已启用/全新初始化") : "未启用");

        var tick = TimeSpan.FromMilliseconds(_options.TickIntervalMilliseconds);
        var heartbeatEvery = TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds);
        var pollEvery = TimeSpan.FromSeconds(_options.LayoutPollIntervalSeconds);
        var saveEvery = TimeSpan.FromSeconds(Math.Max(1, _options.StatePersistence.SaveIntervalSeconds));
        var sinceHeartbeat = TimeSpan.Zero;
        var sincePoll = TimeSpan.Zero;
        var sinceSave = TimeSpan.Zero;

        using var timer = new PeriodicTimer(tick);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var device in _registry.All)
            {
                foreach (var deviceEvent in device.Tick(tick))
                    Dispatch(deviceEvent);
            }

            if (_stateStore.IsEnabled)
            {
                sinceSave += tick;
                var allowPeriodic = sinceSave >= saveEvery;
                if (TryPersistIfChanged(allowContinuousBatteryOnly: allowPeriodic) || allowPeriodic)
                    sinceSave = TimeSpan.Zero;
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
        TryPersistCurrentState(force: false);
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
        var previousDevices = CaptureSortedSnapshots();
        var devicesToPreserve = versionChanged ? null : previousDevices;
        var oldPorts = _currentPorts;
        var newPorts = layout.Devices.Select(d => d.Port).Distinct().OrderBy(p => p).ToArray();

        if (oldPorts.SequenceEqual(newPorts))
        {
            ApplyLayout(layout, devicesToPreserve);
            TryPersistCurrentState(force: versionChanged);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
            return;
        }

        _logger.LogInformation("端口集合变化，重启监听器");
        await _server.StopAsync();
        ApplyLayout(layout, devicesToPreserve);

        try
        {
            await _server.StartAsync(newPorts);
            TryPersistCurrentState(force: versionChanged);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            _logger.LogError(ex, "新端口 {Ports} 启动失败，回滚到版本 {Version}",
                string.Join(", ", newPorts), previousLayout?.Version);

            if (previousLayout is null)
                throw;

            ApplyLayout(previousLayout, previousDevices);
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

    private void ApplyLayout(SimulatorLayout layout, IReadOnlyList<DeviceRuntimeSnapshot>? restoredDevices = null)
    {
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        _faultInjector.Update(normalized.Simulation.FaultInjection);
        _registry.Replace(DeviceFactory.Create(normalized, _faultInjector, restoredDevices, _logger));
        _layoutVersion = normalized.Version;
        _currentLayout = normalized;
        _layoutFingerprint = LayoutFingerprintCalculator.Compute(normalized);
        _currentPorts = _registry.Ports.OrderBy(p => p).ToArray();
    }

    private IReadOnlyList<DeviceRuntimeSnapshot>? TryLoadMatchingPersistedDevices(SimulatorLayout normalizedLayout)
    {
        if (!_stateStore.IsEnabled)
            return null;

        var persisted = _stateStore.Load();
        if (persisted is null)
            return null;

        if (persisted.SchemaVersion != SimulatorStateSnapshot.CurrentSchemaVersion)
        {
            _logger.LogWarning(
                "忽略不兼容的设备状态快照 Schema 版本 {SchemaVersion}（当前支持 {Expected}）",
                persisted.SchemaVersion, SimulatorStateSnapshot.CurrentSchemaVersion);
            return null;
        }

        if (persisted.LayoutVersion != normalizedLayout.Version)
        {
            _logger.LogInformation(
                "持久化快照布局版本 v{SavedVersion} 与当前布局 v{CurrentVersion} 不一致，按新布局默认初始化",
                persisted.LayoutVersion, normalizedLayout.Version);
            return null;
        }

        var expectedFingerprint = LayoutFingerprintCalculator.Compute(normalizedLayout);
        if (!string.Equals(persisted.LayoutFingerprint, expectedFingerprint, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "持久化快照布局拓扑指纹与当前布局不匹配（版本 v{Version}），已忽略过期快照并按布局默认初始化",
                normalizedLayout.Version);
            return null;
        }

        var validDevices = persisted.Devices?.Where(d => d is not null).ToArray();
        if (validDevices is not { Length: > 0 })
        {
            _logger.LogWarning(
                "持久化快照设备列表为空（版本 v{Version}），已忽略并按布局默认初始化",
                normalizedLayout.Version);
            return null;
        }

        return validDevices;
    }

    private DeviceRuntimeSnapshot[] CaptureSortedSnapshots() =>
        _registry.All
            .Select(d => d.CaptureRuntimeState())
            .OrderBy(d => d.DeviceId, StringComparer.Ordinal)
            .ToArray();

    private bool TryPersistIfChanged(bool allowContinuousBatteryOnly)
    {
        if (!_stateStore.IsEnabled || _currentLayout is null)
            return false;

        var current = CaptureSortedSnapshots();
        lock (_persistGate)
        {
            var shouldSave = _lastSavedDevices is null
                || HasDiscreteStateChange(_lastSavedDevices, current)
                || (allowContinuousBatteryOnly && !_lastSavedDevices.SequenceEqual(current));

            if (!shouldSave)
                return false;

            return SaveSnapshotsLocked(current);
        }
    }

    private void TryPersistCurrentState(bool force)
    {
        if (!_stateStore.IsEnabled || _currentLayout is null)
            return;

        var current = CaptureSortedSnapshots();
        lock (_persistGate)
        {
            if (!force && _lastSavedDevices is not null && _lastSavedDevices.SequenceEqual(current))
                return;

            SaveSnapshotsLocked(current);
        }
    }

    private bool SaveSnapshotsLocked(DeviceRuntimeSnapshot[] current)
    {
        try
        {
            var snapshot = new SimulatorStateSnapshot(
                SimulatorStateSnapshot.CurrentSchemaVersion,
                _layoutVersion,
                _layoutFingerprint,
                DateTimeOffset.UtcNow.ToOffset(BeijingOffset),
                current);
            _stateStore.Save(snapshot);
            _lastSavedDevices = current;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "保存设备运行态快照失败，将在下次周期重试");
            return false;
        }
    }

    internal static bool HasDiscreteStateChange(
        IReadOnlyList<DeviceRuntimeSnapshot> previous,
        IReadOnlyList<DeviceRuntimeSnapshot> current)
    {
        if (previous.Count != current.Count)
            return true;

        for (var i = 0; i < previous.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (!string.Equals(a.DeviceId, b.DeviceId, StringComparison.Ordinal)
                || a.DeviceType != b.DeviceType
                || a.State != b.State
                || a.Position != b.Position
                || a.ChargingState != b.ChargingState
                || a.IsLoaded != b.IsLoaded
                || a.InHoist != b.InHoist
                || !string.Equals(a.HoistId, b.HoistId, StringComparison.Ordinal)
                || a.ChargingSuppressedAtStation != b.ChargingSuppressedAtStation
                || a.HasCargo != b.HasCargo)
            {
                return true;
            }
        }

        return false;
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
