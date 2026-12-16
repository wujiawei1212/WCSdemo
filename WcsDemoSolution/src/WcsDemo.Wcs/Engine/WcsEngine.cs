using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>
/// WCS 单调度循环引擎：串行消费设备通道事件、推进分段空间预约、
/// 处理超时改道与步骤超时、低电量充电与充满离桩、出库离输送线、空闲让道、布局热重载与重启恢复。
/// </summary>
/// <remarks>
/// 除标注为跨线程安全的 <see cref="ConcurrentQueue{T}"/>、<c>Volatile</c> 字段与 <see cref="_snapshotFlushGate"/> 外，
/// 所有内部集合（<see cref="_activeTasks"/>、<see cref="_shuttleIdleSince"/> 等）及预约表、状态仓库的写操作
/// 均严格在 <see cref="ExecuteAsync"/> 单调度循环线程内串行执行，无需额外业务锁。
/// </remarks>
public sealed class WcsEngine : BackgroundService, IWcsEngineControl
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDeviceClientManager _clientManager;
    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;
    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;
    private readonly TransferTaskOrchestrator _orchestrator;
    private readonly BatteryChargeScheduler _batteryScheduler;
    private readonly IWcsMonitorNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly WcsOptions _options;
    private readonly ILogger<WcsEngine> _logger;

    /// <summary>人工确认出库搬离的跨线程请求载体，由单调度循环消费并回填 <see cref="Completion"/>。</summary>
    private sealed record ConfirmPickupRequest(
        long TaskId,
        string? OperatorName,
        TaskCompletionSource<bool> Completion);

    /// <summary>人工复位设备的跨线程请求载体，由单调度循环消费并回填 <see cref="Completion"/>。</summary>
    private sealed record ResetDeviceRequest(
        string DeviceId,
        TaskCompletionSource<bool> Completion);

    /// <summary>人工覆盖输送线运行/载货状态的跨线程请求载体，由单调度循环消费并回填 <see cref="Completion"/>。</summary>
    private sealed record UpdateConveyorStateRequest(
        string DeviceId,
        DeviceRunState State,
        bool IsLoaded,
        TaskCompletionSource<bool> Completion);

    /// <summary>移动等待超时处理结果，决定本拍是否继续推进新路径或已切换提升机。</summary>
    private enum MoveTimeoutOutcome
    {
        /// <summary>未到超时阈值或本次未恢复/改道（含原地续等与达上限失败）。</summary>
        NotHandled,
        /// <summary>原路径快检通过或改道成功，已刷新移动会话等待下一拍推进。</summary>
        ResumedOrRerouted,
        /// <summary>接近提升机无路可绕时已原子改选并切换至备用空闲提升机。</summary>
        HoistSwitched,
    }

    // 自动辅助任务优先级与让道保护参数：让道优先级高于离输送线，且单任务每轮等待周期限制让道触发上限与探测冷却，防止死循环刷单
    private const int LeaveConveyorTaskPriority = 65;
    private const int YieldTaskPriority = 100;
    private const int MaxYieldTriggersPerTask = 3;
    private static readonly TimeSpan YieldProbeCooldown = TimeSpan.FromSeconds(1);

    // 以下集合与状态标记仅归属 ExecuteAsync 单调度循环线程串行读写，外部线程禁止直接访问
    private readonly Dictionary<long, TaskExecutionContext> _activeTasks = new();
    private readonly Dictionary<string, DateTimeOffset> _shuttleIdleSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifiedLowBatteryTasks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notifiedStandbyUnavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string DeviceId, TransferTaskType Type)> _suppressedAutoBatteryTasks = new();
    private readonly HashSet<string> _pendingLeaveConveyorShuttles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notifiedConveyorStandbyUnavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _suppressedAutoLeaveConveyorShuttles = new(StringComparer.OrdinalIgnoreCase);

    // 以下队列与信号量用于 API/停机线程向单调度循环投递人工指令或协调停机末次快照落库
    private readonly ConcurrentQueue<ConfirmPickupRequest> _confirmPickupQueue = new();
    private readonly ConcurrentQueue<ResetDeviceRequest> _resetDeviceQueue = new();
    private readonly ConcurrentQueue<UpdateConveyorStateRequest> _conveyorStateQueue = new();
    private readonly SemaphoreSlim _snapshotFlushGate = new(1, 1);

    // 跨线程读写的布局快照与运行期标志（_topology / _initialized / _engineRunning / _activeTaskCount / _reloadRequested 通过 volatile 或 Volatile 同步）
    private volatile WcsGridTopology? _topology;
    private bool _initialized;
    private bool _engineRunning;
    private int _activeTaskCount;
    private bool _recoveryPending;
    private bool _waitingPickupLocksRestored;
    private bool _reloadRequested;
    private bool _finalFlushDone;
    private DateTimeOffset _lastLayoutCheckAt;
    private DateTimeOffset _topologyLoadedAt;
    private DateTimeOffset _lastSnapshotFlushAt;
    private DateTimeOffset _lastBatteryWarnAt;

    /// <summary>初始化 WCS 单循环调度引擎实例。</summary>
    public WcsEngine(
        IServiceScopeFactory scopeFactory,
        IDeviceClientManager clientManager,
        DeviceStateStore stateStore,
        SpaceReservationManager reservations,
        RoutePlanner routePlanner,
        HoistScheduler hoistScheduler,
        TransferTaskOrchestrator orchestrator,
        BatteryChargeScheduler batteryScheduler,
        IWcsMonitorNotifier notifier,
        TimeProvider timeProvider,
        IOptions<WcsOptions> options,
        ILogger<WcsEngine> logger)
    {
        _scopeFactory = scopeFactory;
        _clientManager = clientManager;
        _stateStore = stateStore;
        _reservations = reservations;
        _routePlanner = routePlanner;
        _hoistScheduler = hoistScheduler;
        _orchestrator = orchestrator;
        _batteryScheduler = batteryScheduler;
        _notifier = notifier;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>向引擎事件通道投递即时唤醒事件，促使调度循环提前醒来。</summary>
    public void NotifyWakeup(string reason) => _clientManager.PostWakeup(reason);

    /// <summary>标记待重载布局并唤醒调度循环在单线程内执行热重载。</summary>
    public Task RequestLayoutReloadAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _reloadRequested, true);
        _clientManager.PostWakeup("LayoutReload");
        return Task.CompletedTask;
    }

    /// <summary>将出库人工确认搬离请求投递至单调度循环串行执行并等待结果。</summary>
    public async Task<bool> ConfirmConveyorPickupAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || !Volatile.Read(ref _engineRunning))
            return false;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _confirmPickupQueue.Enqueue(new ConfirmPickupRequest(taskId, operatorName, tcs));
        Interlocked.MemoryBarrier();

        // 二次校验防止停机竞态：若 Enqueue 发生在 ExecuteAsync finally 置位并排空之后，立即排空避免调用方永久阻塞
        if (!Volatile.Read(ref _engineRunning))
        {
            DrainPendingManualRequests();
            return await tcs.Task;
        }

        _clientManager.PostWakeup($"ConfirmPickup:{taskId}");
        return await tcs.Task.WaitAsync(cancellationToken);
    }

    /// <summary>将设备人工复位请求投递至单调度循环串行执行并等待结果。</summary>
    public async Task<bool> ResetDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || !Volatile.Read(ref _engineRunning))
            return false;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resetDeviceQueue.Enqueue(new ResetDeviceRequest(deviceId, tcs));
        Interlocked.MemoryBarrier();

        if (!Volatile.Read(ref _engineRunning))
        {
            DrainPendingManualRequests();
            return await tcs.Task;
        }

        _clientManager.PostWakeup($"ResetDevice:{deviceId}");
        return await tcs.Task.WaitAsync(cancellationToken);
    }

    /// <summary>将输送线状态人工覆盖请求投递至单调度循环串行执行并等待结果。</summary>
    public async Task<bool> UpdateConveyorStateAsync(
        string deviceId,
        DeviceRunState state,
        bool isLoaded,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || !Volatile.Read(ref _engineRunning))
            return false;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _conveyorStateQueue.Enqueue(new UpdateConveyorStateRequest(deviceId, state, isLoaded, tcs));
        Interlocked.MemoryBarrier();

        if (!Volatile.Read(ref _engineRunning))
        {
            DrainPendingManualRequests();
            return await tcs.Task;
        }

        _clientManager.PostWakeup($"UpdateConveyorState:{deviceId}");
        return await tcs.Task.WaitAsync(cancellationToken);
    }

    /// <summary>采集当前引擎初始化、连接数、活跃任务数与空间预约数等运行时健康快照。</summary>
    public WcsHealthSnapshot GetHealthSnapshot()
    {
        var topology = _topology;
        return new WcsHealthSnapshot(
            _options.Enabled,
            Volatile.Read(ref _initialized),
            _clientManager.GetConnectedCount(),
            topology?.GetDevices().Count ?? 0,
            Volatile.Read(ref _activeTaskCount),
            _reservations.GetSnapshot().Count,
            topology?.LayoutVersionId,
            topology?.LayoutVersionNumber);
    }

    /// <summary>WCS 引擎主后台循环：串行执行事件消费、人工指令处理、布局热重载与单拍调度，并在退出时排空待处理人工请求。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("WCS 调度引擎已通过配置禁用 (Wcs:Enabled = false)");
            return;
        }

        _logger.LogInformation("WCS 调度引擎启动");
        Volatile.Write(ref _engineRunning, true);
        try
        {
            await TryLoadOrReloadTopologyAsync(force: true, stoppingToken);

            var interval = TimeSpan.FromMilliseconds(Math.Max(20, _options.ScheduleIntervalMs));
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await DrainEventsAsync(stoppingToken);
                    await ProcessManualCommandsAsync(stoppingToken);

                    if (Volatile.Read(ref _reloadRequested))
                    {
                        Volatile.Write(ref _reloadRequested, false);
                        await TryLoadOrReloadTopologyAsync(force: true, stoppingToken);
                    }

                    await TickAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "WCS 调度循环出现未预期异常");
                }

                try
                {
                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    var delayTask = Task.Delay(interval, _timeProvider, delayCts.Token);
                    if (!_clientManager.Events.Completion.IsCompleted)
                    {
                        var waitReadTask = _clientManager.Events.WaitToReadAsync(delayCts.Token).AsTask();
                        await Task.WhenAny(waitReadTask, delayTask);
                    }
                    else
                    {
                        await delayTask;
                    }
                    delayCts.Cancel();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            Volatile.Write(ref _engineRunning, false);
            Interlocked.MemoryBarrier();
            _shuttleIdleSince.Clear();
            DrainPendingManualRequests();
        }
    }

    /// <summary>停止引擎后台循环后，在 <see cref="_snapshotFlushGate"/> 保护下执行一次全量设备快照落库。</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        await _snapshotFlushGate.WaitAsync(cancellationToken);
        try
        {
            if (_finalFlushDone)
                return;

            await FlushDirtySnapshotsCoreAsync(forceAll: true, cancellationToken);
            _finalFlushDone = true;
        }
        finally
        {
            _snapshotFlushGate.Release();
        }
    }

    /// <summary>排空设备事件通道中的所有待处理消息并按类型顺序分发处理。</summary>
    private async Task DrainEventsAsync(CancellationToken ct)
    {
        while (_clientManager.Events.TryRead(out var ev))
        {
            switch (ev)
            {
                case DeviceConnectedEvent connected:
                {
                    var existing = _stateStore.TryGet(connected.DeviceId);
                    if (existing is not { IsConnected: true, HasReported: true })
                        _stateStore.MarkConnected(connected.DeviceId);
                    break;
                }

                case DeviceDisconnectedEvent disconnected:
                    await HandleDeviceDisconnectedAsync(disconnected, ct);
                    break;

                case DeviceStatusReportedEvent reported:
                    await HandleStatusReportedAsync(reported, ct);
                    break;

                case DeviceTaskAcceptedEvent accepted:
                    await HandleTaskAcceptedAsync(accepted, ct);
                    break;

                case DeviceTaskCompletedEvent completed:
                    await HandleTaskCompletedAsync(completed, ct);
                    break;

                case DeviceTaskFailedEvent failed:
                    await HandleTaskFailedAsync(failed, ct);
                    break;

                case EngineWakeupEvent:
                    break;
            }
        }
    }

    /// <summary>执行单拍调度周期：检查恢复、步骤超时、活跃任务推进、排队派单、电池与离输送线策略评估及脏快照落库。</summary>
    private async Task TickAsync(CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (_topology is null)
        {
            if (now - _lastLayoutCheckAt >= TimeSpan.FromSeconds(2))
                await TryLoadOrReloadTopologyAsync(force: false, ct);
            return;
        }

        await RecoverExecutingTasksIfReadyAsync(ct);
        await CheckInFlightTimeoutsAsync(now, ct);
        await AdvanceActiveTasksAsync(now, ct);
        await DispatchQueuedTasksAsync(now, ct);
        await EvaluateBatteryPoliciesAsync(ct);
        await EvaluateConveyorLeaveAsync(ct);
        await FlushDirtySnapshotsAsync(forceAll: false, ct);
    }

    /// <summary>加载或热重载当前激活仓库布局，重置运行时状态、恢复 <c>WaitingPickup</c> 输送线锁并同步设备 TCP 连接。</summary>
    private async Task TryLoadOrReloadTopologyAsync(bool force, CancellationToken ct)
    {
        _lastLayoutCheckAt = _timeProvider.GetUtcNow();
        using var scope = _scopeFactory.CreateScope();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return;

        var version = await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (version is null)
            return;

        var currentTopology = _topology;
        if (!force && currentTopology is not null && currentTopology.LayoutVersionId == version.Id)
            return;

        var cells = await layouts.ListGridCellsAsync(version.Id, ct);
        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        var stations = await layouts.ListChargingStationsAsync(version.Id, ct);
        var buffers = await layouts.ListBufferPositionsAsync(version.Id, ct);

        var nextTopology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        _topology = nextTopology;
        _stateStore.ResetForLayout(nextTopology);
        _reservations.ClearAll();
        _activeTasks.Clear();
        Volatile.Write(ref _activeTaskCount, 0);
        _notifiedLowBatteryTasks.Clear();
        _notifiedStandbyUnavailable.Clear();
        _suppressedAutoBatteryTasks.Clear();
        _pendingLeaveConveyorShuttles.Clear();
        _notifiedConveyorStandbyUnavailable.Clear();
        _suppressedAutoLeaveConveyorShuttles.Clear();
        _shuttleIdleSince.Clear();
        _topologyLoadedAt = _timeProvider.GetUtcNow();
        _recoveryPending = true;
        _waitingPickupLocksRestored = false;
        await RestoreWaitingPickupConveyorLocksAsync(scope.ServiceProvider, ct);
        _waitingPickupLocksRestored = true;
        Volatile.Write(ref _initialized, true);

        var endpoints = nextTopology.GetDevices()
            .Select(d => new DeviceEndpoint(d.DeviceId, d.Kind, d.Port))
            .ToArray();
        await _clientManager.SyncDevicesAsync(endpoints, ct);
        _logger.LogInformation("WCS 已加载布局版本 v{Version}，同步 {DeviceCount} 台设备连接",
            version.VersionNumber, endpoints.Length);
    }

    /// <summary>处理设备断线事件：清理辅助状态与预约，保留轿厢内穿梭车的轿厢物理锁，并将受影响在途步骤判失败。</summary>
    private async Task HandleDeviceDisconnectedAsync(DeviceDisconnectedEvent ev, CancellationToken ct)
    {
        var snapshot = _stateStore.MarkDisconnected(ev.DeviceId);
        _shuttleIdleSince.Remove(ev.DeviceId);
        _pendingLeaveConveyorShuttles.Remove(ev.DeviceId);
        _notifiedConveyorStandbyUnavailable.Remove(ev.DeviceId);
        _suppressedAutoLeaveConveyorShuttles.Remove(ev.DeviceId);
        _reservations.ReleaseAllForDevice(ev.DeviceId);
        // 穿梭车断线时若仍在提升机轿厢内，必须补回轿厢独占锁防止提升机被其他穿梭车误占用
        if (snapshot is { Kind: DeviceKind.Shuttle, InHoist: true } && !string.IsNullOrWhiteSpace(snapshot.HoistId))
        {
            var activeTaskId = _activeTasks.Values
                .FirstOrDefault(c => string.Equals(c.AssignedShuttleId, snapshot.DeviceId, StringComparison.OrdinalIgnoreCase))
                ?.TaskId;
            _reservations.ReserveHoistCabin(snapshot.DeviceId, snapshot.HoistId, activeTaskId);
        }

        if (snapshot is not null)
        {
            await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(snapshot), ct);
        }

        // 若有在途步骤归属该设备，则立即判步骤失败并释放在途上下文
        var affected = _activeTasks.Values
            .Where(ctx => ctx.HasInFlightForDevice(ev.DeviceId))
            .ToList();
        foreach (var ctx in affected)
        {
            await FailStepAndTaskAsync(ctx, "DEVICE_OFFLINE", $"设备 {ev.DeviceId} 离线：{ev.Reason}", ct);
        }
    }

    /// <summary>处理设备上行状态上报：更新内存快照，同步空闲计时/离输送线资格与物理占位/轿厢/充电桩预约，并推送监控变更。</summary>
    private async Task HandleStatusReportedAsync(DeviceStatusReportedEvent ev, CancellationToken ct)
    {
        var runtime = _stateStore.ApplyStatusReport(ev.Status);
        var topology = _topology;

        if (runtime.Kind == DeviceKind.Shuttle)
        {
            var isAtChargingStation = runtime.Position is GridCoord stationCheckCoord
                && topology?.IsChargingStation(stationCheckCoord) == true;
            if (runtime.State != DeviceRunState.Idle
                || runtime.InHoist
                || runtime.IsLoaded
                || isAtChargingStation)
            {
                _shuttleIdleSince.Remove(runtime.DeviceId);
            }

            var isAtConveyor = runtime.Position is GridCoord conveyorCheckCoord
                && topology?.TryGetConveyorAt(conveyorCheckCoord) is not null;
            if (runtime.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy or DeviceRunState.Charging
                || runtime.InHoist
                || runtime.IsLoaded
                || !isAtConveyor)
            {
                _pendingLeaveConveyorShuttles.Remove(runtime.DeviceId);
                _notifiedConveyorStandbyUnavailable.Remove(runtime.DeviceId);
                _suppressedAutoLeaveConveyorShuttles.Remove(runtime.DeviceId);
            }

            var activeCtx = _activeTasks.Values.FirstOrDefault(c =>
                string.Equals(c.AssignedShuttleId, runtime.DeviceId, StringComparison.OrdinalIgnoreCase));

            if (runtime.State is DeviceRunState.Fault or DeviceRunState.Offline)
            {
                _reservations.ReleaseAllForDevice(runtime.DeviceId);
                if (runtime.InHoist && !string.IsNullOrWhiteSpace(runtime.HoistId))
                    _reservations.ReserveHoistCabin(runtime.DeviceId, runtime.HoistId, activeCtx?.TaskId);
            }
            else if (runtime.Position is GridCoord coord)
            {
                if (!runtime.InHoist)
                {
                    _reservations.RegisterPhysicalCell(runtime.DeviceId, coord);
                    var holdingCabinForTransfer = activeCtx?.CurrentStage is HoistTransferStage
                        && activeCtx.HoistSubState is HoistTransferSubState.ApproachingAndCallingLift
                            or HoistTransferSubState.EnteringHoist
                            or HoistTransferSubState.WaitingLiftAcquire
                            or HoistTransferSubState.MovingLift
                            or HoistTransferSubState.ExitingHoist;
                    if (!holdingCabinForTransfer && activeCtx?.CurrentStage is not ShuttleExitHoistStage)
                        _reservations.ReleaseHoistCabinsForShuttle(runtime.DeviceId);

                    var onNonChargeTask = _activeTasks.Values.Any(c =>
                        c.TaskType is not (TransferTaskType.Charge or TransferTaskType.IdleCharge)
                        && string.Equals(c.AssignedShuttleId, runtime.DeviceId, StringComparison.OrdinalIgnoreCase));
                    var atStation = topology?.IsChargingStation(coord) == true;
                    var isChargingOrFullOnStation = !onNonChargeTask
                        && atStation
                        && (runtime.State == DeviceRunState.Charging
                            || runtime.ChargingState is DeviceChargingState.Charging or DeviceChargingState.FullyCharged);

                    // 仅当穿梭车未执行非充电业务任务且正在充电站充电/已充满时保留充电站锁，其余情况释放旧桩锁
                    if (isChargingOrFullOnStation)
                    {
                        _reservations.TryAcquireChargingStation(runtime.DeviceId, null, coord, out _);
                    }

                    _reservations.ReleaseChargingStationsExcept(
                        runtime.DeviceId,
                        keepCoord: isChargingOrFullOnStation ? coord : null);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(runtime.HoistId))
                        _reservations.ReserveHoistCabin(runtime.DeviceId, runtime.HoistId, activeCtx?.TaskId);

                    // 若正在执行跨层/出轿厢，避免误清目标层外侧出梯格的前瞻 Window 预约
                    var keepHoistWindow = activeCtx?.CurrentStage is HoistTransferStage
                        && activeCtx.HoistSubState is HoistTransferSubState.ApproachingAndCallingLift
                            or HoistTransferSubState.EnteringHoist
                            or HoistTransferSubState.WaitingLiftAcquire
                            or HoistTransferSubState.MovingLift
                            or HoistTransferSubState.ExitingHoist;
                    var keepExitWindow = activeCtx?.CurrentStage is ShuttleExitHoistStage
                        && activeCtx.HasAnyInFlight;
                    if (!keepHoistWindow && !keepExitWindow)
                        _reservations.ReleasePhysicalCell(runtime.DeviceId);
                }
            }
            else if (runtime.InHoist && !string.IsNullOrWhiteSpace(runtime.HoistId))
            {
                _reservations.ReserveHoistCabin(runtime.DeviceId, runtime.HoistId, activeCtx?.TaskId);
            }
        }

        await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(runtime), ct);
    }

    /// <summary>处理设备接收指令回执：将对应步骤置为运行中并通知前端。</summary>
    private async Task HandleTaskAcceptedAsync(DeviceTaskAcceptedEvent ev, CancellationToken ct)
    {
        TaskExecutionContext? ctx = null;
        InFlightStep? inFlight = null;
        foreach (var candidate in _activeTasks.Values)
        {
            if (candidate.TryGetInFlightByCorrelation(ev.CorrelationId, out var matched))
            {
                ctx = candidate;
                inFlight = matched;
                break;
            }
        }

        if (ctx is null || inFlight is null)
            return;

        using var scope = _scopeFactory.CreateScope();
        var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var step = await stepRepo.GetByIdAsync(inFlight.StepId, ct);
        if (step is null || step.Status != TaskStepStatus.Dispatching)
            return;

        step.Accept();
        step.Start();
        await uow.SaveChangesAsync(ct);

        await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
            step.Id, step.DeviceId, step.Command, step.Status, step.SegmentIndex,
            BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);
    }

    /// <summary>处理设备步骤完成回执：推进步骤状态、更新阶段/移动滑动窗口或跨层子状态机并释放已完成阶段锁。</summary>
    private async Task HandleTaskCompletedAsync(DeviceTaskCompletedEvent ev, CancellationToken ct)
    {
        TaskExecutionContext? ctx = null;
        InFlightStep? completedStep = null;
        foreach (var candidate in _activeTasks.Values)
        {
            if (candidate.TryGetInFlightByCorrelation(ev.CorrelationId, out var matched))
            {
                ctx = candidate;
                completedStep = matched;
                break;
            }
        }

        if (ctx is null || completedStep is null)
            return;

        var stepId = completedStep.StepId;

        using (var scope = _scopeFactory.CreateScope())
        {
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var step = await stepRepo.GetByIdAsync(stepId, ct);
            if (step is not null && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
            {
                if (step.Status == TaskStepStatus.Dispatching)
                    step.Accept();
                if (step.Status == TaskStepStatus.Accepted)
                    step.Start();
                step.Complete();
                await uow.SaveChangesAsync(ct);

                await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
                    ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
                    step.Id, step.DeviceId, step.Command, step.Status, step.SegmentIndex,
                    BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);
            }
        }

        ctx.LastCompletedStepId = stepId;
        ctx.RemoveInFlight(ev.CorrelationId, out _);

        switch (ctx.CurrentStage)
        {
            case ShuttleForkStage fork:
            {
                // 入库取货完成后立即释放输送线口锁，出库放货完成后保留锁直至送出确认
                if (fork.IsFetch && !string.IsNullOrWhiteSpace(fork.ConveyorId))
                {
                    _reservations.ReleaseConveyorPort(fork.ConveyorId, ctx.TaskId);
                    if (string.Equals(ctx.HeldConveyorId, fork.ConveyorId, StringComparison.OrdinalIgnoreCase))
                        ctx.HeldConveyorId = null;
                }
                ctx.CurrentStage = null;
                break;
            }

            case ShuttleMoveStage moveStage when ctx.ActiveMoveSession is not null:
            {
                AdvanceMoveSessionOnStepCompleted(ctx, moveStage.ShuttleId, clearStageOnArrival: true);
                break;
            }

            case HoistTransferStage hoistStage:
            {
                if (ctx.HoistSubState == HoistTransferSubState.ApproachingAndCallingLift)
                {
                    if (string.Equals(completedStep.DeviceId, hoistStage.HoistId, StringComparison.OrdinalIgnoreCase))
                    {
                        // 提升机空箱抵达源层：释放井道锁，等待穿梭车到达源层外侧等候格后合流进梯
                        _reservations.ReleaseHoistShaft(hoistStage.HoistId, expectedTaskId: ctx.TaskId);
                    }
                    else if (string.Equals(completedStep.DeviceId, hoistStage.ShuttleId, StringComparison.OrdinalIgnoreCase)
                        && ctx.ActiveMoveSession is not null)
                    {
                        AdvanceMoveSessionOnStepCompleted(ctx, hoistStage.ShuttleId, clearStageOnArrival: false);
                    }
                }
                else if (ctx.HoistSubState == HoistTransferSubState.EnteringHoist)
                {
                    // 穿梭车已 1 格驶入轿厢：释放源层外侧格物理占位，保留轿厢独占锁，进入载车呼梯锁申请阶段
                    _reservations.ReleasePhysicalCell(hoistStage.ShuttleId);
                    ctx.HoistSubState = HoistTransferSubState.WaitingLiftAcquire;
                }
                else if (ctx.HoistSubState == HoistTransferSubState.MovingLift)
                {
                    _reservations.ReleaseHoistShaft(hoistStage.HoistId, expectedTaskId: ctx.TaskId);
                    ctx.HoistSubState = HoistTransferSubState.ExitingHoist;
                }
                else if (ctx.HoistSubState == HoistTransferSubState.ExitingHoist)
                {
                    _reservations.ReleaseHoistTransfer(
                        hoistStage.ShuttleId, hoistStage.HoistId, hoistStage.TargetLayer, hoistStage.TargetExitCoord);
                    ResetYieldStateForWaitCycle(ctx);
                    ctx.CurrentStage = null;
                }
                break;
            }

            case ShuttleExitHoistStage exitStage:
            {
                _reservations.ReleaseHoistTransfer(
                    exitStage.ShuttleId, exitStage.HoistId, exitStage.ExitCoord.Layer, exitStage.ExitCoord);
                ctx.CurrentStage = null;
                break;
            }

            case LiftMoveStage liftStage:
            {
                _reservations.ReleaseHoistShaft(liftStage.HoistId, expectedTaskId: ctx.TaskId);
                ctx.CurrentStage = null;
                break;
            }

            default:
                ctx.CurrentStage = null;
                break;
        }
    }

    /// <summary>在单步移动完成时推进路径滑动窗口、清理已完成格方向锁并在抵达目标格时释放多余前瞻窗口。</summary>
    private void AdvanceMoveSessionOnStepCompleted(
        TaskExecutionContext ctx,
        string shuttleId,
        bool clearStageOnArrival)
    {
        var session = ctx.ActiveMoveSession;
        if (session is null)
            return;

        if (session.RemainingPath.Count >= 2)
        {
            var prev = session.RemainingPath[0];
            var curr = session.RemainingPath[1];
            var arrivedTarget = session.RemainingPath.Count <= 2;
            _reservations.AdvanceMoveWindow(shuttleId, prev, curr, clearDirection: arrivedTarget);
            session.RemainingPath.RemoveAt(0);
            ResetYieldStateForWaitCycle(ctx);
            if (session.RemainingPath.Count <= 1)
            {
                _reservations.ReleaseUnusedWindow(shuttleId, curr);
                if (clearStageOnArrival)
                    ctx.CurrentStage = null;
                ctx.ActiveMoveSession = null;
            }
        }
        else
        {
            if (session.RemainingPath.Count == 1)
                _reservations.ReleaseUnusedWindow(shuttleId, session.RemainingPath[0]);
            if (clearStageOnArrival)
                ctx.CurrentStage = null;
            ctx.ActiveMoveSession = null;
        }
    }

    /// <summary>处理设备步骤执行失败回执，连带释放任务资源并标记任务失败。</summary>
    private async Task HandleTaskFailedAsync(DeviceTaskFailedEvent ev, CancellationToken ct)
    {
        var ctx = _activeTasks.Values.FirstOrDefault(c =>
            c.TryGetInFlightByCorrelation(ev.CorrelationId, out _));
        if (ctx is null)
            return;

        await FailStepAndTaskAsync(ctx, ev.ErrorCode, ev.Message, ct);
    }

    /// <summary>
    /// 在拓扑加载及设备就绪后恢复数据库中遗留的 <c>Executing</c> 任务：
    /// 先恢复 <c>WaitingPickup</c> 出库口锁，再将未完成的旧步骤标为 <c>WCS_RESTART</c> 失败并重建执行上下文。
    /// </summary>
    private async Task RecoverExecutingTasksIfReadyAsync(CancellationToken ct)
    {
        var topology = _topology;
        if (!_recoveryPending || topology is null)
            return;

        // 不依赖穿梭车或输送线上报，先确保 WaitingPickup 任务的输送线口独占锁已恢复
        if (!_waitingPickupLocksRestored)
        {
            using var lockScope = _scopeFactory.CreateScope();
            await RestoreWaitingPickupConveyorLocksAsync(lockScope.ServiceProvider, ct);
            _waitingPickupLocksRestored = true;
        }

        if (!_stateStore.AreAllConnectedDevicesReported())
            return;

        var allShuttlesReported = topology.GetShuttles()
            .All(s => _stateStore.TryGet(s.DeviceId) is { HasReported: true });
        var allConveyorsReported = topology.GetConveyors()
            .All(c => _stateStore.TryGet(c.DeviceId) is { HasReported: true });
        if ((!allShuttlesReported || !allConveyorsReported)
            && _timeProvider.GetUtcNow() - _topologyLoadedAt < TimeSpan.FromSeconds(2))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        // 再次同步一次 WaitingPickup 锁，防止启动瞬间重连事件清理过输送线预约
        await RestoreWaitingPickupConveyorLocksAsync(scope.ServiceProvider, ct);

        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        var pendingTasks = executingTasks.Where(t => !_activeTasks.ContainsKey(t.Id)).ToList();
        if (pendingTasks.Count == 0)
        {
            _recoveryPending = false;
            return;
        }

        var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
        var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);
        var busyShuttles = _activeTasks.Values
            .Select(c => c.AssignedShuttleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hasUnassignedTask = false;
        foreach (var task in pendingTasks)
        {
            var steps = await stepRepo.ListByTaskAsync(task.Id, ct);
            var hadPendingSave = false;
            foreach (var step in steps.Where(s =>
                s.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running))
            {
                step.Fail("WCS_RESTART");
                hadPendingSave = true;
            }
            if (hadPendingSave)
                await uow.SaveChangesAsync(ct);

            var shuttleId = ResolveMostRecentShuttleId(topology, steps);

            if (!string.IsNullOrWhiteSpace(shuttleId) && busyShuttles.Contains(shuttleId))
            {
                hasUnassignedTask = true;
                continue;
            }

            if (string.IsNullOrWhiteSpace(shuttleId))
            {
                shuttleId = _orchestrator.SelectShuttleForTask(
                    topology, task, busyShuttles,
                    blockedCargo, globalPolicy, perDevice, _batteryScheduler.CanAcceptNewWork);
            }

            if (string.IsNullOrWhiteSpace(shuttleId))
            {
                hasUnassignedTask = true;
                continue;
            }

            if (_stateStore.TryGet(shuttleId) is not { IsConnected: true, HasReported: true })
            {
                hasUnassignedTask = true;
                continue;
            }

            var stages = _orchestrator.BuildStagesForRecovery(topology, task, shuttleId, blockedCargo, steps);
            if (stages is null)
            {
                await MarkTaskFailedDirectAsync(scope.ServiceProvider, task, "RECOVERY_PLAN_FAILED", ct, shuttleId);
                continue;
            }

            busyShuttles.Add(shuttleId);
            var ctx = new TaskExecutionContext(task.Id, task.TaskNo, task.Type, shuttleId, stages)
            {
                NextSegmentIndex = steps.Count > 0 ? steps.Max(s => s.SegmentIndex) + 1 : 0,
                RerouteCount = task.RerouteCount,
            };
            RestoreRecoveredConveyorPortLock(task, stages, ctx);
            _activeTasks[task.Id] = ctx;
            _shuttleIdleSince.Remove(shuttleId);
            Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
            _logger.LogInformation("WCS 重启已恢复执行中任务 {TaskNo}，分配穿梭车 {ShuttleId}", task.TaskNo, shuttleId);
        }

        if (!hasUnassignedTask)
            _recoveryPending = false;
    }

    /// <summary>扫描所有活跃任务的在途步骤，对超过 <c>StepTimeoutSeconds</c> 未收到完成回执的步骤触发超时失败。</summary>
    private async Task CheckInFlightTimeoutsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.StepTimeoutSeconds));
        var timedOut = _activeTasks.Values
            .Where(ctx => ctx.InFlightSteps.Values.Any(s => now - s.DispatchedAt >= timeout))
            .ToList();

        foreach (var ctx in timedOut)
        {
            await TimeoutStepAndFailTaskAsync(ctx, now, timeout, ct);
        }
    }

    /// <summary>单元测试辅助入口：直接向引擎注册一个活跃任务执行上下文。</summary>
    internal void RegisterActiveTaskForTest(TaskExecutionContext ctx)
    {
        _activeTasks[ctx.TaskId] = ctx;
        _shuttleIdleSince.Remove(ctx.AssignedShuttleId);
        Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
    }

    /// <summary>判定穿梭车是否处于可下发新阶段指令的空闲或充电态（含从充电中切出）。</summary>
    private static bool IsShuttleReadyForStageDispatch(DeviceRuntimeState shuttleState) =>
        shuttleState.State is DeviceRunState.Idle or DeviceRunState.Charging;

    /// <summary>判定任务是否已进入不可安全中断的跨层乘梯阶段（进梯、轿厢内等待/升降或出梯）。</summary>
    private static bool IsCommittedToHoistRide(TaskExecutionContext ctx) =>
        ctx.CurrentStage is ShuttleExitHoistStage
        || (ctx.CurrentStage is HoistTransferStage
            && ctx.HoistSubState is HoistTransferSubState.EnteringHoist
                or HoistTransferSubState.WaitingLiftAcquire
                or HoistTransferSubState.MovingLift
                or HoistTransferSubState.ExitingHoist);

    /// <summary>判定闲时补电任务当前是否可立即安全抢占取消（无在途步骤、未进入乘梯提交态且穿梭车不在轿厢内/非 Busy）。</summary>
    private bool CanCancelIdleChargeNow(TaskExecutionContext ctx)
    {
        if (ctx.TaskType != TransferTaskType.IdleCharge
            || ctx.HasAnyInFlight
            || IsCommittedToHoistRide(ctx))
        {
            return false;
        }

        var st = _stateStore.TryGet(ctx.AssignedShuttleId);
        return st is null || (!st.InHoist && st.State != DeviceRunState.Busy);
    }

    /// <summary>遍历当前活跃任务快照，逐个推进阶段状态机。</summary>
    private async Task AdvanceActiveTasksAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_topology is null)
            return;

        foreach (var ctx in _activeTasks.Values.ToArray())
        {
            await AdvanceTaskAsync(ctx, now, ct);
        }
    }

    /// <summary>
    /// 在单拍内循环推进单个活跃任务直至存在阻塞在途步骤、阶段未发生跃迁或任务完结：
    /// 处理闲时补电抢占、出库送达后转 <c>WaitingPickup</c> 或完成收尾，以及阶段队列出队。
    /// </summary>
    private async Task AdvanceTaskAsync(TaskExecutionContext ctx, DateTimeOffset now, CancellationToken ct)
    {
        while (_activeTasks.ContainsKey(ctx.TaskId))
        {
            if (ctx.TaskType == TransferTaskType.IdleCharge && ctx.PreemptRequested)
            {
                if (CanCancelIdleChargeNow(ctx))
                {
                    await CancelIdleChargeTaskAsync(ctx, ctx.PreemptReason ?? "PREEMPTED_BY_TASK", ct);
                    _clientManager.PostWakeup("IdleChargePreempted");
                    return;
                }

                // 若已提交跨层乘梯，必须放行本轮状态机继续完成进/升降/出梯，避免穿梭车被困在轿厢内
                if (!IsCommittedToHoistRide(ctx))
                    return;
            }

            // ApproachingAndCallingLift 允许穿梭车沿同层接近与提升机空箱呼梯双侧独立在途并发
            var allowConcurrentAdvance = ctx.CurrentStage is HoistTransferStage
                && ctx.HoistSubState == HoistTransferSubState.ApproachingAndCallingLift;

            if (ctx.HasAnyInFlight && !allowConcurrentAdvance)
                break;

            if (ctx.CurrentStage is null)
            {
                if (ctx.StageQueue.Count == 0)
                {
                    if (ctx.TaskType == TransferTaskType.Outbound)
                    {
                        var autoConfirm = await LoadAutoConfirmOutboundPickupAsync(ct);
                        if (!autoConfirm)
                        {
                            await TransitionTaskToWaitingPickupAsync(ctx, now, ct);
                            return;
                        }

                        if (!string.IsNullOrWhiteSpace(ctx.HeldConveyorId))
                        {
                            _reservations.ReleaseConveyorPort(ctx.HeldConveyorId, ctx.TaskId);
                            ctx.HeldConveyorId = null;
                        }
                    }

                    await CompleteActiveTaskAsync(ctx, ct);
                    return;
                }

                ctx.CurrentStage = ctx.StageQueue.Dequeue();
                if (ctx.CurrentStage is HoistTransferStage)
                    ctx.HoistSubState = HoistTransferSubState.WaitingHoistAcquire;
            }

            var stageBefore = ctx.CurrentStage;
            var subStateBefore = ctx.HoistSubState;
            await ProcessCurrentStageAsync(ctx, now, ct);

            if (!_activeTasks.ContainsKey(ctx.TaskId))
                break;

            // 仍在同一阶段且子状态未发生跃迁时停止本轮推进
            if (ReferenceEquals(stageBefore, ctx.CurrentStage)
                && (ctx.CurrentStage is not HoistTransferStage || subStateBefore == ctx.HoistSubState))
            {
                break;
            }
        }
    }

    /// <summary>按当前 <see cref="TaskExecutionContext.CurrentStage"/> 类型分发至对应阶段处理器并校验设备/端口锁门禁。</summary>
    private async Task ProcessCurrentStageAsync(TaskExecutionContext ctx, DateTimeOffset now, CancellationToken ct)
    {
        switch (ctx.CurrentStage)
        {
            case ConveyorTransferStage conveyor:
            {
                var state = _stateStore.TryGet(conveyor.ConveyorId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (state.State == DeviceRunState.Busy)
                    return;

                var hasInFlightOnConveyor = _activeTasks.Values.Any(c =>
                    !ReferenceEquals(c, ctx)
                    && c.HasInFlightForDevice(conveyor.ConveyorId));
                if (hasInFlightOnConveyor)
                    return;

                // 入库前先检查输送线本身与口上载货穿梭车防撞，确认无阻后再申请端口锁，避免占锁等待引发死锁
                if (conveyor.IsInbound && state.IsLoaded)
                {
                    await RecordWaitingAsync(
                        ctx,
                        conveyor.ConveyorId,
                        ReservationResourceKey.ConveyorPort(conveyor.ConveyorId).ToKeyString(),
                        now,
                        ct);
                    return;
                }

                if (conveyor.IsInbound
                    && _topology is not null
                    && HasLoadedShuttleAtConveyor(_topology, conveyor.ConveyorId, out var blockingShuttleId))
                {
                    await RecordWaitingAsync(
                        ctx,
                        conveyor.ConveyorId,
                        $"LoadedShuttleAtConveyor({conveyor.ConveyorId}:{blockingShuttleId})",
                        now,
                        ct);
                    return;
                }

                if (!_reservations.TryAcquireConveyorPort(
                    conveyor.ConveyorId, conveyor.ConveyorId, ctx.TaskId, out var portConflict))
                {
                    await RecordWaitingAsync(
                        ctx,
                        conveyor.ConveyorId,
                        portConflict ?? ReservationResourceKey.ConveyorPort(conveyor.ConveyorId).ToKeyString(),
                        now,
                        ct);
                    return;
                }

                ctx.HeldConveyorId = conveyor.ConveyorId;
                ClearWaiting(ctx);
                await DispatchStepAsync(
                    ctx,
                    conveyor.ConveyorId,
                    DeviceCommands.Transfer,
                    new { from = conveyor.FromSegment, to = conveyor.ToSegment },
                    resourceKey: ReservationResourceKey.ConveyorPort(conveyor.ConveyorId).ToKeyString(),
                    fromCoord: conveyor.VisualCoord,
                    toCoord: conveyor.VisualCoord,
                    ct);
                break;
            }

            case LiftMoveStage lift:
            {
                var state = _stateStore.TryGet(lift.HoistId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;

                if (!HoistTaskPolicy.CanDispatchLiftMove(
                    lift.Kind, lift.HoistId, lift.ExpectedShuttleId, _stateStore, _reservations, out var policyWait))
                {
                    await RecordWaitingAsync(ctx, lift.HoistId, policyWait ?? lift.HoistId, now, ct);
                    return;
                }

                var allowedInCabin = lift.Kind == LiftTaskKind.CarryShuttle ? lift.ExpectedShuttleId : null;
                if (!_reservations.TryAcquireHoistShaft(
                    lift.HoistId, ctx.TaskId, lift.TargetLayer, lift.AllowedShuttleAtTargetAccess,
                    out var conflict, allowedShuttleInCabin: allowedInCabin))
                {
                    await RecordWaitingAsync(ctx, lift.HoistId, conflict ?? lift.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                await DispatchStepAsync(
                    ctx,
                    lift.HoistId,
                    DeviceCommands.MoveTo,
                    new { layer = lift.TargetLayer },
                    ReservationResourceKey.HoistShaft(lift.HoistId).ToKeyString(),
                    state.Position,
                    new GridCoord(lift.TargetLayer, lift.TargetAccessCoord.Row, lift.TargetAccessCoord.Column),
                    ct);
                break;
            }

            case ShuttleForkStage fork:
            {
                var state = _stateStore.TryGet(fork.ShuttleId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (state.State == DeviceRunState.Busy)
                    return;

                // 出库放货上输送线前须确认台面为空并抢占输送线口锁（放货后继续保留至确认搬离）
                if (!fork.IsFetch && !string.IsNullOrWhiteSpace(fork.ConveyorId))
                {
                    var conveyorState = _stateStore.TryGet(fork.ConveyorId);
                    if (conveyorState is { IsLoaded: true })
                    {
                        await RecordWaitingAsync(
                            ctx,
                            fork.ShuttleId,
                            ReservationResourceKey.ConveyorPort(fork.ConveyorId).ToKeyString(),
                            now,
                            ct);
                        return;
                    }

                    if (!_reservations.TryAcquireConveyorPort(
                        fork.ConveyorId, fork.ConveyorId, ctx.TaskId, out var portConflict))
                    {
                        await RecordWaitingAsync(
                            ctx,
                            fork.ShuttleId,
                            portConflict ?? ReservationResourceKey.ConveyorPort(fork.ConveyorId).ToKeyString(),
                            now,
                            ct);
                        return;
                    }

                    ctx.HeldConveyorId = fork.ConveyorId;
                    ClearWaiting(ctx);
                }

                var command = fork.IsFetch ? DeviceCommands.Fetch : DeviceCommands.Store;
                await DispatchStepAsync(
                    ctx,
                    fork.ShuttleId,
                    command,
                    new { row = fork.Target.Row, column = fork.Target.Column, layer = fork.Target.Layer },
                    ReservationResourceKey.Cell(fork.Target).ToKeyString(),
                    state.Position,
                    fork.Target,
                    ct);
                break;
            }

            case ShuttleExitHoistStage exitStage:
            {
                var liftState = _stateStore.TryGet(exitStage.HoistId);
                if (liftState is { State: DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline })
                    return;

                var shuttleState = _stateStore.TryGet(exitStage.ShuttleId);
                if (shuttleState is null || !shuttleState.IsConnected || shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (shuttleState.State == DeviceRunState.Busy)
                    return;

                if (!_reservations.TryAcquireHoistTransfer(
                    exitStage.ShuttleId, ctx.TaskId, exitStage.HoistId,
                    exitStage.ExitCoord.Layer, exitStage.ExitCoord, out var conflict))
                {
                    await RecordWaitingAsync(ctx, exitStage.ShuttleId, conflict ?? exitStage.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                await DispatchStepAsync(
                    ctx,
                    exitStage.ShuttleId,
                    DeviceCommands.ExitHoist,
                    new { row = exitStage.ExitCoord.Row, column = exitStage.ExitCoord.Column },
                    ReservationResourceKey.Cell(exitStage.ExitCoord).ToKeyString(),
                    shuttleState.Position,
                    exitStage.ExitCoord,
                    ct);
                break;
            }

            case HoistTransferStage hoist:
                await ProcessHoistTransferStageAsync(ctx, hoist, now, ct);
                break;

            case ShuttleMoveStage move:
                await ProcessShuttleMoveStageAsync(ctx, move, now, ct);
                break;
        }
    }

    /// <summary>
    /// 推进跨层提升机换乘 5 步子状态机：
    /// <c>WaitingHoistAcquire</c>（先抢轿厢锁再呼梯与移动）→
    /// <c>ApproachingAndCallingLift</c>（穿梭车趋近等候格与提升机空梯呼梯并发）→
    /// <c>EnteringHoist</c>（1 格进梯）→
    /// <c>WaitingLiftAcquire</c>（锁目标出梯格与井道后载车升降）→
    /// <c>ExitingHoist</c>（1 格出梯至目标层外侧格）。
    /// </summary>
    private async Task ProcessHoistTransferStageAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var topology = _topology!;
        var shuttleState = _stateStore.TryGet(hoist.ShuttleId);
        var liftState = _stateStore.TryGet(hoist.HoistId);
        if (shuttleState is null || !shuttleState.IsConnected
            || shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline)
        {
            return;
        }

        switch (ctx.HoistSubState)
        {
            case HoistTransferSubState.WaitingHoistAcquire:
            {
                if (ctx.HasAnyInFlight
                    || shuttleState.Position is not GridCoord shuttleCoord
                    || !IsShuttleReadyForStageDispatch(shuttleState))
                {
                    return;
                }

                GridCoord? targetCoord = ctx.StageQueue.TryPeek(out var next)
                    && next is ShuttleMoveStage nextMove
                    && nextMove.Target.Layer == hoist.TargetLayer
                    ? nextMove.Target
                    : hoist.TargetExitCoord;

                var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
                var selected = _hoistScheduler.SelectBestHoist(
                    topology,
                    hoist.ShuttleId,
                    shuttleCoord,
                    hoist.SourceLayer,
                    hoist.TargetLayer,
                    hoist.IsLoaded,
                    blockedCargo,
                    targetCoord,
                    requireFreeAndIdle: true);

                if (selected is not null
                    && _reservations.TryAcquireHoistCabin(hoist.ShuttleId, ctx.TaskId, selected.HoistId, out _))
                {
                    var updatedStage = new HoistTransferStage(
                        hoist.ShuttleId,
                        selected.HoistId,
                        hoist.SourceLayer,
                        hoist.TargetLayer,
                        selected.SourceAccess,
                        selected.SourceWaitingCoord,
                        selected.TargetAccess,
                        selected.TargetExitCoord,
                        hoist.IsLoaded);
                    ctx.CurrentStage = updatedStage;
                    EnsurePostHoistMoveIfNeeded(ctx, hoist.TargetExitCoord, selected.TargetExitCoord, hoist.ShuttleId, hoist.IsLoaded);
                    ClearWaiting(ctx);
                    ctx.HoistSubState = HoistTransferSubState.ApproachingAndCallingLift;
                    return;
                }

                // 无空闲提升机或抢锁失败：严禁移动穿梭车、严禁呼梯
                HoistTaskPolicy.CanDispatchLiftMove(
                    LiftTaskKind.EmptyMove, hoist.HoistId, hoist.ShuttleId, _stateStore, _reservations, out var waitReason);
                await RecordWaitingAsync(
                    ctx,
                    hoist.ShuttleId,
                    waitReason ?? $"HoistAvailable(L{hoist.SourceLayer}->L{hoist.TargetLayer})",
                    now,
                    ct);
                return;
            }

            case HoistTransferSubState.ApproachingAndCallingLift:
            {
                if (shuttleState.Position is not GridCoord shuttleCoord)
                    return;

                // 若当前提升机轿厢锁已被他车占用，退回 WaitingHoistAcquire 重新申请空闲提升机
                if (!_reservations.IsHoistCabinFree(hoist.HoistId, hoist.ShuttleId))
                {
                    ctx.HoistSubState = HoistTransferSubState.WaitingHoistAcquire;
                    return;
                }

                // 1. 穿梭车侧：若尚未抵达源层外侧等候格，且穿梭车无在途指令，则按格避障推进至 SourceWaitingCoord（排除 HoistAccess）
                var shuttleInFlight = ctx.HasInFlightForDevice(hoist.ShuttleId);
                var shuttleAtWaiting = !shuttleInFlight
                    && IsShuttleReadyForStageDispatch(shuttleState)
                    && shuttleCoord == hoist.SourceWaitingCoord;
                var shuttleWaiting = false;

                if (shuttleCoord != hoist.SourceWaitingCoord && !shuttleInFlight && IsShuttleReadyForStageDispatch(shuttleState))
                {
                    var (handledBlockedWait, switchedHoistOrWait, updatedHoist) =
                        await TryHandleSourceWaitingBlockedTimeoutAsync(ctx, hoist, shuttleCoord, now, ct);
                    if (switchedHoistOrWait)
                    {
                        hoist = updatedHoist;
                        liftState = _stateStore.TryGet(hoist.HoistId);
                        shuttleAtWaiting = shuttleCoord == hoist.SourceWaitingCoord;
                    }

                    if ((!handledBlockedWait || switchedHoistOrWait) && shuttleCoord != hoist.SourceWaitingCoord)
                    {
                        var hoistSwitched = await AdvanceShuttleMoveTowardAsync(
                            ctx,
                            new ShuttleMoveStage(hoist.ShuttleId, hoist.SourceWaitingCoord, hoist.IsLoaded),
                            clearStageOnArrival: false,
                            now,
                            ct);
                        if (!_activeTasks.ContainsKey(ctx.TaskId) || hoistSwitched)
                            return;
                        shuttleInFlight = ctx.HasInFlightForDevice(hoist.ShuttleId);
                    }

                    if (!shuttleInFlight && !shuttleAtWaiting && ctx.ResourceWaitSince.HasValue)
                        shuttleWaiting = true;
                }

                // 2. 提升机侧：独立异步推进！若提升机不在源层且无在途指令，满足 EmptyMove 策略立即发车呼梯，不等穿梭车到位
                var liftInFlight = ctx.HasInFlightForDevice(hoist.HoistId);
                var liftReadyForEmptyMove = HoistTaskPolicy.CanDispatchLiftMove(
                    LiftTaskKind.EmptyMove, hoist.HoistId, hoist.ShuttleId, _stateStore, _reservations, out var liftPolicyWait);
                var liftAtSource = !liftInFlight
                    && liftState is { IsConnected: true, State: DeviceRunState.Idle }
                    && liftState.Position?.Layer == hoist.SourceLayer
                    && liftReadyForEmptyMove;

                string? liftWaitReason = null;
                if (!liftInFlight && !liftAtSource)
                {
                    if (liftState is null || !liftState.IsConnected
                        || liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    {
                        liftWaitReason = $"HoistUnavailable({hoist.HoistId})";
                    }
                    else if (!liftReadyForEmptyMove)
                    {
                        liftWaitReason = liftPolicyWait ?? hoist.HoistId;
                    }
                    else if (liftState.Position?.Layer != hoist.SourceLayer)
                    {
                        if (_reservations.TryAcquireHoistShaft(
                            hoist.HoistId, ctx.TaskId, hoist.SourceLayer, hoist.ShuttleId,
                            out var shaftConflict, allowedShuttleInCabin: hoist.ShuttleId))
                        {
                            ClearWaiting(ctx);
                            await DispatchStepAsync(
                                ctx,
                                hoist.HoistId,
                                DeviceCommands.MoveTo,
                                new { layer = hoist.SourceLayer },
                                ReservationResourceKey.HoistShaft(hoist.HoistId).ToKeyString(),
                                liftState.Position,
                                hoist.SourceAccess,
                                ct);
                            if (!_activeTasks.ContainsKey(ctx.TaskId))
                                return;
                            liftInFlight = ctx.HasInFlightForDevice(hoist.HoistId);
                        }
                        else
                        {
                            liftWaitReason = shaftConflict ?? hoist.HoistId;
                        }
                    }
                }

                // 3. 双到位合流：穿梭车已在源层外侧等候格 Idle 且提升机已在源层 Idle 无车无货 -> 锁定轿厢并下发 1 格 EnterHoist
                if (shuttleAtWaiting && liftAtSource && !ctx.HasAnyInFlight)
                {
                    if (!_reservations.TryAcquireHoistCabin(hoist.ShuttleId, ctx.TaskId, hoist.HoistId, out var cabinConflict))
                    {
                        await RecordWaitingAsync(ctx, hoist.ShuttleId, cabinConflict ?? hoist.HoistId, now, ct);
                        await TryReselectHoistOnWaitTimeoutAsync(ctx, hoist, shuttleCoord, now, ct);
                        return;
                    }

                    ClearWaiting(ctx);
                    ctx.ActiveMoveSession = null;
                    ctx.HoistSubState = HoistTransferSubState.EnteringHoist;
                    await DispatchEnterHoistAsync(ctx, hoist, shuttleState, ct);
                    return;
                }

                // 4. 若两侧均无在途动作且提升机受阻，仅在穿梭车侧未持有等待时登记提升机等待（避免双侧同阻时资源键来回翻转刷库），
                //    并在超时后尝试重选空闲备用提升机
                if (!ctx.HasAnyInFlight && liftWaitReason is not null)
                {
                    if (!shuttleWaiting)
                        await RecordWaitingAsync(ctx, hoist.HoistId, liftWaitReason, now, ct);
                    await TryReselectHoistOnWaitTimeoutAsync(ctx, hoist, shuttleCoord, now, ct);
                }

                break;
            }

            case HoistTransferSubState.EnteringHoist:
            {
                if (ctx.HasAnyInFlight)
                    return;
                if (liftState is null || !liftState.IsConnected
                    || liftState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy)
                    return;
                if (shuttleState.State == DeviceRunState.Busy)
                    return;

                if (!_reservations.TryAcquireHoistCabin(hoist.ShuttleId, ctx.TaskId, hoist.HoistId, out var cabinConflict))
                {
                    await RecordWaitingAsync(ctx, hoist.ShuttleId, cabinConflict ?? hoist.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                await DispatchEnterHoistAsync(ctx, hoist, shuttleState, ct);
                break;
            }

            case HoistTransferSubState.WaitingLiftAcquire:
            {
                if (ctx.HasAnyInFlight)
                    return;
                if (liftState is null || !liftState.IsConnected
                    || liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;

                // 载车升降策略校验：穿梭车必须已在轿厢内且 Idle，提升机 Idle
                if (!HoistTaskPolicy.CanDispatchLiftMove(
                    LiftTaskKind.CarryShuttle, hoist.HoistId, hoist.ShuttleId, _stateStore, _reservations, out var policyWait))
                {
                    await RecordWaitingAsync(ctx, hoist.HoistId, policyWait ?? hoist.HoistId, now, ct);
                    return;
                }

                // 锁定轿厢 + 目标层井道口 + 可用目标层外侧出梯格（若原出梯格被占，动态尝试同层其他非井道邻格）
                var (acquiredTransfer, resolvedHoist, transferConflict) = await TryAcquireTargetExitForHoistAsync(ctx, hoist, ct);
                if (!acquiredTransfer)
                {
                    await RecordWaitingAsync(ctx, hoist.ShuttleId, transferConflict ?? hoist.HoistId, now, ct);
                    await TryTriggerImmediateIdleShuttleYieldForHoistExitAsync(ctx, hoist, now, ct);
                    return;
                }

                hoist = resolvedHoist;

                if (!_reservations.TryAcquireHoistShaft(
                    hoist.HoistId, ctx.TaskId, hoist.TargetLayer, hoist.ShuttleId,
                    out var shaftConflict, allowedShuttleInCabin: hoist.ShuttleId))
                {
                    // 井道暂不可用时保留轿厢锁，但释放刚锁定的目标层井道口与外侧出梯格未用窗口，避免持续占住目标层资源
                    _reservations.ReleaseHoistTargetExit(hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, hoist.TargetExitCoord);
                    await RecordWaitingAsync(ctx, hoist.HoistId, shaftConflict ?? hoist.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                ResetYieldStateForWaitCycle(ctx);
                ctx.HoistSubState = HoistTransferSubState.MovingLift;
                await DispatchStepAsync(
                    ctx,
                    hoist.HoistId,
                    DeviceCommands.MoveTo,
                    new { layer = hoist.TargetLayer },
                    ReservationResourceKey.HoistShaft(hoist.HoistId).ToKeyString(),
                    liftState.Position,
                    hoist.TargetAccess,
                    ct);
                break;
            }

            case HoistTransferSubState.ExitingHoist:
            {
                if (ctx.HasAnyInFlight)
                    return;
                if (liftState is null || !liftState.IsConnected
                    || liftState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy)
                    return;
                if (shuttleState.State == DeviceRunState.Busy)
                    return;

                var (acquiredExit, resolvedHoist, conflict) = await TryAcquireTargetExitForHoistAsync(ctx, hoist, ct);
                if (!acquiredExit)
                {
                    await RecordWaitingAsync(ctx, hoist.ShuttleId, conflict ?? hoist.HoistId, now, ct);
                    await TryTriggerImmediateIdleShuttleYieldForHoistExitAsync(ctx, hoist, now, ct);
                    return;
                }

                hoist = resolvedHoist;
                ClearWaiting(ctx);

                // 1 格出梯至目标层外侧非 HoistAccess 格，完成后释放轿厢与井道口并保留外侧物理格
                await DispatchStepAsync(
                    ctx,
                    hoist.ShuttleId,
                    DeviceCommands.ExitHoist,
                    new { row = hoist.TargetExitCoord.Row, column = hoist.TargetExitCoord.Column },
                    ReservationResourceKey.Cell(hoist.TargetExitCoord).ToKeyString(),
                    shuttleState.Position,
                    hoist.TargetExitCoord,
                    ct);
                break;
            }
        }
    }

    /// <summary>
    /// 申请跨层目标层井道口与外侧出梯格预约；若原定 <c>TargetExitCoord</c> 被占，则动态尝试同提升机在目标层的其他可用邻格并按需补齐后续同层移动。
    /// </summary>
    private async Task<(bool Acquired, HoistTransferStage ResolvedHoist, string? ConflictResourceKey)> TryAcquireTargetExitForHoistAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        CancellationToken ct)
    {
        if (_reservations.TryAcquireHoistTransfer(
            hoist.ShuttleId, ctx.TaskId, hoist.HoistId, hoist.TargetLayer, hoist.TargetExitCoord, out var conflictResourceKey))
        {
            return (true, hoist, null);
        }

        // 若原目标层外侧出梯格被他车占用，动态尝试该提升机在目标层的其他可用外侧邻格
        var topology = _topology!;
        var candidates = topology.GetHoistWaitingCells(hoist.HoistId, hoist.TargetLayer);
        if (candidates.Count <= 1)
            return (false, hoist, conflictResourceKey);

        var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(hoist.ShuttleId);
        var nextTarget = ctx.StageQueue.TryPeek(out var next)
            && next is ShuttleMoveStage nextMove
            && nextMove.Target.Layer == hoist.TargetLayer
            ? nextMove.Target
            : hoist.TargetExitCoord;

        foreach (var altExit in candidates)
        {
            if (altExit == hoist.TargetExitCoord)
                continue;
            if (occupiedStations.Contains(altExit))
                continue;
            if (hoist.IsLoaded && altExit != nextTarget && blockedCargo.Contains(altExit))
                continue;
            if (altExit != nextTarget
                && _routePlanner.FindPath(
                    topology,
                    altExit,
                    nextTarget,
                    hoist.IsLoaded,
                    blockedCargo,
                    occupiedStations,
                    dynamicAvoidCells: null,
                    allowHoistAccess: false) is null)
            {
                continue;
            }

            if (_reservations.TryAcquireHoistTransfer(
                hoist.ShuttleId, ctx.TaskId, hoist.HoistId, hoist.TargetLayer, altExit, out _))
            {
                var updated = hoist with { TargetExitCoord = altExit };
                ctx.CurrentStage = updated;
                EnsurePostHoistMoveIfNeeded(ctx, hoist.TargetExitCoord, altExit, hoist.ShuttleId, hoist.IsLoaded);
                return (true, updated, null);
            }
        }

        return (false, hoist, conflictResourceKey);
    }

    /// <summary>
    /// 当源层外侧等候格被他车物理占用超时时，优先切换至同一提升机同层距离最近的可达空闲等候格；
    /// 若同梯全部等候格均不可用且提升机无在途指令，则回退尝试切换至备用空闲提升机。
    /// </summary>
    private async Task<(bool Handled, bool Switched, HoistTransferStage UpdatedHoist)> TryHandleSourceWaitingBlockedTimeoutAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        GridCoord shuttleCoord,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!ctx.ResourceWaitSince.HasValue)
            return (false, false, hoist);

        var (waitTimeoutSeconds, _) = await LoadSimulationThresholdsAsync(ct);
        if (now - ctx.ResourceWaitSince.Value < TimeSpan.FromSeconds(waitTimeoutSeconds))
            return (false, false, hoist);

        var otherPhysical = _reservations.GetPhysicalCellsByOthers(hoist.ShuttleId);
        if (!otherPhysical.Contains(hoist.SourceWaitingCoord))
            return (false, false, hoist);

        var topology = _topology!;
        var candidates = topology.GetHoistWaitingCells(hoist.HoistId, hoist.SourceLayer);
        var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(hoist.ShuttleId);
        var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology, excludeTaskId: ctx.TaskId);
        var dynamicAvoidPhysical = new HashSet<GridCoord>(otherPhysical);
        foreach (var convCoord in occupiedConveyors)
            dynamicAvoidPhysical.Add(convCoord);

        GridCoord? bestAltWait = null;
        var bestDist = int.MaxValue;
        foreach (var altWait in candidates)
        {
            if (altWait == hoist.SourceWaitingCoord)
                continue;
            if (otherPhysical.Contains(altWait))
                continue;
            if (occupiedStations.Contains(altWait))
                continue;
            if (hoist.IsLoaded && altWait != shuttleCoord && blockedCargo.Contains(altWait))
                continue;

            int dist;
            if (altWait == shuttleCoord)
            {
                dist = 0;
            }
            else
            {
                var path = _routePlanner.FindPath(
                    topology,
                    shuttleCoord,
                    altWait,
                    hoist.IsLoaded,
                    blockedCargo,
                    occupiedStations,
                    dynamicAvoidPhysical,
                    preferConflictFree: true,
                    allowFallbackOnDynamicBlock: false,
                    avoidGoalIfDynamicBlocked: true,
                    allowHoistAccess: false);
                if (path is null || path.Count < 2)
                    continue;
                dist = path.Count - 1;
            }

            if (dist < bestDist)
            {
                bestDist = dist;
                bestAltWait = altWait;
            }
        }

        if (bestAltWait.HasValue)
        {
            _reservations.ReleaseUnusedWindow(hoist.ShuttleId, shuttleCoord);
            ctx.ActiveMoveSession = null;
            ClearWaiting(ctx);

            var updated = hoist with { SourceWaitingCoord = bestAltWait.Value };
            ctx.CurrentStage = updated;
            ctx.RerouteCount++;

            var detail = $"提升机 {hoist.HoistId} 外侧等候格 {hoist.SourceWaitingCoord} 被物理占用超时 {waitTimeoutSeconds}s，已切换至同梯外侧等候格 {bestAltWait.Value}";
            using (var scope = _scopeFactory.CreateScope())
            {
                var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
                if (task is not null)
                {
                    task.RecordReroute();
                    await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.Reroute, detail), ct);
                    await uow.SaveChangesAsync(ct);
                }
            }

            await _notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(
                ctx.TaskId, ctx.TaskNo, hoist.ShuttleId, ctx.RerouteCount, Succeeded: true, detail, BeijingTime.FromDateTimeOffset(now)), ct);
            return (true, true, updated);
        }

        // 当前提升机全部外侧等候格均不可用：若提升机无在途指令，尝试重选空闲备用提升机
        if (ctx.HasInFlightForDevice(hoist.HoistId))
            return (true, false, hoist);

        if (await TryReselectHoistOnWaitTimeoutAsync(ctx, hoist, shuttleCoord, now, ct)
            && ctx.CurrentStage is HoistTransferStage reselected)
        {
            return (true, true, reselected);
        }

        return (false, false, hoist);
    }

    /// <summary>等待提升机或前往等候格超时时，探测其他空闲且轿厢可用的备用提升机并原子切换轿厢锁。</summary>
    private async Task<bool> TryReselectHoistOnWaitTimeoutAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        GridCoord shuttleCoord,
        DateTimeOffset now,
        CancellationToken ct,
        bool requireConflictFreeApproach = false)
    {
        if (!ctx.ResourceWaitSince.HasValue)
            return false;

        var (waitTimeoutSeconds, _) = await LoadSimulationThresholdsAsync(ct);
        if (now - ctx.ResourceWaitSince.Value < TimeSpan.FromSeconds(waitTimeoutSeconds))
            return false;

        var topology = _topology!;
        var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
        GridCoord? targetCoord = ctx.StageQueue.TryPeek(out var nextStage) && nextStage is ShuttleMoveStage nextMove
            ? nextMove.Target
            : hoist.TargetExitCoord;

        var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology, excludeTaskId: ctx.TaskId);
        var exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hoist.HoistId };
        var alt = _hoistScheduler.SelectBestHoist(
            topology,
            hoist.ShuttleId,
            shuttleCoord,
            hoist.SourceLayer,
            hoist.TargetLayer,
            hoist.IsLoaded,
            blockedCargo,
            targetCoord,
            exclude,
            requireFreeAndIdle: true,
            requireConflictFreeApproach: requireConflictFreeApproach,
            extraDynamicAvoid: occupiedConveyors);

        if (alt is null)
            return false;

        // 仅当备选提升机当前空闲且轿厢可用时才切换，避免在多台都忙的提升机间抖动
        if (!HoistTaskPolicy.CanDispatchLiftMove(
            LiftTaskKind.EmptyMove, alt.HoistId, hoist.ShuttleId, _stateStore, _reservations, out _))
        {
            return false;
        }

        // 原子占用新提升机并释放旧提升机，防止锁泄漏或双占
        if (!_reservations.TrySwitchHoistCabin(hoist.ShuttleId, ctx.TaskId, hoist.HoistId, alt.HoistId, out _))
            return false;

        _reservations.ReleaseUnusedWindow(hoist.ShuttleId, shuttleCoord);
        ctx.ActiveMoveSession = null;
        ClearWaiting(ctx);

        var updatedStage = new HoistTransferStage(
            hoist.ShuttleId,
            alt.HoistId,
            hoist.SourceLayer,
            hoist.TargetLayer,
            alt.SourceAccess,
            alt.SourceWaitingCoord,
            alt.TargetAccess,
            alt.TargetExitCoord,
            hoist.IsLoaded);
        ctx.CurrentStage = updatedStage;
        ctx.HoistSubState = HoistTransferSubState.ApproachingAndCallingLift;
        EnsurePostHoistMoveIfNeeded(ctx, hoist.TargetExitCoord, alt.TargetExitCoord, hoist.ShuttleId, hoist.IsLoaded);

        ctx.RerouteCount++;
        var detail = $"提升机 {hoist.HoistId} 等待超时 {waitTimeoutSeconds}s，已改选空闲提升机 {alt.HoistId}";
        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null)
            {
                task.RecordReroute();
                await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.Reroute, detail), ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        await _notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(
            ctx.TaskId, ctx.TaskNo, hoist.ShuttleId, ctx.RerouteCount, Succeeded: true, detail, BeijingTime.FromDateTimeOffset(now)), ct);
        return true;
    }

    /// <summary>切换提升机或改选出梯格导致落点变化时，在阶段队列前端补插一段同层移动以衔接原目标格。</summary>
    private static void EnsurePostHoistMoveIfNeeded(
        TaskExecutionContext ctx,
        GridCoord previousExitCoord,
        GridCoord newExitCoord,
        string shuttleId,
        bool isLoaded)
    {
        if (previousExitCoord == newExitCoord)
            return;

        if (ctx.StageQueue.TryPeek(out var next) && next is ShuttleMoveStage)
            return;

        // 原出梯格恰好等于目标格而未追加 ShuttleMoveStage 时，切换出梯格后需前置一段同层移动补齐至原目标格
        var remaining = ctx.StageQueue.ToArray();
        ctx.StageQueue.Clear();
        ctx.StageQueue.Enqueue(new ShuttleMoveStage(shuttleId, previousExitCoord, isLoaded));
        foreach (var stage in remaining)
            ctx.StageQueue.Enqueue(stage);
    }

    /// <summary>下发穿梭车 1 格驶入提升机轿厢指令（绑定轿厢资源键）。</summary>
    private Task DispatchEnterHoistAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        DeviceRuntimeState shuttleState,
        CancellationToken ct) =>
        DispatchStepAsync(
            ctx,
            hoist.ShuttleId,
            DeviceCommands.EnterHoist,
            new { hoistId = hoist.HoistId },
            ReservationResourceKey.HoistCabin(hoist.HoistId).ToKeyString(),
            shuttleState.Position,
            hoist.SourceAccess,
            ct);

    /// <summary>处理独立同层移动阶段，抵达目标格后清空当前阶段。</summary>
    private async Task ProcessShuttleMoveStageAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await AdvanceShuttleMoveTowardAsync(ctx, move, clearStageOnArrival: true, now, ct);
    }

    /// <summary>
    /// 推进穿梭车同层按格移动：回收物理占位与校验会话对齐、按需寻路、检查前瞻窗口内输送线互斥、
    /// 申请移动窗口、冲突时释放未用窗口并触发即时让道/超时改道，最后下发下一格 <c>MoveTo</c>。
    /// </summary>
    /// <returns>若本拍发生跨层提升机原子切换则返回 <see langword="true"/>，调用方应中止后续推进。</returns>
    private async Task<bool> AdvanceShuttleMoveTowardAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        bool clearStageOnArrival,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var topology = _topology!;
        var shuttleState = _stateStore.TryGet(move.ShuttleId);
        if (shuttleState is null || !shuttleState.IsConnected || shuttleState.Position is null)
            return false;
        if (shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy)
            return false;

        var currentCoord = shuttleState.Position.Value;
        // 故障/离线恢复或状态跳转后，第一时间收回自身真实物理占位并清理过期残留物理格
        _reservations.RegisterPhysicalCell(move.ShuttleId, currentCoord, ctx.TaskId);

        if (currentCoord == move.Target)
        {
            _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
            if (clearStageOnArrival)
                ctx.CurrentStage = null;
            ctx.ActiveMoveSession = null;
            return false;
        }

        if (ctx.ActiveMoveSession is not null && ctx.ActiveMoveSession.RemainingPath.Count > 0
            && ctx.ActiveMoveSession.RemainingPath[0] != currentCoord)
        {
            _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
            var idx = ctx.ActiveMoveSession.RemainingPath.IndexOf(currentCoord);
            if (idx > 0)
                ctx.ActiveMoveSession.RemainingPath.RemoveRange(0, idx);
            else
                ctx.ActiveMoveSession = null;
        }

        if (ctx.ActiveMoveSession is null)
        {
            var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(move.ShuttleId);
            var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(move.ShuttleId);
            foreach (var convCoord in _reservations.GetOccupiedConveyorCoords(topology, excludeTaskId: ctx.TaskId))
                dynamicAvoid.Add(convCoord);

            var path = _routePlanner.FindPath(
                topology, currentCoord, move.Target, move.IsLoaded,
                blockedCargo, occupiedStations, dynamicAvoid,
                preferConflictFree: true, allowFallbackOnDynamicBlock: true);

            if (path is null || path.Count < 2)
            {
                _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                await RecordWaitingAsync(ctx, move.ShuttleId, $"Path({currentCoord}->{move.Target})", now, ct);
                var timeoutOutcome = await TryHandleMoveWaitTimeoutAsync(ctx, move, currentCoord, now, ct);
                if (timeoutOutcome == MoveTimeoutOutcome.HoistSwitched)
                    return true;
                if (timeoutOutcome != MoveTimeoutOutcome.ResumedOrRerouted)
                    return false;
            }
            else
            {
                ctx.ActiveMoveSession = new MoveSession(move.ShuttleId, move.Target, move.IsLoaded, path);
            }
        }

        var session = ctx.ActiveMoveSession!;
        if (session.RemainingPath.Count < 2)
        {
            _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
            if (clearStageOnArrival)
                ctx.CurrentStage = null;
            ctx.ActiveMoveSession = null;
            return false;
        }

        // 进入前瞻窗口内的输送线格前检查输送线口互斥锁，防止载货/空载他车提前堵住正在作业或等待搬离的输送线格
        var lookaheadCount = Math.Max(1, _options.ReservationWindowAhead);
        string? outboundTargetConveyorId = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            outboundTargetConveyorId = null;
            var rerouted = false;
            foreach (var windowCoord in session.RemainingPath.Skip(1).Take(lookaheadCount))
            {
                var conveyorAtCell = topology.TryGetConveyorAt(windowCoord);
                if (conveyorAtCell is null)
                    continue;

                if (_reservations.IsConveyorPortOccupied(conveyorAtCell.DeviceId, excludeTaskId: ctx.TaskId))
                {
                    _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                    await RecordWaitingAsync(
                        ctx,
                        move.ShuttleId,
                        ReservationResourceKey.ConveyorPort(conveyorAtCell.DeviceId).ToKeyString(),
                        now,
                        ct);

                    // 目标格本身就是被占用的输送线口时原地等待不改道；仅途经该输送线格时允许等待超时后改道绕行
                    if (windowCoord == move.Target || attempt > 0)
                        return false;

                    var timeoutOutcome = await TryHandleMoveWaitTimeoutAsync(ctx, move, currentCoord, now, ct);
                    if (timeoutOutcome == MoveTimeoutOutcome.HoistSwitched)
                        return true;
                    if (timeoutOutcome != MoveTimeoutOutcome.ResumedOrRerouted)
                        return false;

                    session = ctx.ActiveMoveSession!;
                    rerouted = true;
                    break;
                }

                if (windowCoord == move.Target && ctx.TaskType == TransferTaskType.Outbound)
                {
                    var convState = _stateStore.TryGet(conveyorAtCell.DeviceId);
                    if (convState is { IsLoaded: true })
                    {
                        _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                        await RecordWaitingAsync(
                            ctx,
                            move.ShuttleId,
                            ReservationResourceKey.ConveyorPort(conveyorAtCell.DeviceId).ToKeyString(),
                            now,
                            ct);
                        return false;
                    }

                    outboundTargetConveyorId = conveyorAtCell.DeviceId;
                }
            }

            if (!rerouted)
                break;
        }

        if (!_reservations.TryAcquireMoveWindow(
            move.ShuttleId, ctx.TaskId, session.RemainingPath, _options.ReservationWindowAhead, out var conflictKey))
        {
            // 进入等待前立即释放未用前瞻 Window，只保留自身物理占位，防止双车相向互锁
            _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
            await RecordWaitingAsync(ctx, move.ShuttleId, conflictKey ?? "WindowConflict", now, ct);
            await TryTriggerImmediateIdleShuttleYieldAsync(ctx, move, currentCoord, now, ct);
            var timeoutOutcome = await TryHandleMoveWaitTimeoutAsync(ctx, move, currentCoord, now, ct);
            if (timeoutOutcome == MoveTimeoutOutcome.HoistSwitched)
                return true;
            if (timeoutOutcome != MoveTimeoutOutcome.ResumedOrRerouted)
                return false;

            session = ctx.ActiveMoveSession!;
            // 改道成功后基于新路径重新计算前瞻窗口内的出库目标输送线并校验输送线口锁
            outboundTargetConveyorId = null;
            foreach (var windowCoord in session.RemainingPath.Skip(1).Take(lookaheadCount))
            {
                var conveyorAtCell = topology.TryGetConveyorAt(windowCoord);
                if (conveyorAtCell is null)
                    continue;

                if (_reservations.IsConveyorPortOccupied(conveyorAtCell.DeviceId, excludeTaskId: ctx.TaskId))
                {
                    _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                    await RecordWaitingAsync(
                        ctx,
                        move.ShuttleId,
                        ReservationResourceKey.ConveyorPort(conveyorAtCell.DeviceId).ToKeyString(),
                        now,
                        ct);
                    return false;
                }

                if (windowCoord == move.Target && ctx.TaskType == TransferTaskType.Outbound)
                {
                    var convState = _stateStore.TryGet(conveyorAtCell.DeviceId);
                    if (convState is { IsLoaded: true })
                    {
                        _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                        await RecordWaitingAsync(
                            ctx,
                            move.ShuttleId,
                            ReservationResourceKey.ConveyorPort(conveyorAtCell.DeviceId).ToKeyString(),
                            now,
                            ct);
                        return false;
                    }

                    outboundTargetConveyorId = conveyorAtCell.DeviceId;
                }
            }

            if (!_reservations.TryAcquireMoveWindow(
                move.ShuttleId, ctx.TaskId, session.RemainingPath, _options.ReservationWindowAhead, out var retryConflict))
            {
                _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                await RecordWaitingAsync(ctx, move.ShuttleId, retryConflict ?? "WindowConflict", now, ct);
                await TryTriggerImmediateIdleShuttleYieldAsync(ctx, move, currentCoord, now, ct);
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(outboundTargetConveyorId))
        {
            if (!_reservations.TryAcquireConveyorPort(
                outboundTargetConveyorId, outboundTargetConveyorId, ctx.TaskId, out var portConflict))
            {
                _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                await RecordWaitingAsync(
                    ctx,
                    move.ShuttleId,
                    portConflict ?? ReservationResourceKey.ConveyorPort(outboundTargetConveyorId).ToKeyString(),
                    now,
                    ct);
                return false;
            }

            ctx.HeldConveyorId = outboundTargetConveyorId;
        }

        ClearWaiting(ctx);
        var nextCoord = session.RemainingPath[1];
        await DispatchStepAsync(
            ctx,
            move.ShuttleId,
            DeviceCommands.MoveTo,
            new { row = nextCoord.Row, column = nextCoord.Column },
            ReservationResourceKey.Cell(nextCoord).ToKeyString(),
            currentCoord,
            nextCoord,
            ct);
        return false;
    }

    /// <summary>
    /// 处理同层移动等待超时：依次执行原路畅通快检、目标格被占保护（豁免可让道空闲车与已失败挡路车）、
    /// Tier 1（全量占用避障）/Tier 2（仅物理占位避障）两级改道、接近提升机无路可绕时原子切梯，
    /// 并在启用失败上限且达到 <c>RerouteLimit</c> 时中止任务转人工介入。
    /// </summary>
    private async Task<MoveTimeoutOutcome> TryHandleMoveWaitTimeoutAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        GridCoord currentCoord,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!ctx.ResourceWaitSince.HasValue)
            return MoveTimeoutOutcome.NotHandled;

        var (waitTimeoutSeconds, rerouteLimit) = await LoadSimulationThresholdsAsync(ct);
        if (now - ctx.ResourceWaitSince.Value < TimeSpan.FromSeconds(waitTimeoutSeconds))
            return MoveTimeoutOutcome.NotHandled;

        _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);

        var topology = _topology!;
        var lookaheadCount = Math.Max(1, _options.ReservationWindowAhead);
        var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology, excludeTaskId: ctx.TaskId);

        // 原路畅通快检：若原路径当前窗口无输送线占用且可直接通过 TryAcquireMoveWindow 试探，直接恢复行驶不误记改道失败
        if (ctx.ActiveMoveSession is { RemainingPath.Count: >= 2 } existingSession
            && existingSession.RemainingPath[0] == currentCoord)
        {
            var originalBlockedByConveyor = existingSession.RemainingPath
                .Skip(1)
                .Take(lookaheadCount)
                .Any(c => occupiedConveyors.Contains(c));
            if (!originalBlockedByConveyor
                && _reservations.TryAcquireMoveWindow(
                    move.ShuttleId, ctx.TaskId, existingSession.RemainingPath, _options.ReservationWindowAhead, out _))
            {
                _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);
                ClearWaiting(ctx);
                return MoveTimeoutOutcome.ResumedOrRerouted;
            }
        }

        // 目标格物理被占保护：目标格正被他车物理占用且位于当前窗口或邻近范围内时，继续等待释放而不消耗改道次数
        var otherPhysical = _reservations.GetPhysicalCellsByOthers(move.ShuttleId);
        var targetInWindow = ctx.ActiveMoveSession is not null
            && ctx.ActiveMoveSession.RemainingPath.Skip(1).Take(lookaheadCount).Contains(move.Target);
        var manhattanToTarget = currentCoord.Layer == move.Target.Layer
            ? Math.Abs(currentCoord.Row - move.Target.Row) + Math.Abs(currentCoord.Column - move.Target.Column)
            : int.MaxValue;
        if (otherPhysical.Contains(move.Target) && (targetInWindow || manhattanToTarget <= lookaheadCount))
        {
            // 若占用目标格的是“可让道的空闲无载货无任务穿梭车”或“本次已让道失败的挡路车”，不得无限重置计时器，
            // 应允许正常累计改道失败直至达上限失败转人工介入
            var targetHolderUnblockableByWait = _reservations.TryGetCellHolder(move.Target, out var targetHolderId)
                && !string.IsNullOrWhiteSpace(targetHolderId)
                && !string.Equals(targetHolderId, move.ShuttleId, StringComparison.OrdinalIgnoreCase)
                && (ctx.FailedYieldBlockerIds.Contains(targetHolderId)
                    || await IsEligibleIdleYieldShuttleAsync(topology, targetHolderId, currentCoord.Layer, ct));

            if (!targetHolderUnblockableByWait)
            {
                ctx.ResourceWaitSince = now;
                return MoveTimeoutOutcome.NotHandled;
            }
        }

        var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(move.ShuttleId);

        // 两级避障寻路 Tier 1：避让全量他车占用（Physical + Window）与占线输送线
        var dynamicAvoidAll = _reservations.GetOccupiedCellsByOthers(move.ShuttleId);
        foreach (var convCoord in occupiedConveyors)
            dynamicAvoidAll.Add(convCoord);

        var newPath = _routePlanner.FindPath(
            topology, currentCoord, move.Target, move.IsLoaded,
            blockedCargo, occupiedStations, dynamicAvoidAll,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true);

        var usedTier2 = false;
        if (newPath is null
            || newPath.Count < 2
            || (ctx.ActiveMoveSession is not null && newPath.SequenceEqual(ctx.ActiveMoveSession.RemainingPath)))
        {
            // 两级避障寻路 Tier 2：仅避让真实物理占位（Physical）与占线输送线，绕过他车瞬时移动窗口
            var dynamicAvoidPhysical = new HashSet<GridCoord>(otherPhysical);
            foreach (var convCoord in occupiedConveyors)
                dynamicAvoidPhysical.Add(convCoord);

            var tier2Path = _routePlanner.FindPath(
                topology, currentCoord, move.Target, move.IsLoaded,
                blockedCargo, occupiedStations, dynamicAvoidPhysical,
                preferConflictFree: true, allowFallbackOnDynamicBlock: false, avoidGoalIfDynamicBlocked: true);

            if (tier2Path is not null
                && tier2Path.Count >= 2
                && !otherPhysical.Contains(tier2Path[1])
                && (ctx.ActiveMoveSession is null || !tier2Path.SequenceEqual(ctx.ActiveMoveSession.RemainingPath)))
            {
                newPath = tier2Path;
                usedTier2 = true;
            }
            else if (ctx.ActiveMoveSession is null)
            {
                // 初始无会话且两级避障均不可达时，回退建立基础路径会话以便后续逐步推进
                newPath = _routePlanner.FindPath(
                    topology, currentCoord, move.Target, move.IsLoaded,
                    blockedCargo, occupiedStations, dynamicAvoidPhysical,
                    preferConflictFree: true, allowFallbackOnDynamicBlock: true, avoidGoalIfDynamicBlocked: false);
            }
        }

        var rerouteSucceeded = newPath is not null
            && newPath.Count >= 2
            && (ctx.ActiveMoveSession is null || !newPath.SequenceEqual(ctx.ActiveMoveSession.RemainingPath));

        // 接近提升机阶段若同层两级避障均无可用替代路径，先探测空闲未占用且可达的备用提升机并原子切换
        if (!rerouteSucceeded
            && ctx.CurrentStage is HoistTransferStage currentHoist
            && ctx.HoistSubState == HoistTransferSubState.ApproachingAndCallingLift)
        {
            if (ctx.HasInFlightForDevice(currentHoist.HoistId))
                return MoveTimeoutOutcome.NotHandled;

            if (await TryReselectHoistOnWaitTimeoutAsync(
                ctx, currentHoist, currentCoord, now, ct, requireConflictFreeApproach: true))
            {
                return MoveTimeoutOutcome.HoistSwitched;
            }
        }

        ctx.RerouteCount++;
        if (!rerouteSucceeded)
            ctx.RerouteFailureCount++;

        var detail = rerouteSucceeded
            ? (usedTier2
                ? $"等待超时 {waitTimeoutSeconds}s 二级避障改道成功：{string.Join(" -> ", newPath!)}"
                : $"等待超时 {waitTimeoutSeconds}s 改道成功：{string.Join(" -> ", newPath!)}")
            : (rerouteLimit > 0
                ? $"等待超时 {waitTimeoutSeconds}s 改道失败（第 {ctx.RerouteFailureCount}/{rerouteLimit} 次）：无可用无冲突替代路径"
                : $"等待超时 {waitTimeoutSeconds}s 改道失败（第 {ctx.RerouteFailureCount} 次，不限上限）：无可用无冲突替代路径");

        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null)
            {
                task.RecordReroute();
                await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.Reroute, detail), ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        await _notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(
            ctx.TaskId, ctx.TaskNo, move.ShuttleId, ctx.RerouteCount, rerouteSucceeded, detail, BeijingTime.FromDateTimeOffset(now)), ct);

        if (rerouteSucceeded)
        {
            ctx.ActiveMoveSession = new MoveSession(move.ShuttleId, move.Target, move.IsLoaded, newPath!);
            ClearWaiting(ctx);
            return MoveTimeoutOutcome.ResumedOrRerouted;
        }

        if (_options.FailTaskWhenRerouteLimitExceeded
            && rerouteLimit > 0
            && ctx.RerouteFailureCount >= rerouteLimit)
        {
            await FailStepAndTaskAsync(ctx, "REROUTE_LIMIT_EXCEEDED", detail, ct);
            return MoveTimeoutOutcome.NotHandled;
        }

        // 重置等待起始时间，下个超时周期再试
        ctx.ResourceWaitSince = now;
        return MoveTimeoutOutcome.NotHandled;
    }

    /// <summary>单步推进或出梯成功后清空本等待周期绑定的让道任务与冷却/失败记录。</summary>
    private static void ResetYieldStateForWaitCycle(TaskExecutionContext ctx)
    {
        ctx.ActiveYieldTaskId = null;
        ctx.ActiveYieldShuttleId = null;
        ctx.FailedYieldBlockerIds.Clear();
        ctx.LastYieldProbeAt = null;
    }

    /// <summary>
    /// 刚进入冲突等待时立即探测受阻路径首个障碍物：若为同层在线已上报、空闲无载货非轿厢、
    /// 不持移动窗口且无活跃/排队任务的真实穿梭车，则立即生成高优先级 Yield 让道任务。
    /// 严禁重置 ctx.ResourceWaitSince，确保异常让道时仍按既有超时与改道上限失败兜底。
    /// </summary>
    private async Task TryTriggerImmediateIdleShuttleYieldAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        GridCoord currentCoord,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var topology = _topology;
        if (topology is null || ctx.TaskType == TransferTaskType.Yield)
            return;

        if (!await CanProceedYieldProbeAsync(ctx, now, ct))
            return;

        IReadOnlyList<GridCoord>? intendedPath;
        HashSet<GridCoord>? loadedBlockedCargo = null;
        if (ctx.ActiveMoveSession is { RemainingPath.Count: >= 2 } session
            && session.RemainingPath[0] == currentCoord)
        {
            intendedPath = session.RemainingPath;
        }
        else
        {
            loadedBlockedCargo = await LoadBlockedCargoCellsAsync(ct);
            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(move.ShuttleId);
            intendedPath = _routePlanner.FindPath(
                topology,
                currentCoord,
                move.Target,
                move.IsLoaded,
                loadedBlockedCargo,
                occupiedStations,
                dynamicAvoidCells: null,
                preferConflictFree: false,
                allowFallbackOnDynamicBlock: true,
                allowHoistAccess: false);
        }

        if (intendedPath is null || intendedPath.Count < 2)
            return;

        string? blockerId = null;
        foreach (var pathCell in intendedPath.Skip(1))
        {
            if (_reservations.TryGetCellHolder(pathCell, out var holderId)
                && !string.IsNullOrWhiteSpace(holderId)
                && !string.Equals(holderId, move.ShuttleId, StringComparison.OrdinalIgnoreCase))
            {
                blockerId = holderId;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(blockerId))
            return;

        await TryCreateOrBindYieldForBlockerAsync(
            ctx,
            topology,
            blockedShuttleId: move.ShuttleId,
            blockedShuttleCoord: currentCoord,
            blockedTaskTarget: move.Target,
            blockedTaskIsLoaded: move.IsLoaded,
            blockedTaskPathCells: intendedPath.ToHashSet(),
            layer: currentCoord.Layer,
            blockerId: blockerId,
            now: now,
            preloadedBlockedCargo: loadedBlockedCargo,
            ct: ct);
    }

    /// <summary>
    /// 跨层出梯等待（WaitingLiftAcquire / ExitingHoist）受阻时，若目标层外侧出梯格被同层空闲无载货无任务穿梭车占住，
    /// 立即生成高优先级 Yield 让道任务腾出出梯格（严禁重置 ctx.ResourceWaitSince）。
    /// </summary>
    private async Task TryTriggerImmediateIdleShuttleYieldForHoistExitAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var topology = _topology;
        if (topology is null || ctx.TaskType == TransferTaskType.Yield)
            return;

        if (!await CanProceedYieldProbeAsync(ctx, now, ct))
            return;

        if (!_reservations.TryGetCellHolder(hoist.TargetExitCoord, out var blockerId)
            || string.IsNullOrWhiteSpace(blockerId)
            || string.Equals(blockerId, hoist.ShuttleId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await TryCreateOrBindYieldForBlockerAsync(
            ctx,
            topology,
            blockedShuttleId: hoist.ShuttleId,
            blockedShuttleCoord: hoist.TargetExitCoord,
            blockedTaskTarget: hoist.TargetExitCoord,
            blockedTaskIsLoaded: hoist.IsLoaded,
            blockedTaskPathCells: new HashSet<GridCoord> { hoist.TargetExitCoord },
            layer: hoist.TargetLayer,
            blockerId: blockerId,
            now: now,
            preloadedBlockedCargo: null,
            ct: ct);
    }

    /// <summary>
    /// 校验当前任务是否允许继续发起新一轮让道探测：
    /// 若已绑定让道任务仍在排队/执行则跳过；若失败/取消则将挡路车加入 <c>FailedYieldBlockerIds</c> 避免反复触发；
    /// 并受每任务触发次数上限与探测冷却时间约束。
    /// </summary>
    private async Task<bool> CanProceedYieldProbeAsync(
        TaskExecutionContext ctx,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (ctx.ActiveYieldTaskId.HasValue)
        {
            using var scope = _scopeFactory.CreateScope();
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var activeYieldTask = await taskRepo.GetByIdAsync(ctx.ActiveYieldTaskId.Value, ct);
            if (activeYieldTask is { Status: TransferTaskStatus.Queued or TransferTaskStatus.Executing })
                return false;

            if (activeYieldTask is { Status: TransferTaskStatus.Failed or TransferTaskStatus.Cancelled })
            {
                if (!string.IsNullOrWhiteSpace(ctx.ActiveYieldShuttleId))
                    ctx.FailedYieldBlockerIds.Add(ctx.ActiveYieldShuttleId);
                ctx.ActiveYieldTaskId = null;
                ctx.ActiveYieldShuttleId = null;
                return false;
            }

            // Completed 或记录不存在：清空本轮让道绑定，继续检查后续挡路空闲车
            ctx.ActiveYieldTaskId = null;
            ctx.ActiveYieldShuttleId = null;
        }

        if (ctx.YieldTriggerCount >= MaxYieldTriggersPerTask)
            return false;

        if (ctx.LastYieldProbeAt.HasValue && now - ctx.LastYieldProbeAt.Value < YieldProbeCooldown)
            return false;

        return true;
    }

    /// <summary>
    /// 校验挡路穿梭车是否满足让道资格，若尚无活跃让道任务则筛选同层安全避让格并创建高优先级 <see cref="TransferTaskType.Yield"/> 任务。
    /// </summary>
    private async Task TryCreateOrBindYieldForBlockerAsync(
        TaskExecutionContext ctx,
        WcsGridTopology topology,
        string blockedShuttleId,
        GridCoord blockedShuttleCoord,
        GridCoord blockedTaskTarget,
        bool blockedTaskIsLoaded,
        IReadOnlySet<GridCoord> blockedTaskPathCells,
        int layer,
        string blockerId,
        DateTimeOffset now,
        HashSet<GridCoord>? preloadedBlockedCargo,
        CancellationToken ct)
    {
        if (ctx.FailedYieldBlockerIds.Contains(blockerId))
            return;

        // 优先内存快检：若该挡路车已有活跃 Yield 任务，直接复用绑定而不触发数据库查询
        var activeYield = _activeTasks.Values.FirstOrDefault(c =>
            c.TaskType == TransferTaskType.Yield
            && string.Equals(c.AssignedShuttleId, blockerId, StringComparison.OrdinalIgnoreCase));
        if (activeYield is not null)
        {
            ctx.ActiveYieldTaskId = activeYield.TaskId;
            ctx.ActiveYieldShuttleId = activeYield.AssignedShuttleId;
            return;
        }

        // 先完成全量内存资格校验（已知穿梭车、在线已报、同层空闲无载货非轿厢、无活跃非让道任务、无移动窗口），
        // 避免阻塞车为 Busy/Charging/载货车时每拍频繁打开 DB Scope
        if (!IsEligibleIdleYieldShuttleInMemory(topology, blockerId, layer, out var blockerState)
            || blockerState?.Position is not GridCoord blockerCoord)
        {
            return;
        }

        // 内存快检通过后再查询数据库：复用已排队/执行中的 Yield，或校验是否已有其他排队/执行中任务
        using (var checkScope = _scopeFactory.CreateScope())
        {
            var checkTaskRepo = checkScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var checkStepRepo = checkScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var queuedTasks = await checkTaskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
            var executingTasks = await checkTaskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
            var activeDbTasks = queuedTasks.Concat(executingTasks).ToList();

            var existingYield = activeDbTasks.FirstOrDefault(t =>
                t.Type == TransferTaskType.Yield
                && string.Equals(t.OrderNo, blockerId, StringComparison.OrdinalIgnoreCase));
            if (existingYield is not null)
            {
                ctx.ActiveYieldTaskId = existingYield.Id;
                ctx.ActiveYieldShuttleId = existingYield.OrderNo ?? blockerState.DeviceId;
                return;
            }

            if (await HasPendingOrExecutingTaskForShuttleAsync(topology, blockerId, activeDbTasks, checkStepRepo, ct))
                return;
        }

        var canonicalBlockerId = blockerState.DeviceId;
        var blockedCargo = preloadedBlockedCargo ?? await LoadBlockedCargoCellsAsync(ct);
        var occupiedCellsByOthersOfBlocker = _reservations.GetOccupiedCellsByOthers(canonicalBlockerId);
        var physicalCellsByOthersOfBlocker = _reservations.GetPhysicalCellsByOthers(canonicalBlockerId);
        var physicalCellsByOthersOfBlockedShuttle = _reservations.GetPhysicalCellsByOthers(blockedShuttleId);
        var occupiedStationsByOthers = _reservations.GetOccupiedChargingStationCoords(canonicalBlockerId);
        var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology);
        var otherShuttlesOnSameLayer = CollectOtherActiveShuttlesOnLayer(topology, layer, canonicalBlockerId);

        var yieldCoord = StandbyAndYieldEvaluator.SelectSafeYieldCoord(
            topology,
            _routePlanner,
            blockerCoord,
            blockedShuttleCoord,
            blockedTaskTarget,
            blockedTaskIsLoaded,
            blockedTaskPathCells,
            occupiedCellsByOthersOfBlocker,
            physicalCellsByOthersOfBlocker,
            physicalCellsByOthersOfBlockedShuttle,
            occupiedStationsByOthers,
            occupiedConveyors,
            otherShuttlesOnSameLayer,
            blockedCargo);

        if (!yieldCoord.HasValue)
        {
            ctx.LastYieldProbeAt = now;
            return;
        }

        var utcNow = BeijingTime.FromDateTimeOffset(now);
        var taskNo = $"YLD-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var sourceCode = WcsGridTopology.FormatLocationCode(blockerCoord.Row, blockerCoord.Column, blockerCoord.Layer);
        var targetCode = WcsGridTopology.FormatLocationCode(yieldCoord.Value.Row, yieldCoord.Value.Column, yieldCoord.Value.Layer);

        TransferTask yieldTask;
        using (var createScope = _scopeFactory.CreateScope())
        {
            var taskRepo = createScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = createScope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = createScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            yieldTask = new TransferTask(
                taskNo,
                TransferTaskType.Yield,
                YieldTaskPriority,
                sourceCode,
                targetCode,
                orderNo: canonicalBlockerId);
            await taskRepo.AddAsync(yieldTask, ct);
            await eventRepo.AddAsync(
                new TaskEvent(
                    ctx.TaskId,
                    TaskEventType.Reroute,
                    $"触发冲突等待，检测到空闲无载货穿梭车 {canonicalBlockerId} 占道，已立即生成让道任务 {taskNo}（{sourceCode} -> {targetCode}）"),
                ct);
            await uow.SaveChangesAsync(ct);
        }

        // 严禁修改或重置 ctx.ResourceWaitSince，确保让道异常时原等待计时器持续正常推进
        ctx.YieldTriggerCount++;
        ctx.ActiveYieldTaskId = yieldTask.Id;
        ctx.ActiveYieldShuttleId = canonicalBlockerId;
        ctx.LastYieldProbeAt = null;
        _pendingLeaveConveyorShuttles.Remove(canonicalBlockerId);
        _clientManager.PostWakeup("YieldTaskCreated");

        _logger.LogInformation(
            "任务 {TaskNo} 触发冲突等待，检测到空闲无载货穿梭车 {BlockerId} 占道，已立即生成让道任务 {YieldTaskNo}（{SourceCode} -> {TargetCode}）",
            ctx.TaskNo, canonicalBlockerId, taskNo, sourceCode, targetCode);
    }

    /// <summary>纯内存快检挡路穿梭车是否满足让道基础资格（在线已上报、同层空闲无载货非轿厢、无活跃任务且无移动窗口）。</summary>
    private bool IsEligibleIdleYieldShuttleInMemory(
        WcsGridTopology topology,
        string blockerId,
        int layer,
        out DeviceRuntimeState? blockerState)
    {
        blockerState = null;
        if (string.IsNullOrWhiteSpace(blockerId))
            return false;

        var isKnownShuttle = topology.GetShuttles()
            .Any(s => string.Equals(s.DeviceId, blockerId, StringComparison.OrdinalIgnoreCase));
        if (!isKnownShuttle)
            return false;

        var state = _stateStore.TryGet(blockerId);
        if (state is null
            || !state.IsConnected
            || !state.HasReported
            || state.State != DeviceRunState.Idle
            || state.IsLoaded
            || state.InHoist
            || state.Position is not GridCoord pos
            || pos.Layer != layer)
        {
            return false;
        }

        if (_activeTasks.Values.Any(c =>
            string.Equals(c.AssignedShuttleId, blockerId, StringComparison.OrdinalIgnoreCase)
            || c.HasInFlightForDevice(blockerId)))
        {
            return false;
        }

        if (_reservations.HasWindowReservation(blockerId))
            return false;

        blockerState = state;
        return true;
    }

    /// <summary>在内存资格校验基础上进一步查询数据库，确认挡路穿梭车不存在排队或执行中的遗留任务。</summary>
    private async Task<bool> IsEligibleIdleYieldShuttleAsync(
        WcsGridTopology topology,
        string blockerId,
        int layer,
        CancellationToken ct)
    {
        if (!IsEligibleIdleYieldShuttleInMemory(topology, blockerId, layer, out _))
            return false;

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();

        var queuedTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        return !await HasPendingOrExecutingTaskForShuttleAsync(
            topology, blockerId, queuedTasks.Concat(executingTasks), stepRepo, ct);
    }

    /// <summary>检查数据库活跃任务表中是否已有定向或最近执行步骤关联到指定穿梭车。</summary>
    private static async Task<bool> HasPendingOrExecutingTaskForShuttleAsync(
        WcsGridTopology topology,
        string blockerId,
        IEnumerable<TransferTask> activeDbTasks,
        ITaskStepRepository stepRepo,
        CancellationToken ct)
    {
        foreach (var task in activeDbTasks)
        {
            if (IsDeviceAuxiliaryTask(task.Type)
                && string.Equals(task.OrderNo, blockerId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var steps = await stepRepo.ListByTaskAsync(task.Id, ct);
            var recentShuttleId = ResolveMostRecentShuttleId(topology, steps);
            if (!string.IsNullOrWhiteSpace(recentShuttleId)
                && string.Equals(recentShuttleId, blockerId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 按优先级派发数据库 <c>Queued</c> 任务：
    /// 依次执行清障/恢复父子串行门禁、过期辅助任务自动取消、入库源输送线可用门禁、
    /// 断点恢复重连保护、空闲/充电可中断选车与 <c>IdleCharge</c> 抢占，最后建上下文并首拍推进。
    /// </summary>
    private async Task DispatchQueuedTasksAsync(DateTimeOffset now, CancellationToken ct)
    {
        var topology = _topology;
        if (topology is null || _recoveryPending)
            return;

        List<TaskExecutionContext> newlyStarted = [];
        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var snapshotRepo = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var queued = await taskRepo.ListDispatchableQueuedAsync(ct);
            if (queued.Count == 0)
                return;

            var busyShuttles = _activeTasks.Values
                .Select(c => c.AssignedShuttleId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var queuedIdleChargeTasksByShuttle = new Dictionary<string, TransferTask>(StringComparer.OrdinalIgnoreCase);
            foreach (var qTask in queued)
            {
                if (qTask.Type == TransferTaskType.IdleCharge
                    && !string.IsNullOrWhiteSpace(qTask.OrderNo)
                    && !_activeTasks.ContainsKey(qTask.Id))
                {
                    queuedIdleChargeTasksByShuttle.TryAdd(qTask.OrderNo, qTask);
                }
            }

            var activeIdleChargeByShuttle = _activeTasks.Values
                .Where(c => c.TaskType == TransferTaskType.IdleCharge)
                .ToDictionary(c => c.AssignedShuttleId, StringComparer.OrdinalIgnoreCase);

            var preemptableIdleChargeTasksByShuttle = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var deferredIdleChargeShuttles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (sId, qIdle) in queuedIdleChargeTasksByShuttle)
            {
                if (!busyShuttles.Contains(sId)
                    && !activeIdleChargeByShuttle.ContainsKey(sId)
                    && _stateStore.TryGet(sId) is { State: DeviceRunState.Idle, InHoist: false })
                {
                    preemptableIdleChargeTasksByShuttle[sId] = qIdle.Id;
                }
            }
            foreach (var (sId, aIdle) in activeIdleChargeByShuttle)
            {
                preemptableIdleChargeTasksByShuttle[sId] = aIdle.TaskId;
                if (!CanCancelIdleChargeNow(aIdle))
                    deferredIdleChargeShuttles.Add(sId);
            }

            var cancelledIdleChargeTaskIds = new HashSet<long>();
            var preemptedThisTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
            var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);

            var hasAnyHealthyShuttle = topology.GetShuttles()
                .Select(s => _stateStore.TryGet(s.DeviceId))
                .Any(st => st is not null
                    && st.IsConnected
                    && st.HasReported
                    && st.State is not (DeviceRunState.Fault or DeviceRunState.Offline)
                    && (_batteryScheduler.EvaluateWorkEligibility(
                            st, _batteryScheduler.ResolvePolicy(st.DeviceId, globalPolicy, perDevice))
                        != ShuttleWorkEligibility.Unavailable
                        || preemptableIdleChargeTasksByShuttle.ContainsKey(st.DeviceId)));

            var claimedInboundConveyors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var siblingsByParent = new Dictionary<long, IReadOnlyList<TransferTask>>();

            foreach (var task in queued)
            {
                if (_activeTasks.ContainsKey(task.Id) || cancelledIdleChargeTaskIds.Contains(task.Id))
                    continue;

                // 同父任务的清障（由外到里）与恢复（由里到外）子任务严格按 Id 串行派单：
                // 必须等待同类型所有前序子任务全部 Completed 且退出活跃执行表后才允许派发下一子任务
                if (task.ParentTaskId.HasValue
                    && task.Type is TransferTaskType.Clearance or TransferTaskType.Restore)
                {
                    if (!siblingsByParent.TryGetValue(task.ParentTaskId.Value, out var siblings))
                    {
                        siblings = await taskRepo.ListChildrenAsync(task.ParentTaskId.Value, ct);
                        siblingsByParent[task.ParentTaskId.Value] = siblings;
                    }

                    var hasIncompletePredecessor = siblings.Any(s =>
                        s.Type == task.Type
                        && s.Id < task.Id
                        && (s.Status != TransferTaskStatus.Completed || _activeTasks.ContainsKey(s.Id)));
                    if (hasIncompletePredecessor)
                        continue;
                }

                var steps = await stepRepo.ListByTaskAsync(task.Id, ct);
                var nextSegmentIndex = steps.Count > 0 ? steps.Max(s => s.SegmentIndex) + 1 : 0;
                var priorShuttleId = ResolveMostRecentShuttleId(topology, steps);

                // 过期辅助任务自检：若未曾执行的 LeaveConveyor / Yield 定向车已离开原输送线或原占道格
                // （例如被更高优先级任务抢先派走或已移位），直接取消该过期任务，避免回拉旧待命格或跨层触发 NO_ROUTE
                if (string.IsNullOrWhiteSpace(priorShuttleId)
                    && task.Type is TransferTaskType.LeaveConveyor or TransferTaskType.Yield
                    && !string.IsNullOrWhiteSpace(task.OrderNo))
                {
                    var auxState = _stateStore.TryGet(task.OrderNo);
                    if (auxState is { IsConnected: true, HasReported: true })
                    {
                        string? staleCancelReason = null;
                        if (task.Type == TransferTaskType.LeaveConveyor)
                        {
                            if (auxState.InHoist)
                            {
                                staleCancelReason = "ALREADY_LEFT_CONVEYOR";
                            }
                            else if (auxState.Position is GridCoord pos)
                            {
                                var conv = topology.TryGetConveyorAt(pos);
                                var stillOnSourceConveyor = conv is not null
                                    && string.Equals(conv.DeviceId, task.SourceCode?.Trim(), StringComparison.OrdinalIgnoreCase);
                                if (!stillOnSourceConveyor)
                                    staleCancelReason = "ALREADY_LEFT_CONVEYOR";
                            }
                        }
                        else if (task.Type == TransferTaskType.Yield
                            && !string.IsNullOrWhiteSpace(task.SourceCode)
                            && topology.TryResolveCode(task.SourceCode, out var yieldSrcCoord))
                        {
                            if (auxState.InHoist || (auxState.Position is GridCoord pos && pos != yieldSrcCoord))
                                staleCancelReason = "ALREADY_MOVED";
                        }

                        if (staleCancelReason is not null)
                        {
                            task.Cancel(staleCancelReason);
                            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
                            _pendingLeaveConveyorShuttles.Remove(auxState.DeviceId);
                            _notifiedConveyorStandbyUnavailable.Remove(auxState.DeviceId);
                            await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
                                task.Id,
                                task.TaskNo,
                                task.Type,
                                TransferTaskStatus.Cancelled,
                                staleCancelReason,
                                BeijingTime.FromDateTimeOffset(now)), ct);
                            _logger.LogInformation(
                                "排队中的辅助任务 {TaskNo}（{TaskType}，穿梭车 {ShuttleId}）因目标车已离开原位 {SourceCode} 已自动取消：{Reason}",
                                task.TaskNo, task.Type, auxState.DeviceId, task.SourceCode, staleCancelReason);
                            continue;
                        }
                    }
                }

                // 新入库任务：源输送线尚未空闲可用时保持 Queued 不提前选车，确保任务真正开始时才绑定穿梭车
                string? inboundSourceConveyorId = null;
                if (task.Type == TransferTaskType.Inbound && string.IsNullOrWhiteSpace(priorShuttleId))
                {
                    var sourceCode = task.SourceCode?.Trim();
                    if (!string.IsNullOrWhiteSpace(sourceCode))
                    {
                        inboundSourceConveyorId = topology.GetConveyors()
                            .FirstOrDefault(c => string.Equals(c.DeviceId, sourceCode, StringComparison.OrdinalIgnoreCase))
                            ?.DeviceId;
                    }

                    if (inboundSourceConveyorId is not null)
                    {
                        var convState = _stateStore.TryGet(inboundSourceConveyorId);
                        var conveyorBusyOrUnavailable = claimedInboundConveyors.Contains(inboundSourceConveyorId)
                            || _reservations.IsConveyorPortOccupied(inboundSourceConveyorId, excludeTaskId: task.Id)
                            || convState is null
                            || !convState.IsConnected
                            || convState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy
                            || convState.IsLoaded
                            || HasLoadedShuttleAtConveyor(topology, inboundSourceConveyorId, out _)
                            || _activeTasks.Values.Any(c =>
                                c.HasInFlightForDevice(inboundSourceConveyorId)
                                || string.Equals(c.HeldConveyorId, inboundSourceConveyorId, StringComparison.OrdinalIgnoreCase));
                        if (conveyorBusyOrUnavailable)
                            continue;
                    }
                }

                string? shuttleId = null;
                IReadOnlyList<ExecutionStage>? stages = null;
                ShuttleSelectionResult? selection = null;
                TransferTask? pendingQueuedIdleCancel = null;
                TaskExecutionContext? pendingActiveIdleCancel = null;

                if (!string.IsNullOrWhiteSpace(priorShuttleId))
                {
                    var priorState = _stateStore.TryGet(priorShuttleId);
                    if (priorState is null || !priorState.HasReported)
                    {
                        var persisted = await snapshotRepo.GetAsync(priorShuttleId, ct);
                        if (persisted is { IsLoaded: true } or { InHoist: true })
                        {
                            // 持久化快照表明原穿梭车重启前处于载货或在轿厢状态，必须等待其重连实报后再恢复，严禁误派他车
                            continue;
                        }
                    }

                    if (priorState is { IsLoaded: true } or { InHoist: true })
                    {
                        if (busyShuttles.Contains(priorShuttleId)
                            || !priorState.IsConnected
                            || !priorState.HasReported
                            || priorState.Position is null
                            || priorState.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
                        {
                            continue;
                        }

                        shuttleId = priorShuttleId;
                        stages = _orchestrator.BuildStagesForRecovery(topology, task, shuttleId, blockedCargo, steps);
                    }
                    else if (!busyShuttles.Contains(priorShuttleId)
                        && priorState is
                        {
                            IsConnected: true,
                            HasReported: true,
                            Position: not null,
                            State: not (DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
                        })
                    {
                        var policy = _batteryScheduler.ResolvePolicy(priorShuttleId, globalPolicy, perDevice);
                        if (_batteryScheduler.CanAcceptNewWork(priorState, policy))
                        {
                            shuttleId = priorShuttleId;
                            stages = _orchestrator.BuildStagesForRecovery(topology, task, shuttleId, blockedCargo, steps);
                        }
                    }
                }

                if (shuttleId is null)
                {
                    selection = _orchestrator.SelectShuttleCandidateForTask(
                        topology,
                        task,
                        busyShuttles,
                        blockedCargo,
                        globalPolicy,
                        perDevice,
                        _batteryScheduler.EvaluateWorkEligibility,
                        preemptableIdleChargeTasksByShuttle,
                        deferredIdleChargeShuttles);

                    if (selection is null)
                    {
                        if (!IsDeviceAuxiliaryTask(task.Type)
                            && !hasAnyHealthyShuttle
                            && _stateStore.AreAllConnectedDevicesReported()
                            && now - _lastBatteryWarnAt >= TimeSpan.FromSeconds(10)
                            && _notifiedLowBatteryTasks.Add(task.TaskNo))
                        {
                            _lastBatteryWarnAt = now;
                            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
                            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                            await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.ReservationWait, "全部可用穿梭车电量不足或离线，任务等待"), ct);
                            await uow.SaveChangesAsync(ct);
                            await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                                task.Id, task.TaskNo, "ALL_SHUTTLES", "BATTERY_LOW", 0, BeijingTime.FromDateTimeOffset(now)), ct);
                        }
                        continue;
                    }

                    if (selection.Tier == ShuttleSelectionTier.IdleChargeEnRoute)
                    {
                        if (queuedIdleChargeTasksByShuttle.TryGetValue(selection.ShuttleId, out var queuedIdleTask)
                            && (!selection.PreemptTaskId.HasValue || queuedIdleTask.Id == selection.PreemptTaskId.Value))
                        {
                            pendingQueuedIdleCancel = queuedIdleTask;
                        }
                        else if (activeIdleChargeByShuttle.TryGetValue(selection.ShuttleId, out var activeIdleCtx))
                        {
                            if (preemptedThisTick.Contains(selection.ShuttleId))
                                continue;

                            if (CanCancelIdleChargeNow(activeIdleCtx))
                            {
                                pendingActiveIdleCancel = activeIdleCtx;
                            }
                            else
                            {
                                // 已有活跃任务的闲时补电车若尚不能立刻安全取消，标为延迟抢占等待乘梯完成后再接新单
                                activeIdleCtx.PreemptRequested = true;
                                activeIdleCtx.PreemptReason = "PREEMPTED_BY_TASK";
                                preemptedThisTick.Add(selection.ShuttleId);
                                preemptableIdleChargeTasksByShuttle.Remove(selection.ShuttleId);
                                deferredIdleChargeShuttles.Remove(selection.ShuttleId);
                                continue;
                            }
                        }
                    }

                    shuttleId = selection.ShuttleId;
                    stages = _orchestrator.BuildStagesForNewTask(topology, task, shuttleId, blockedCargo);
                }

                if (stages is null)
                {
                    await MarkTaskFailedDirectAsync(scope.ServiceProvider, task, "NO_ROUTE", ct, shuttleId);
                    continue;
                }

                if (stages.Count > 0
                    && stages[0] is ConveyorTransferStage { IsInbound: true } firstInboundConveyor
                    && HasLoadedShuttleAtConveyor(topology, firstInboundConveyor.ConveyorId, out _))
                {
                    continue;
                }

                if (pendingActiveIdleCancel is not null)
                {
                    pendingActiveIdleCancel.PreemptRequested = true;
                    pendingActiveIdleCancel.PreemptReason = "PREEMPTED_BY_TASK";
                    await CancelIdleChargeTaskAsync(pendingActiveIdleCancel, "PREEMPTED_BY_TASK", ct);
                    activeIdleChargeByShuttle.Remove(shuttleId);
                    busyShuttles.Remove(shuttleId);
                    preemptableIdleChargeTasksByShuttle.Remove(shuttleId);
                    deferredIdleChargeShuttles.Remove(shuttleId);
                }

                if (pendingQueuedIdleCancel is not null)
                {
                    if (pendingQueuedIdleCancel.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing)
                    {
                        pendingQueuedIdleCancel.Cancel("PREEMPTED_BY_TASK");
                    }

                    cancelledIdleChargeTaskIds.Add(pendingQueuedIdleCancel.Id);
                    queuedIdleChargeTasksByShuttle.Remove(shuttleId);
                    preemptableIdleChargeTasksByShuttle.Remove(shuttleId);
                    deferredIdleChargeShuttles.Remove(shuttleId);
                    _shuttleIdleSince.Remove(shuttleId);
                }

                // 若选中可中断充电车辆，必须先成功下发停止充电指令才允许任务启动，失败则留队下拍重试
                if (selection?.Tier == ShuttleSelectionTier.InterruptibleCharging)
                {
                    if (!await _clientManager.SendStopChargingAsync(shuttleId, ct))
                    {
                        _logger.LogWarning(
                            "向穿梭车 {ShuttleId} 发送停止充电指令失败，任务 {TaskNo} 保持排队等待重试",
                            shuttleId, task.TaskNo);
                        continue;
                    }

                    _logger.LogInformation(
                        "穿梭车 {ShuttleId} 充电中电量满足可中断阈值，已发送停止充电并改派任务 {TaskNo}",
                        shuttleId, task.TaskNo);
                }

                if (task.Type is not (TransferTaskType.Charge or TransferTaskType.IdleCharge))
                {
                    _reservations.ReleaseChargingStationsForDevice(shuttleId);
                }

                _shuttleIdleSince.Remove(shuttleId);
                task.Start();
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);

                if (pendingQueuedIdleCancel is not null)
                {
                    await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
                        pendingQueuedIdleCancel.Id,
                        pendingQueuedIdleCancel.TaskNo,
                        pendingQueuedIdleCancel.Type,
                        TransferTaskStatus.Cancelled,
                        "PREEMPTED_BY_TASK",
                        BeijingTime.FromDateTimeOffset(now)), ct);
                    _logger.LogInformation(
                        "排队中的闲时补电任务 {IdleTaskNo}（穿梭车 {ShuttleId}）已被业务任务 {TaskNo} 抢占取消",
                        pendingQueuedIdleCancel.TaskNo, shuttleId, task.TaskNo);
                }

                if (inboundSourceConveyorId is not null)
                    claimedInboundConveyors.Add(inboundSourceConveyorId);

                // 业务任务或人工新派辅助任务启动后解除对应的自动抑制标记，允许后续恢复自动策略评估
                _notifiedLowBatteryTasks.Remove(task.TaskNo);
                _pendingLeaveConveyorShuttles.Remove(shuttleId);
                _notifiedConveyorStandbyUnavailable.Remove(shuttleId);
                if (task.Type == TransferTaskType.LeaveConveyor)
                    _suppressedAutoLeaveConveyorShuttles.Remove(shuttleId);
                if (IsDeviceAuxiliaryTask(task.Type))
                    _suppressedAutoBatteryTasks.Remove((NormalizeDeviceKey(shuttleId), task.Type));
                else
                {
                    _suppressedAutoBatteryTasks.RemoveWhere(k => string.Equals(k.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase));
                    _suppressedAutoLeaveConveyorShuttles.Remove(shuttleId);
                }
                busyShuttles.Add(shuttleId);
                queuedIdleChargeTasksByShuttle.Remove(shuttleId);
                preemptableIdleChargeTasksByShuttle.Remove(shuttleId);
                deferredIdleChargeShuttles.Remove(shuttleId);
                var ctx = new TaskExecutionContext(task.Id, task.TaskNo, task.Type, shuttleId, stages)
                {
                    NextSegmentIndex = nextSegmentIndex,
                    RerouteCount = task.RerouteCount,
                };
                if (!string.IsNullOrWhiteSpace(priorShuttleId))
                    RestoreRecoveredConveyorPortLock(task, stages, ctx);
                _activeTasks[task.Id] = ctx;
                Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
                newlyStarted.Add(ctx);
            }
        }

        foreach (var ctx in newlyStarted)
        {
            await AdvanceTaskAsync(ctx, now, ct);
        }
    }

    /// <summary>评估全部穿梭车电量与连续空闲状态，按策略自动生成低电量充电、闲时补电或充满离桩任务。</summary>
    private async Task EvaluateBatteryPoliciesAsync(CancellationToken ct)
    {
        var topology = _topology;
        if (topology is null || _recoveryPending)
            return;

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var now = _timeProvider.GetUtcNow();
        var utcNow = BeijingTime.FromDateTimeOffset(now);
        var queuedTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        var queuedAndExec = queuedTasks.Concat(executingTasks).ToList();
        var hasQueuedBusinessTasks = queuedTasks.Any(t => !IsDeviceAuxiliaryTask(t.Type));

        // 正在执行或排队的设备定向辅助任务（充离桩、驶离输送线、空闲让道）占用穿梭车，避免自动充电策略冲突派发
        var activeAuxiliaryTaskShuttles = queuedAndExec
            .Where(t => t.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing
                && IsDeviceAuxiliaryTask(t.Type)
                && !string.IsNullOrWhiteSpace(t.OrderNo))
            .Select(t => t.OrderNo!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var reservedChargeTargetCoords = new HashSet<GridCoord>();
        foreach (var task in queuedAndExec)
        {
            if (task.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing
                && task.Type is TransferTaskType.Charge or TransferTaskType.IdleCharge
                && !string.IsNullOrWhiteSpace(task.TargetCode)
                && topology.TryResolveCode(task.TargetCode, out var targetCoord))
            {
                reservedChargeTargetCoords.Add(targetCoord);
            }
        }

        var busyShuttles = _activeTasks.Values
            .Select(c => c.AssignedShuttleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        UpdateShuttleIdleTimers(topology, now, busyShuttles, activeAuxiliaryTaskShuttles);

        var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);
        ClearResolvedBatterySuppressions(topology, globalPolicy, perDevice);
        var activeChargeShuttles = new HashSet<string>(activeAuxiliaryTaskShuttles, StringComparer.OrdinalIgnoreCase);
        foreach (var suppressed in _suppressedAutoBatteryTasks)
        {
            // 若闲时补电曾被抑制但电量继续跌破低电量硬阈值，仍允许放行升级触发常规 Charge
            if (suppressed.Type == TransferTaskType.IdleCharge)
            {
                var st = _stateStore.TryGet(suppressed.DeviceId);
                var pol = _batteryScheduler.ResolvePolicy(suppressed.DeviceId, globalPolicy, perDevice);
                if (st?.BatteryLevel is double lvl && lvl < pol.LowBatteryThreshold)
                    continue;
            }
            activeChargeShuttles.Add(suppressed.DeviceId);
        }

        var actions = _batteryScheduler.EvaluateShuttles(
            topology,
            globalPolicy,
            perDevice,
            busyShuttles,
            activeChargeShuttles,
            reservedChargeTargetCoords,
            _shuttleIdleSince,
            now,
            hasQueuedBusinessTasks);

        var createdAnyTask = false;
        foreach (var action in actions)
        {
            switch (action)
            {
                case CreateChargeTaskAction charge:
                {
                    if (_suppressedAutoBatteryTasks.Contains((NormalizeDeviceKey(charge.DeviceId), TransferTaskType.Charge)))
                        break;

                    _pendingLeaveConveyorShuttles.Remove(charge.DeviceId);
                    _notifiedConveyorStandbyUnavailable.Remove(charge.DeviceId);
                    var taskNo = $"CHG-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                    var task = new TransferTask(
                        taskNo, TransferTaskType.Charge, charge.Priority,
                        charge.SourceCode, charge.TargetStationCode, orderNo: charge.DeviceId);
                    await taskRepo.AddAsync(task, ct);
                    await uow.SaveChangesAsync(ct);
                    createdAnyTask = true;
                    _logger.LogInformation("穿梭车 {DeviceId} 电量低于阈值，已生成自动充电任务 {TaskNo}", charge.DeviceId, taskNo);
                    break;
                }

                case CreateIdleChargeTaskAction idleCharge:
                {
                    if (_suppressedAutoBatteryTasks.Contains((NormalizeDeviceKey(idleCharge.DeviceId), TransferTaskType.IdleCharge)))
                        break;

                    _pendingLeaveConveyorShuttles.Remove(idleCharge.DeviceId);
                    _notifiedConveyorStandbyUnavailable.Remove(idleCharge.DeviceId);
                    var taskNo = $"ICH-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                    var task = new TransferTask(
                        taskNo, TransferTaskType.IdleCharge, idleCharge.Priority,
                        idleCharge.SourceCode, idleCharge.TargetStationCode, orderNo: idleCharge.DeviceId);
                    await taskRepo.AddAsync(task, ct);
                    await uow.SaveChangesAsync(ct);
                    createdAnyTask = true;
                    _logger.LogInformation("穿梭车 {DeviceId} 连续空闲且电量低于闲时补电阈值，已生成闲时补电任务 {TaskNo} -> {Station}",
                        idleCharge.DeviceId, taskNo, idleCharge.TargetStationCode);
                    break;
                }

                case CreateLeaveChargerTaskAction leave:
                {
                    if (_suppressedAutoBatteryTasks.Contains((NormalizeDeviceKey(leave.DeviceId), TransferTaskType.LeaveCharger)))
                        break;

                    _notifiedStandbyUnavailable.Remove(leave.DeviceId);
                    var taskNo = $"LCH-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                    var task = new TransferTask(
                        taskNo, TransferTaskType.LeaveCharger, leave.Priority,
                        leave.SourceStationCode, leave.TargetStandbyCode, orderNo: leave.DeviceId);
                    await taskRepo.AddAsync(task, ct);
                    await uow.SaveChangesAsync(ct);
                    createdAnyTask = true;
                    _logger.LogInformation("穿梭车 {DeviceId} 充满电，已生成离桩任务 {TaskNo} -> {Standby}",
                        leave.DeviceId, taskNo, leave.TargetStandbyCode);
                    break;
                }

                case StandbyUnavailableAction waitStandby:
                {
                    if (_notifiedStandbyUnavailable.Add(waitStandby.DeviceId))
                    {
                        _logger.LogWarning("穿梭车 {DeviceId} 充满但第 {Layer} 层暂无可用待命格，原地等待重试",
                            waitStandby.DeviceId, waitStandby.Layer);
                    }
                    break;
                }
            }
        }

        if (createdAnyTask)
            _clientManager.PostWakeup("BatteryPolicy");
    }

    /// <summary>若指定穿梭车当前停留在输送线格且不在轿厢内，登记为待自动驶离输送线候选。</summary>
    private void MarkShuttlePendingLeaveConveyorIfAtConveyor(string shuttleId)
    {
        var topology = _topology;
        if (topology is null || string.IsNullOrWhiteSpace(shuttleId))
            return;

        var st = _stateStore.TryGet(shuttleId);
        if (st is { IsConnected: true, HasReported: true, InHoist: false, Position: GridCoord pos }
            && topology.TryGetConveyorAt(pos) is not null)
        {
            _pendingLeaveConveyorShuttles.Add(st.DeviceId);
        }
    }

    /// <summary>收集指定层上除排除车辆外所有在线且不在轿厢内的穿梭车当前坐标，供让道与离输送线避让评估使用。</summary>
    private HashSet<GridCoord> CollectOtherActiveShuttlesOnLayer(
        WcsGridTopology topology,
        int layer,
        string excludeShuttleId)
    {
        var coords = new HashSet<GridCoord>();
        foreach (var shuttle in topology.GetShuttles())
        {
            if (string.Equals(shuttle.DeviceId, excludeShuttleId, StringComparison.OrdinalIgnoreCase))
                continue;

            var st = _stateStore.TryGet(shuttle.DeviceId);
            if (st is { IsConnected: true, HasReported: true, InHoist: false, Position: GridCoord pos }
                && st.State is not (DeviceRunState.Fault or DeviceRunState.Offline)
                && pos.Layer == layer)
            {
                coords.Add(pos);
            }
        }

        return coords;
    }

    /// <summary>为出库完结后停留在输送线上的空闲空载穿梭车筛选不阻断输送线的安全待命格并生成 <c>LeaveConveyor</c> 任务。</summary>
    private async Task EvaluateConveyorLeaveAsync(CancellationToken ct)
    {
        var topology = _topology;
        if (topology is null || _recoveryPending || _pendingLeaveConveyorShuttles.Count == 0)
            return;

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var queuedTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Queued, null, 200, ct);
        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        var busyOrAuxShuttles = _activeTasks.Values
            .Select(c => c.AssignedShuttleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var t in queuedTasks.Concat(executingTasks))
        {
            if (IsDeviceAuxiliaryTask(t.Type) && !string.IsNullOrWhiteSpace(t.OrderNo))
                busyOrAuxShuttles.Add(t.OrderNo);
        }

        var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
        var claimedStandbyThisTick = new HashSet<GridCoord>();
        var utcNow = BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow());
        var createdAny = false;

        foreach (var shuttleId in _pendingLeaveConveyorShuttles.ToArray())
        {
            if (busyOrAuxShuttles.Contains(shuttleId) || _suppressedAutoLeaveConveyorShuttles.Contains(shuttleId))
                continue;

            var state = _stateStore.TryGet(shuttleId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is not GridCoord pos)
                continue;

            var conveyor = topology.TryGetConveyorAt(pos);
            if (conveyor is null || state.InHoist || state.IsLoaded || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
            {
                _pendingLeaveConveyorShuttles.Remove(shuttleId);
                _notifiedConveyorStandbyUnavailable.Remove(shuttleId);
                continue;
            }

            if (state.State != DeviceRunState.Idle)
                continue;

            var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
            var physicalByOthers = _reservations.GetPhysicalCellsByOthers(shuttleId);
            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
            var occupiedConveyors = _reservations.GetOccupiedConveyorCoords(topology);
            occupiedConveyors.Remove(pos);

            var otherShuttlesOnSameLayer = CollectOtherActiveShuttlesOnLayer(topology, pos.Layer, shuttleId);
            var standbyCoord = StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord(
                topology,
                _routePlanner,
                pos,
                occupiedByOthers,
                physicalByOthers,
                occupiedStations,
                occupiedConveyors,
                claimedStandbyThisTick,
                otherShuttlesOnSameLayer,
                blockedCargo);

            if (!standbyCoord.HasValue)
            {
                if (_notifiedConveyorStandbyUnavailable.Add(shuttleId))
                {
                    _logger.LogWarning(
                        "穿梭车 {DeviceId} 完成出库停留在输送线 {ConveyorId}，第 {Layer} 层暂无不阻断输送线的安全待命格，原地等待重试",
                        shuttleId, conveyor.DeviceId, pos.Layer);
                }
                continue;
            }

            var standbyCode = WcsGridTopology.FormatLocationCode(
                standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
            var taskNo = $"LCV-{utcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var task = new TransferTask(
                taskNo,
                TransferTaskType.LeaveConveyor,
                LeaveConveyorTaskPriority,
                conveyor.DeviceId,
                standbyCode,
                orderNo: shuttleId);
            await taskRepo.AddAsync(task, ct);
            await uow.SaveChangesAsync(ct);

            claimedStandbyThisTick.Add(standbyCoord.Value);
            _notifiedConveyorStandbyUnavailable.Remove(shuttleId);
            _pendingLeaveConveyorShuttles.Remove(shuttleId);
            createdAny = true;

            _logger.LogInformation(
                "穿梭车 {DeviceId} 完成出库任务，已生成驶离输送线任务 {TaskNo}：{ConveyorId} -> {StandbyCode}",
                shuttleId, taskNo, conveyor.DeviceId, standbyCode);
        }

        if (createdAny)
            _clientManager.PostWakeup("ConveyorLeave");
    }

    /// <summary>刷新每台穿梭车在非充电位上的连续空闲起始时间戳，供闲时补电阈值计时。</summary>
    private void UpdateShuttleIdleTimers(
        WcsGridTopology topology,
        DateTimeOffset now,
        IReadOnlySet<string> busyShuttles,
        IReadOnlySet<string> activeBatteryTaskShuttles)
    {
        var knownShuttles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shuttle in topology.GetShuttles())
        {
            knownShuttles.Add(shuttle.DeviceId);
            var state = _stateStore.TryGet(shuttle.DeviceId);
            var isContinuouslyIdleOffCharger = state is { IsConnected: true, HasReported: true, Position: GridCoord pos }
                && state.State == DeviceRunState.Idle
                && !state.InHoist
                && !state.IsLoaded
                && !busyShuttles.Contains(shuttle.DeviceId)
                && !activeBatteryTaskShuttles.Contains(shuttle.DeviceId)
                && topology.TryGetChargingStationAt(pos) is null;

            if (isContinuouslyIdleOffCharger)
            {
                _shuttleIdleSince.TryAdd(shuttle.DeviceId, now);
            }
            else
            {
                _shuttleIdleSince.Remove(shuttle.DeviceId);
            }
        }

        foreach (var staleKey in _shuttleIdleSince.Keys.Where(k => !knownShuttles.Contains(k)).ToArray())
        {
            _shuttleIdleSince.Remove(staleKey);
        }
    }

    /// <summary>持久化新建 <see cref="TaskStep"/> 获取自增主键构造关联标识，下发设备指令并登记在途步骤。</summary>
    private async Task DispatchStepAsync(
        TaskExecutionContext ctx,
        string deviceId,
        string command,
        object args,
        string? resourceKey,
        GridCoord? fromCoord,
        GridCoord? toCoord,
        CancellationToken ct)
    {
        var argsJson = JsonSerializer.Serialize(args, ProtocolJson.Options);
        var segmentIndex = ctx.NextSegmentIndex++;

        // 先落库生成自增 stepId 以保证 correlationId 唯一且断线/失败时有步骤记录可回溯
        long stepId;
        using (var scope = _scopeFactory.CreateScope())
        {
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var step = new TaskStep(
                ctx.TaskId,
                deviceId,
                command,
                argsJson,
                segmentIndex,
                resourceKey,
                fromCoord?.Row,
                fromCoord?.Column,
                fromCoord?.Layer,
                toCoord?.Row,
                toCoord?.Column,
                toCoord?.Layer);
            step.Dispatch();
            await stepRepo.AddAsync(step, ct);
            await uow.SaveChangesAsync(ct);
            stepId = step.Id;
        }

        var correlationId = $"step-{stepId}";
        var dispatchedAt = _timeProvider.GetUtcNow();
        var inFlight = new InFlightStep(stepId, deviceId, correlationId, command, dispatchedAt);
        // 先登记在途步骤再判发送失败，确保 FailStepAndTaskAsync 能统一将本步骤标为 Failed
        var sent = await _clientManager.SendTaskRequestAsync(deviceId, correlationId, command, args, ct);
        ctx.AddInFlight(inFlight);
        if (!sent)
        {
            await FailStepAndTaskAsync(ctx, "DEVICE_OFFLINE", $"下发指令时设备 {deviceId} 已离线", ct);
            return;
        }

        await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
            stepId, deviceId, command, TaskStepStatus.Dispatching, segmentIndex,
            BeijingTime.FromDateTimeOffset(dispatchedAt)), ct);
    }

    /// <summary>完成活跃任务：释放多余窗口与残余输送线锁、在充电站保留桩锁、持久化完结并触发 WMS 回调与通知。</summary>
    private async Task CompleteActiveTaskAsync(TaskExecutionContext ctx, CancellationToken ct)
    {
        _activeTasks.Remove(ctx.TaskId);
        Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
        _notifiedLowBatteryTasks.Remove(ctx.TaskNo);

        var st = _stateStore.TryGet(ctx.AssignedShuttleId);
        if (st is { InHoist: false, Position: GridCoord finalCoord })
            _reservations.ReleaseUnusedWindow(ctx.AssignedShuttleId, finalCoord);

        if (ctx.TaskType is TransferTaskType.Charge or TransferTaskType.IdleCharge
            && st?.Position is GridCoord stationCoord)
        {
            _reservations.TryAcquireChargingStation(ctx.AssignedShuttleId, ctx.TaskId, stationCoord, out _);
        }

        // 防御性清理：若任务正常完成时仍残留未释放的输送线口独占锁，在此兜底释放
        if (!string.IsNullOrWhiteSpace(ctx.HeldConveyorId))
        {
            _reservations.ReleaseConveyorPort(ctx.HeldConveyorId.Trim(), ctx.TaskId);
            ctx.HeldConveyorId = null;
        }

        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null && task.Status == TransferTaskStatus.Executing)
            {
                task.Complete();
                await uow.SaveChangesAsync(ct);
            }

            await callback.OnTaskCompletedAsync(ctx.TaskId, ct);
        }

        await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Completed,
            null, BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);

        if (ctx.TaskType == TransferTaskType.Outbound)
            MarkShuttlePendingLeaveConveyorIfAtConveyor(ctx.AssignedShuttleId);
    }

    /// <summary>安全取消被业务任务抢占的闲时补电任务，按当前物理位置清理窗口/提升机/充电站锁并通知监控。</summary>
    private async Task CancelIdleChargeTaskAsync(
        TaskExecutionContext ctx,
        string reason,
        CancellationToken ct)
    {
        _activeTasks.Remove(ctx.TaskId);
        Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
        _notifiedLowBatteryTasks.Remove(ctx.TaskNo);
        _shuttleIdleSince.Remove(ctx.AssignedShuttleId);

        var st = _stateStore.TryGet(ctx.AssignedShuttleId);
        var keepCoordOnRelease = st is { InHoist: false, State: not (DeviceRunState.Fault or DeviceRunState.Offline) }
            ? st.Position
            : null;

        if (keepCoordOnRelease.HasValue)
            _reservations.ReleaseUnusedWindow(ctx.AssignedShuttleId, keepCoordOnRelease.Value);
        else if (st is { State: DeviceRunState.Fault or DeviceRunState.Offline } || st?.Position is null)
            _reservations.ReleaseAllForDevice(ctx.AssignedShuttleId);
        else if (st.InHoist)
            _reservations.ReleasePhysicalCell(ctx.AssignedShuttleId);

        if (ctx.CurrentStage is HoistTransferStage hoist)
        {
            _reservations.ReleaseHoistShaft(hoist.HoistId, expectedTaskId: ctx.TaskId);
            _reservations.ReleaseHoistTransfer(
                hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, keepCoordOnRelease);
        }
        else if (ctx.CurrentStage is ShuttleExitHoistStage exitStage)
        {
            _reservations.ReleaseHoistTransfer(
                exitStage.ShuttleId, exitStage.HoistId, exitStage.ExitCoord.Layer, keepCoordOnRelease);
        }
        else if (ctx.CurrentStage is LiftMoveStage lift)
        {
            _reservations.ReleaseHoistShaft(lift.HoistId, expectedTaskId: ctx.TaskId);
        }

        if (st is { InHoist: true } && !string.IsNullOrWhiteSpace(st.HoistId))
            _reservations.ReserveHoistCabin(ctx.AssignedShuttleId, st.HoistId, null);
        else
            _reservations.ReleaseHoistCabinsForShuttle(ctx.AssignedShuttleId);

        _reservations.ReleaseChargingStationsForDevice(ctx.AssignedShuttleId);

        if (!string.IsNullOrWhiteSpace(ctx.HeldConveyorId))
        {
            _reservations.ReleaseConveyorPort(ctx.HeldConveyorId, ctx.TaskId);
            ctx.HeldConveyorId = null;
        }

        var effectiveReason = string.IsNullOrWhiteSpace(reason) ? "PREEMPTED_BY_TASK" : reason.Trim();
        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null && task.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing)
            {
                task.Cancel(effectiveReason);
                await uow.SaveChangesAsync(ct);
            }
        }

        await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
            ctx.TaskId,
            ctx.TaskNo,
            ctx.TaskType,
            TransferTaskStatus.Cancelled,
            effectiveReason,
            BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);

        _logger.LogInformation("闲时补电任务 {TaskNo}（穿梭车 {ShuttleId}）已被取消：{Reason}",
            ctx.TaskNo, ctx.AssignedShuttleId, effectiveReason);
    }

    /// <summary>将当前在途步骤及任务统一标为失败，按设备实际状态释放/保留空间锁，对自动辅助任务登记防重刷抑制并回调 WMS。</summary>
    private async Task FailStepAndTaskAsync(
        TaskExecutionContext ctx,
        string errorCode,
        string detail,
        CancellationToken ct)
    {
        _activeTasks.Remove(ctx.TaskId);
        Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
        _notifiedLowBatteryTasks.Remove(ctx.TaskNo);
        SuppressAutoBatteryTask(ctx.AssignedShuttleId, ctx.TaskType, errorCode);

        // 释放未用窗口与提升机资源，保留/清理异常车物理占位
        var st = _stateStore.TryGet(ctx.AssignedShuttleId);
        if (st is { State: DeviceRunState.Fault or DeviceRunState.Offline } || st?.Position is null)
            _reservations.ReleaseAllForDevice(ctx.AssignedShuttleId);
        else if (st.InHoist)
            _reservations.ReleasePhysicalCell(ctx.AssignedShuttleId);
        else
            _reservations.ReleaseUnusedWindow(ctx.AssignedShuttleId, st.Position.Value);

        var keepCoordOnRelease = st is { InHoist: false, State: not (DeviceRunState.Fault or DeviceRunState.Offline) }
            ? st.Position
            : null;

        if (ctx.CurrentStage is HoistTransferStage hoist)
        {
            _reservations.ReleaseHoistShaft(hoist.HoistId, expectedTaskId: ctx.TaskId);
            _reservations.ReleaseHoistTransfer(
                hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, keepCoordOnRelease);
        }
        else if (ctx.CurrentStage is ShuttleExitHoistStage exitStage)
        {
            _reservations.ReleaseHoistTransfer(
                exitStage.ShuttleId, exitStage.HoistId, exitStage.ExitCoord.Layer, keepCoordOnRelease);
        }
        else if (ctx.CurrentStage is LiftMoveStage lift)
        {
            _reservations.ReleaseHoistShaft(lift.HoistId, expectedTaskId: ctx.TaskId);
        }

        if (st is { InHoist: true } && !string.IsNullOrWhiteSpace(st.HoistId))
            _reservations.ReserveHoistCabin(ctx.AssignedShuttleId, st.HoistId, ctx.TaskId);

        if (!string.IsNullOrWhiteSpace(ctx.HeldConveyorId))
        {
            _reservations.ReleaseConveyorPort(ctx.HeldConveyorId, ctx.TaskId);
            ctx.HeldConveyorId = null;
        }

        var inFlightSnapshot = ctx.InFlightSteps.Values.ToList();
        ctx.InFlightSteps.Clear();

        using (var scope = _scopeFactory.CreateScope())
        {
            if (inFlightSnapshot.Count > 0)
            {
                var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var changed = false;
                foreach (var inFlight in inFlightSnapshot)
                {
                    var step = await stepRepo.GetByIdAsync(inFlight.StepId, ct);
                    if (step is not null
                        && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
                    {
                        step.Fail(errorCode);
                        changed = true;
                    }
                }
                if (changed)
                    await uow.SaveChangesAsync(ct);
            }

            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            await callback.OnTaskFailedAsync(ctx.TaskId, errorCode, ct);
        }

        await _notifier.NotifyTaskFailedAsync(new TaskTerminalEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Failed,
            errorCode, BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);
        _logger.LogWarning("任务 {TaskNo} 失败：{ErrorCode} - {Detail}", ctx.TaskNo, errorCode, detail);
    }

    /// <summary>将已超时的在途步骤标为 <c>Timeout</c>，随后统一转入任务失败清理流程。</summary>
    private async Task TimeoutStepAndFailTaskAsync(
        TaskExecutionContext ctx,
        DateTimeOffset now,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var timedOutSteps = ctx.InFlightSteps.Values
            .Where(s => now - s.DispatchedAt >= timeout)
            .ToList();

        if (timedOutSteps.Count > 0)
        {
            using var scope = _scopeFactory.CreateScope();
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var changed = false;
            foreach (var timedOut in timedOutSteps)
            {
                ctx.RemoveInFlight(timedOut.CorrelationId, out _);
                var step = await stepRepo.GetByIdAsync(timedOut.StepId, ct);
                if (step is not null
                    && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
                {
                    step.Timeout();
                    changed = true;
                }
            }
            if (changed)
                await uow.SaveChangesAsync(ct);
        }

        await FailStepAndTaskAsync(ctx, "STEP_TIMEOUT", "设备执行步骤超时", ct);
    }

    /// <summary>在尚未构建执行上下文前直接将派单/恢复失败的任务标为失败并触发自动策略抑制与回调。</summary>
    private async Task MarkTaskFailedDirectAsync(
        IServiceProvider sp,
        TransferTask task,
        string errorCode,
        CancellationToken ct,
        string? shuttleId = null)
    {
        _notifiedLowBatteryTasks.Remove(task.TaskNo);
        var targetDeviceId = !string.IsNullOrWhiteSpace(shuttleId) ? shuttleId : task.OrderNo;
        if (!string.IsNullOrWhiteSpace(targetDeviceId))
            SuppressAutoBatteryTask(targetDeviceId, task.Type, errorCode);
        var callback = sp.GetRequiredService<ITaskCompletionCallback>();
        await callback.OnTaskFailedAsync(task.Id, errorCode, ct);
        await _notifier.NotifyTaskFailedAsync(new TaskTerminalEvent(
            task.Id, task.TaskNo, task.Type, TransferTaskStatus.Failed,
            errorCode, BeijingTime.FromDateTimeOffset(_timeProvider.GetUtcNow())), ct);
    }

    /// <summary>自动电池或离输送线任务失败后记录设备级抑制键，防止调度循环每拍无限重复生成同类失败任务。</summary>
    private void SuppressAutoBatteryTask(string deviceId, TransferTaskType taskType, string errorCode)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return;

        if (taskType == TransferTaskType.LeaveConveyor)
        {
            if (_suppressedAutoLeaveConveyorShuttles.Add(deviceId.Trim()))
            {
                _logger.LogWarning(
                    "穿梭车 {DeviceId} 的驶离输送线任务因 {ErrorCode} 失败，已暂停自动重复生成，直到离位、接单或设备复位",
                    deviceId, errorCode);
            }
            return;
        }

        if (taskType is not (TransferTaskType.Charge or TransferTaskType.IdleCharge or TransferTaskType.LeaveCharger))
            return;

        var normalizedId = NormalizeDeviceKey(deviceId);
        if (_suppressedAutoBatteryTasks.Add((normalizedId, taskType)))
        {
            _logger.LogWarning(
                "穿梭车 {DeviceId} 的 {TaskType} 任务因 {ErrorCode} 失败，已暂停自动重复生成同类任务，直到条件解除、人工派发或设备复位",
                deviceId, taskType, errorCode);
        }
    }

    /// <summary>当设备条件变化（如离开/到达充电站或电量越过阈值）时解除已失效的自动电池任务抑制。</summary>
    private void ClearResolvedBatterySuppressions(
        WcsGridTopology topology,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevice)
    {
        if (_suppressedAutoBatteryTasks.Count == 0)
            return;

        foreach (var entry in _suppressedAutoBatteryTasks.ToArray())
        {
            var st = _stateStore.TryGet(entry.DeviceId);
            if (st is not { HasReported: true, Position: not null })
                continue;

            var atStation = topology.TryGetChargingStationAt(st.Position.Value) is not null;
            var policy = _batteryScheduler.ResolvePolicy(st.DeviceId, globalPolicy, perDevice);
            var shouldClear = entry.Type switch
            {
                TransferTaskType.Charge => atStation || (st.BatteryLevel is double lvl && lvl >= policy.LowBatteryThreshold),
                TransferTaskType.IdleCharge => atStation || (st.BatteryLevel is double idleLvl && idleLvl >= policy.IdleChargeTriggerThreshold),
                TransferTaskType.LeaveCharger => !atStation || st.ChargingState != DeviceChargingState.FullyCharged,
                _ => true,
            };

            if (shouldClear)
                _suppressedAutoBatteryTasks.Remove(entry);
        }
    }

    /// <summary>判定任务是否属于设备定向辅助任务（充离桩、驶离输送线、空闲让道）。</summary>
    private static bool IsDeviceAuxiliaryTask(TransferTaskType type) =>
        type is TransferTaskType.Charge
            or TransferTaskType.IdleCharge
            or TransferTaskType.LeaveCharger
            or TransferTaskType.LeaveConveyor
            or TransferTaskType.Yield;

    /// <summary>统一设备编号的去空白与大写规范化键格式。</summary>
    private static string NormalizeDeviceKey(string deviceId) => deviceId.Trim().ToUpperInvariant();

    /// <summary>
    /// 登记资源等待事件与前端节流推送（同类冲突每 5 秒刷新一次），并严格保证同一等待周期内仅首次进入时记录起始时间。
    /// </summary>
    private async Task RecordWaitingAsync(
        TaskExecutionContext ctx,
        string deviceId,
        string resourceKey,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var isNewWait = !ctx.ResourceWaitSince.HasValue;
        var keyChanged = !string.Equals(ctx.ResourceWaitKey, resourceKey, StringComparison.Ordinal);

        if (isNewWait || keyChanged)
        {
            // 仅首次进入等待周期时记录起始时间；同一等待周期内冲突资源键变化绝不重置计时器
            if (isNewWait)
                ctx.ResourceWaitSince = now;

            ctx.ResourceWaitKey = resourceKey;
            ctx.LastWaitNotifyAt = now;

            using (var scope = _scopeFactory.CreateScope())
            {
                var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await eventRepo.AddAsync(new TaskEvent(
                    ctx.TaskId, TaskEventType.ReservationWait, $"设备 {deviceId} 等待资源 {resourceKey}"), ct);
                await uow.SaveChangesAsync(ct);
            }

            var waitedSeconds = (int)(now - ctx.ResourceWaitSince!.Value).TotalSeconds;
            await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                ctx.TaskId, ctx.TaskNo, deviceId, resourceKey, waitedSeconds, BeijingTime.FromDateTimeOffset(now)), ct);
            return;
        }

        if (!ctx.LastWaitNotifyAt.HasValue || now - ctx.LastWaitNotifyAt.Value >= TimeSpan.FromSeconds(5))
        {
            ctx.LastWaitNotifyAt = now;
            var waitedSeconds = (int)(now - ctx.ResourceWaitSince!.Value).TotalSeconds;
            await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                ctx.TaskId, ctx.TaskNo, deviceId, resourceKey, waitedSeconds, BeijingTime.FromDateTimeOffset(now)), ct);
        }
    }

    /// <summary>清空当前阶段的资源等待计时与最近冲突资源键。</summary>
    private static void ClearWaiting(TaskExecutionContext ctx)
    {
        ctx.ResourceWaitSince = null;
        ctx.ResourceWaitKey = null;
        ctx.LastWaitNotifyAt = null;
    }

    /// <summary>创建独立作用域加载当前载货寻路障碍格集合。</summary>
    private async Task<HashSet<GridCoord>> LoadBlockedCargoCellsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        return await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
    }

    /// <summary>汇总载货寻路不可穿过的货格：Occupied/Reserved/Locked 库位（豁免未启动恢复任务预锁空库位）、Staged 缓存位及载货输送线格。</summary>
    private async Task<HashSet<GridCoord>> LoadBlockedCargoCellsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var locationRepo = sp.GetRequiredService<ILocationRepository>();
        var containerRepo = sp.GetRequiredService<IContainerRepository>();
        var blocked = new HashSet<GridCoord>();
        var topology = _topology;

        // 豁免尚未启动的 Queued 恢复任务目标空库位（仅因恢复预锁处于 Locked 状态，实际无货），
        // 避免深巷道里层恢复任务被外层待恢复空库位误拦；Occupied 与 Reserved 库位绝不豁免
        var pendingRestoreTargets = new HashSet<GridCoord>();
        if (topology is not null)
        {
            var taskRepo = sp.GetRequiredService<ITransferTaskRepository>();
            var queuedRestores = await taskRepo.ListAllAsync(
                TransferTaskStatus.Queued, TransferTaskType.Restore, 200, ct);
            foreach (var qr in queuedRestores)
            {
                if (!_activeTasks.ContainsKey(qr.Id)
                    && topology.TryResolveCode(qr.TargetCode, out var restoreTargetCoord))
                {
                    pendingRestoreTargets.Add(restoreTargetCoord);
                }
            }
        }

        foreach (var status in new[] { LocationStatus.Occupied, LocationStatus.Reserved, LocationStatus.Locked })
        {
            foreach (var loc in await locationRepo.ListByStatusAsync(status, ct))
            {
                var coord = new GridCoord(loc.Layer, loc.Row, loc.Column);
                if (status == LocationStatus.Locked && pendingRestoreTargets.Contains(coord))
                    continue;
                blocked.Add(coord);
            }
        }

        if (topology is not null)
        {
            var containers = await containerRepo.ListAllAsync(ct);
            var stagedBufferIds = containers
                .Where(c => c.Status == ContainerStatus.Staged && c.StagingBufferId.HasValue)
                .Select(c => c.StagingBufferId!.Value)
                .ToHashSet();

            for (var layer = 1; layer <= topology.Layers; layer++)
            {
                foreach (var buf in topology.GetBuffersOnLayer(layer))
                {
                    if (stagedBufferIds.Contains(buf.Id))
                        blocked.Add(new GridCoord(buf.Layer, buf.Row, buf.Column));
                }
            }

            // 将当前有货的输送线格纳入载货障碍集合（RoutePlanner 对目标格本身豁免，故不影响本任务前往目标输送线）
            foreach (var conveyor in topology.GetConveyors())
            {
                if (_stateStore.TryGet(conveyor.DeviceId) is { IsLoaded: true }
                    && topology.TryGetConveyorCoord(conveyor.DeviceId, out var convCoord))
                {
                    blocked.Add(convCoord);
                }
            }
        }

        return blocked;
    }

    /// <summary>加载全局与单设备充电策略配置。</summary>
    private static async Task<(ChargingPolicy Global, IReadOnlyDictionary<string, ChargingPolicy> PerDevice)> LoadPoliciesAsync(
        IServiceProvider sp,
        CancellationToken ct)
    {
        var policyRepo = sp.GetRequiredService<IChargingPolicyRepository>();
        var all = await policyRepo.ListAllAsync(ct);
        var global = all.FirstOrDefault(p => p.DeviceId is null) ?? new ChargingPolicy();
        var perDevice = all
            .Where(p => !string.IsNullOrWhiteSpace(p.DeviceId))
            .ToDictionary(p => p.DeviceId!, StringComparer.OrdinalIgnoreCase);
        return (global, perDevice);
    }

    /// <summary>读取仿真参数中的等待超时与改道次数上限配置。</summary>
    private async Task<(int WaitTimeoutSeconds, int RerouteLimit)> LoadSimulationThresholdsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var settingRepo = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();
        var setting = await settingRepo.GetAsync(ct);
        return setting is null ? (60, 1) : (setting.WaitTimeoutSeconds, setting.RerouteLimit);
    }

    /// <summary>读取是否开启出库送达后自动确认搬离的仿真配置。</summary>
    private async Task<bool> LoadAutoConfirmOutboundPickupAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var settingRepo = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();
        var setting = await settingRepo.GetAsync(ct);
        return setting?.AutoConfirmOutboundPickup ?? true;
    }

    /// <summary>
    /// 出库货物送达出库口且关闭自动确认时：移出活跃任务释放穿梭车，以出库口编号续持输送线独占锁并转入 <c>WaitingPickup</c>，随后立刻尝试派发排队任务。
    /// </summary>
    private async Task TransitionTaskToWaitingPickupAsync(
        TaskExecutionContext ctx,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // 立即从活跃任务表移除，释放穿梭车去承接其他排队任务
        _activeTasks.Remove(ctx.TaskId);
        Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
        _notifiedLowBatteryTasks.Remove(ctx.TaskNo);

        var conveyorId = ctx.HeldConveyorId?.Trim();
        ctx.HeldConveyorId = null;
        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (string.IsNullOrWhiteSpace(conveyorId))
                conveyorId = task?.TargetCode?.Trim();

            // 以输送线设备编号持有独占锁，避免穿梭车后续故障或断线误释放等待搬离的输送线口锁
            if (!string.IsNullOrWhiteSpace(conveyorId))
                _reservations.TryAcquireConveyorPort(conveyorId, conveyorId, ctx.TaskId, out _);

            if (task is not null && task.Status == TransferTaskStatus.Executing)
            {
                task.MarkWaitingPickup();
                await eventRepo.AddAsync(
                    new TaskEvent(task.Id, TaskEventType.WaitingPickup, $"出库货物已送达出库口 {task.TargetCode}，等待人工确认搬离"),
                    ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        var notifyDeviceId = conveyorId ?? ctx.AssignedShuttleId;
        var resourceKey = string.IsNullOrWhiteSpace(conveyorId)
            ? "ConveyorPort"
            : ReservationResourceKey.ConveyorPort(conveyorId).ToKeyString();

        await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
            ctx.TaskId,
            ctx.TaskNo,
            ctx.TaskType,
            TransferTaskStatus.WaitingPickup,
            ctx.LastCompletedStepId ?? 0,
            notifyDeviceId,
            DeviceCommands.Transfer,
            TaskStepStatus.Completed,
            Math.Max(0, ctx.NextSegmentIndex - 1),
            BeijingTime.FromDateTimeOffset(now)), ct);

        await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
            ctx.TaskId,
            ctx.TaskNo,
            notifyDeviceId,
            resourceKey,
            0,
            BeijingTime.FromDateTimeOffset(now)), ct);

        _logger.LogInformation("出库任务 {TaskNo} 已送达出库口 {ConveyorId}，释放穿梭车 {ShuttleId} 并等待人工确认搬离",
            ctx.TaskNo, notifyDeviceId, ctx.AssignedShuttleId);

        if (ctx.TaskType == TransferTaskType.Outbound)
            MarkShuttlePendingLeaveConveyorIfAtConveyor(ctx.AssignedShuttleId);

        // 立刻触发一次排队任务调度，让刚释放的穿梭车马上承接下一票任务
        await DispatchQueuedTasksAsync(now, ct);
    }

    /// <summary>在单调度循环内顺序排空并处理所有跨线程投递的人工介入队列。</summary>
    private async Task ProcessManualCommandsAsync(CancellationToken ct)
    {
        await ProcessConfirmPickupRequestsAsync(ct);
        await ProcessResetDeviceRequestsAsync(ct);
        await ProcessConveyorStateRequestsAsync(ct);
    }

    /// <summary>处理人工确认出库搬离请求：推进任务完结、释放出库口锁、回调 WMS 并触发后续调度。</summary>
    private async Task ProcessConfirmPickupRequestsAsync(CancellationToken ct)
    {
        while (_confirmPickupQueue.TryDequeue(out var req))
        {
            try
            {
                TransferTask confirmedTask;
                using (var scope = _scopeFactory.CreateScope())
                {
                    var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                    var opLogRepo = scope.ServiceProvider.GetRequiredService<IOperationLogRepository>();
                    var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();

                    var task = await taskRepo.GetByIdAsync(req.TaskId, ct)
                        ?? throw new KeyNotFoundException($"搬运任务 {req.TaskId} 不存在");

                    if (task.Status != TransferTaskStatus.WaitingPickup)
                        throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能确认取货");

                    task.ConfirmPickup();
                    await opLogRepo.AddAsync(
                        new OperationLog(
                            "TransferTask",
                            $"人工确认出库搬离：任务 {task.TaskNo}（出库口 {task.TargetCode}）",
                            req.OperatorName),
                        ct);
                    await uow.SaveChangesAsync(ct);

                    var targetConveyorId = task.TargetCode?.Trim();
                    if (!string.IsNullOrWhiteSpace(targetConveyorId))
                        _reservations.ReleaseConveyorPort(targetConveyorId, task.Id);
                    await callback.OnTaskCompletedAsync(task.Id, ct);
                    confirmedTask = task;
                }

                var now = _timeProvider.GetUtcNow();
                await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
                    confirmedTask.Id,
                    confirmedTask.TaskNo,
                    confirmedTask.Type,
                    TransferTaskStatus.Completed,
                    null,
                    BeijingTime.FromDateTimeOffset(now)), ct);

                _logger.LogInformation("出库任务 {TaskNo} 已人工确认搬离，释放出库口 {ConveyorId} 并完成闭环",
                    confirmedTask.TaskNo, confirmedTask.TargetCode);

                // 确认落库、解锁、回调与完成推送均已成功，立即完成请求；后续调度推进在独立异常边界中执行，避免无关任务异常导致确认接口返回 500
                req.Completion.TrySetResult(true);

                try
                {
                    await DispatchQueuedTasksAsync(now, ct);
                    await AdvanceActiveTasksAsync(now, ct);
                }
                catch (Exception dispatchEx) when (dispatchEx is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogError(dispatchEx, "确认搬离任务 {TaskNo} 后的后续调度推进出现异常", confirmedTask.TaskNo);
                }
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        }
    }

    /// <summary>处理人工设备复位请求：中止关联活跃任务、按设备类型清理预约与绑定、下发复位指令并即时刷库推送。</summary>
    private async Task ProcessResetDeviceRequestsAsync(CancellationToken ct)
    {
        while (_resetDeviceQueue.TryDequeue(out var req))
        {
            try
            {
                if (string.IsNullOrWhiteSpace(req.DeviceId))
                    throw new DomainException("设备编号不能为空");

                var normalized = req.DeviceId.Trim();
                var topology = _topology
                    ?? throw new InvalidOperationException("当前尚未加载有效仓库布局");

                var device = topology.GetDevices()
                    .FirstOrDefault(d => string.Equals(d.DeviceId, normalized, StringComparison.OrdinalIgnoreCase))
                    ?? throw new KeyNotFoundException($"设备 {normalized} 不存在或尚未加载到当前布局");

                if (device.Kind == DeviceKind.Conveyor)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                    var waitingTasks = await taskRepo.ListWaitingPickupAsync(ct);
                    var hasWaiting = waitingTasks.Any(t =>
                        t.Type == TransferTaskType.Outbound
                        && string.Equals(t.TargetCode?.Trim(), device.DeviceId, StringComparison.OrdinalIgnoreCase));
                    if (hasWaiting)
                        throw new InvalidOperationException($"出库口 {device.DeviceId} 存在等待人工确认搬离的任务，请先确认搬离后再复位");
                }

                // 1. 中止并标记所有关联该设备的活跃任务为 Failed(DEVICE_RESET)
                var relatedTasks = _activeTasks.Values
                    .Where(ctx => IsTaskAssociatedWithDevice(ctx, device.DeviceId))
                    .ToList();
                foreach (var ctx in relatedTasks)
                {
                    await FailStepAndTaskAsync(
                        ctx,
                        "DEVICE_RESET",
                        $"设备 {device.DeviceId} 已执行人工复位，中止当前任务",
                        ct);
                }

                // 2. 按设备类型彻底清理预约并恢复初始占位
                IReadOnlyList<DeviceRuntimeState> unboundShuttles = [];
                switch (device.Kind)
                {
                    case DeviceKind.Shuttle:
                        _shuttleIdleSince.Remove(device.DeviceId);
                        _pendingLeaveConveyorShuttles.Remove(device.DeviceId);
                        _notifiedConveyorStandbyUnavailable.Remove(device.DeviceId);
                        _suppressedAutoLeaveConveyorShuttles.Remove(device.DeviceId);
                        _reservations.ReleaseAllForDevice(device.DeviceId);
                        _reservations.ReleaseChargingStationsForDevice(device.DeviceId);
                        _reservations.RegisterPhysicalCell(
                            device.DeviceId,
                            new GridCoord(device.Layer, device.Row, device.Column));
                        break;

                    case DeviceKind.Lift:
                        _reservations.ReleaseHoistAll(device.DeviceId);
                        unboundShuttles = _stateStore.ClearShuttleHoistBindings(device.DeviceId);
                        foreach (var unbound in unboundShuttles)
                        {
                            _shuttleIdleSince.Remove(unbound.DeviceId);
                            _pendingLeaveConveyorShuttles.Remove(unbound.DeviceId);
                            _notifiedConveyorStandbyUnavailable.Remove(unbound.DeviceId);
                            // 已连接穿梭车将由模拟器异步脱离轿厢并上报最新梯外坐标，此前不在 HoistAccess 上登记物理占位
                            if (!unbound.IsConnected && unbound.Position is GridCoord pos)
                                _reservations.RegisterPhysicalCell(unbound.DeviceId, pos);
                        }
                        break;

                    case DeviceKind.Conveyor:
                        _reservations.ReleaseConveyorPort(device.DeviceId);
                        break;
                }

                // 3. 若已连接则向模拟器下发 ResetDevice
                if (_clientManager.IsConnected(device.DeviceId))
                    await _clientManager.SendResetDeviceAsync(device.DeviceId, ct);

                // 4. 更新内存状态、立刻刷库并广播 SignalR
                var restored = _stateStore.ResetDeviceToDefault(device);
                _suppressedAutoBatteryTasks.Clear();
                _suppressedAutoLeaveConveyorShuttles.Clear();
                await FlushDirtySnapshotsAsync(forceAll: false, ct, ignoreInterval: true);
                await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(restored), ct);
                foreach (var unbound in unboundShuttles)
                    await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(unbound), ct);

                _logger.LogInformation("设备 {DeviceId} ({Kind}) 已人工复位为布局默认状态", device.DeviceId, device.Kind);
                req.Completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        }
    }

    /// <summary>处理人工覆盖输送线运行/载货状态请求（校验作业中与待搬离拦截条件后同步模拟器与状态仓库）。</summary>
    private async Task ProcessConveyorStateRequestsAsync(CancellationToken ct)
    {
        while (_conveyorStateQueue.TryDequeue(out var req))
        {
            try
            {
                if (string.IsNullOrWhiteSpace(req.DeviceId))
                    throw new DomainException("设备编号不能为空");

                if (req.State is not (DeviceRunState.Idle or DeviceRunState.Fault))
                    throw new DomainException("输送线手动覆盖仅支持 Idle 或 Fault 状态");

                var normalized = req.DeviceId.Trim();
                var topology = _topology
                    ?? throw new InvalidOperationException("当前尚未加载有效仓库布局");

                var device = topology.GetDevices()
                    .FirstOrDefault(d => string.Equals(d.DeviceId, normalized, StringComparison.OrdinalIgnoreCase))
                    ?? throw new KeyNotFoundException($"设备 {normalized} 不存在或尚未加载到当前布局");

                if (device.Kind != DeviceKind.Conveyor)
                    throw new DomainException($"设备 {device.DeviceId} 不是输送线，无法修改输送线状态");

                var isConveyorBusy = _activeTasks.Values.Any(ctx =>
                    (ctx.CurrentStage is ConveyorTransferStage stage
                        && string.Equals(stage.ConveyorId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
                    || ctx.HasInFlightForDevice(device.DeviceId));
                if (isConveyorBusy)
                    throw new InvalidOperationException($"输送线 {device.DeviceId} 正在执行搬运任务，无法手动覆盖状态");

                if (!req.IsLoaded)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
                    var waitingTasks = await taskRepo.ListWaitingPickupAsync(ct);
                    var hasWaiting = waitingTasks.Any(t =>
                        t.Type == TransferTaskType.Outbound
                        && string.Equals(t.TargetCode?.Trim(), device.DeviceId, StringComparison.OrdinalIgnoreCase));
                    if (hasWaiting)
                        throw new InvalidOperationException($"出库口 {device.DeviceId} 存在等待人工确认搬离的任务，不能将载货状态置为空");
                }

                var protoState = req.State == DeviceRunState.Fault ? DeviceState.Fault : DeviceState.Idle;
                if (_clientManager.IsConnected(device.DeviceId))
                    await _clientManager.SendSetConveyorStateAsync(device.DeviceId, protoState, req.IsLoaded, ct);

                var updated = _stateStore.ApplyConveyorManualState(device.DeviceId, req.State, req.IsLoaded, device)!;
                await FlushDirtySnapshotsAsync(forceAll: false, ct, ignoreInterval: true);
                await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(updated), ct);

                _logger.LogInformation("输送线 {DeviceId} 已人工覆盖状态：State={State}, IsLoaded={IsLoaded}",
                    device.DeviceId, req.State, req.IsLoaded);
                req.Completion.TrySetResult(true);
                _clientManager.PostWakeup($"ConveyorState:{device.DeviceId}");
            }
            catch (Exception ex)
            {
                req.Completion.TrySetException(ex);
            }
        }
    }

    /// <summary>判断活跃任务上下文是否绑定或正在使用指定设备（含穿梭车、已选定提升机、持有输送线及在途步骤）。</summary>
    private static bool IsTaskAssociatedWithDevice(TaskExecutionContext ctx, string deviceId)
    {
        if (string.Equals(ctx.AssignedShuttleId, deviceId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (ctx.HasInFlightForDevice(deviceId))
            return true;
        if (!string.IsNullOrWhiteSpace(ctx.HeldConveyorId)
            && string.Equals(ctx.HeldConveyorId.Trim(), deviceId, StringComparison.OrdinalIgnoreCase))
            return true;

        return ctx.CurrentStage switch
        {
            HoistTransferStage h => (ctx.HoistSubState != HoistTransferSubState.WaitingHoistAcquire
                    && string.Equals(h.HoistId, deviceId, StringComparison.OrdinalIgnoreCase))
                || string.Equals(h.ShuttleId, deviceId, StringComparison.OrdinalIgnoreCase),
            LiftMoveStage l => string.Equals(l.HoistId, deviceId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(l.ExpectedShuttleId, deviceId, StringComparison.OrdinalIgnoreCase),
            ShuttleExitHoistStage e => string.Equals(e.HoistId, deviceId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.ShuttleId, deviceId, StringComparison.OrdinalIgnoreCase),
            ConveyorTransferStage c => string.Equals(c.ConveyorId, deviceId, StringComparison.OrdinalIgnoreCase),
            ShuttleMoveStage m => string.Equals(m.ShuttleId, deviceId, StringComparison.OrdinalIgnoreCase),
            ShuttleForkStage f => string.Equals(f.ShuttleId, deviceId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.ConveyorId, deviceId, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>引擎停止时排空未及消费的人工请求队列并返回 <see langword="false"/>，避免调用方永久挂起。</summary>
    private void DrainPendingManualRequests()
    {
        while (_confirmPickupQueue.TryDequeue(out var pending))
            pending.Completion.TrySetResult(false);
        while (_resetDeviceQueue.TryDequeue(out var pendingReset))
            pendingReset.Completion.TrySetResult(false);
        while (_conveyorStateQueue.TryDequeue(out var pendingConv))
            pendingConv.Completion.TrySetResult(false);
    }

    /// <summary>启动或重载布局时为所有处于 <c>WaitingPickup</c> 的出库任务重建出库口独占锁，防止新入库/出库抢占未搬离站台。</summary>
    private async Task RestoreWaitingPickupConveyorLocksAsync(IServiceProvider sp, CancellationToken ct)
    {
        var taskRepo = sp.GetRequiredService<ITransferTaskRepository>();
        var waitingTasks = await taskRepo.ListWaitingPickupAsync(ct);
        foreach (var task in waitingTasks)
        {
            var targetConveyorId = task.TargetCode?.Trim();
            if (!string.IsNullOrWhiteSpace(targetConveyorId))
            {
                _reservations.TryAcquireConveyorPort(targetConveyorId, targetConveyorId, task.Id, out _);
                _logger.LogInformation("WCS 启动已恢复等待搬离任务 {TaskNo} 的出库口锁 {ConveyorId}",
                    task.TaskNo, targetConveyorId);
            }
        }
    }

    /// <summary>恢复跨重启或断点续传任务时，若恢复后阶段仍需持有源/目标输送线口锁则同步恢复上下文中的锁。</summary>
    private void RestoreRecoveredConveyorPortLock(
        TransferTask task,
        IReadOnlyList<ExecutionStage> stages,
        TaskExecutionContext ctx)
    {
        if (task.Type == TransferTaskType.Inbound && !stages.Any(s => s is ConveyorTransferStage))
        {
            var fetchStage = stages.OfType<ShuttleForkStage>()
                .FirstOrDefault(f => f.IsFetch && !string.IsNullOrWhiteSpace(f.ConveyorId));
            if (fetchStage is not null
                && _reservations.TryAcquireConveyorPort(fetchStage.ConveyorId!, fetchStage.ConveyorId!, task.Id, out _))
            {
                ctx.HeldConveyorId = fetchStage.ConveyorId;
            }
        }
        else if (task.Type == TransferTaskType.Outbound
            && stages.Count > 0
            && stages[0] is ConveyorTransferStage { IsInbound: false } outStage)
        {
            if (_reservations.TryAcquireConveyorPort(outStage.ConveyorId, outStage.ConveyorId, task.Id, out _))
            {
                ctx.HeldConveyorId = outStage.ConveyorId;
            }
        }
    }

    /// <summary>按时间间隔节流并在 <see cref="_snapshotFlushGate"/> 互斥保护下将脏设备状态快照持久化到数据库。</summary>
    private async Task FlushDirtySnapshotsAsync(bool forceAll, CancellationToken ct, bool ignoreInterval = false)
    {
        var now = _timeProvider.GetUtcNow();
        if (!forceAll && !ignoreInterval && now - _lastSnapshotFlushAt < TimeSpan.FromSeconds(Math.Max(1, _options.SnapshotFlushIntervalSeconds)))
            return;

        await _snapshotFlushGate.WaitAsync(ct);
        try
        {
            if (_finalFlushDone)
                return;

            await FlushDirtySnapshotsCoreAsync(forceAll, ct, ignoreInterval);
        }
        finally
        {
            _snapshotFlushGate.Release();
        }
    }

    /// <summary>在持锁状态下执行设备状态快照批量 Upsert（需调用方已获取 <see cref="_snapshotFlushGate"/>）。</summary>
    private async Task FlushDirtySnapshotsCoreAsync(bool forceAll, CancellationToken ct, bool ignoreInterval = false)
    {
        var now = _timeProvider.GetUtcNow();
        if (!forceAll && !ignoreInterval && now - _lastSnapshotFlushAt < TimeSpan.FromSeconds(Math.Max(1, _options.SnapshotFlushIntervalSeconds)))
            return;

        _lastSnapshotFlushAt = now;
        var snapshotsToSave = forceAll ? _stateStore.TakeEverReportedSnapshots() : _stateStore.DrainDirtySnapshots();
        if (snapshotsToSave.Count == 0)
            return;

        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        foreach (var runtime in snapshotsToSave)
        {
            var inHoist = runtime.InHoist && !string.IsNullOrWhiteSpace(runtime.HoistId);
            var snap = new DeviceStateSnapshot(runtime.DeviceId, runtime.Kind);
            snap.Update(
                runtime.State,
                runtime.BatteryLevel,
                runtime.Position?.Row,
                runtime.Position?.Column,
                runtime.Position?.Layer,
                runtime.IsLoaded,
                inHoist,
                inHoist ? runtime.HoistId : null,
                runtime.ChargingState,
                runtime.Kind);
            await repo.UpsertAsync(snap, ct);
        }

        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 判断指定输送线格上是否存在正在停留或正驶入的载货穿梭车：
    /// 1) 任意载货且非轿厢内穿梭车当前位置位于该输送线格（覆盖 Idle / Busy / Fault / Offline）；
    /// 2) 活跃任务穿梭车位于该输送线格且即将/正在执行载货阶段（覆盖 Fetch 完成报文先于 StatusReport 的竞态窗口），
    ///    或其载货移动会话的当前格/下一格即为该输送线格；
    /// 3) 该输送线格的 Cell 预约（Physical 或前瞻 Window）由载货穿梭车持有。
    /// </summary>
    private bool HasLoadedShuttleAtConveyor(
        WcsGridTopology topology,
        string conveyorId,
        out string? blockingShuttleId)
    {
        blockingShuttleId = null;
        if (!topology.TryGetConveyorCoord(conveyorId, out var conveyorCoord))
            return false;

        foreach (var shuttle in topology.GetShuttles())
        {
            var st = _stateStore.TryGet(shuttle.DeviceId);
            if (st is { Kind: DeviceKind.Shuttle, IsLoaded: true, InHoist: false }
                && st.Position == conveyorCoord)
            {
                blockingShuttleId = st.DeviceId;
                return true;
            }
        }

        foreach (var ctx in _activeTasks.Values)
        {
            var st = _stateStore.TryGet(ctx.AssignedShuttleId);
            if (st is { Kind: DeviceKind.Shuttle, InHoist: false } && st.Position == conveyorCoord)
            {
                var nextStage = ctx.CurrentStage
                    ?? (ctx.StageQueue.TryPeek(out var queuedStage) ? queuedStage : null);
                var isLoadedStage = nextStage is ShuttleMoveStage { IsLoaded: true }
                    or HoistTransferStage { IsLoaded: true }
                    or ShuttleForkStage { IsFetch: false };
                if (isLoadedStage)
                {
                    blockingShuttleId = ctx.AssignedShuttleId;
                    return true;
                }
            }

            if (ctx.ActiveMoveSession is { IsLoaded: true, RemainingPath.Count: >= 2 } session
                && (session.RemainingPath[0] == conveyorCoord || session.RemainingPath[1] == conveyorCoord))
            {
                blockingShuttleId = ctx.AssignedShuttleId;
                return true;
            }
        }

        if (_reservations.TryGetCellHolder(conveyorCoord, out var holderId)
            && !string.IsNullOrWhiteSpace(holderId))
        {
            var holderState = _stateStore.TryGet(holderId);
            if (holderState is { Kind: DeviceKind.Shuttle, IsLoaded: true, InHoist: false })
            {
                blockingShuttleId = holderState.DeviceId;
                return true;
            }
        }

        return false;
    }

    /// <summary>从任务历史步骤中按分段序号倒序查找最近一次分配执行的穿梭车编号。</summary>
    private static string? ResolveMostRecentShuttleId(WcsGridTopology topology, IReadOnlyList<TaskStep> steps)
    {
        if (steps.Count == 0)
            return null;

        var shuttleIds = topology.GetShuttles()
            .Select(s => s.DeviceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return steps
            .OrderByDescending(s => s.SegmentIndex)
            .ThenByDescending(s => s.Id)
            .Select(s => s.DeviceId)
            .FirstOrDefault(id => shuttleIds.Contains(id));
    }

    /// <summary>将运行时设备状态投影为前端 SignalR 推送事件。</summary>
    private static DeviceStatusChangedEvent ToStatusEvent(DeviceRuntimeState s) => new(
        s.DeviceId,
        s.Kind,
        s.State,
        s.BatteryLevel,
        s.ChargingState,
        s.Position?.Row,
        s.Position?.Column,
        s.Position?.Layer,
        s.IsLoaded,
        s.InHoist,
        s.HoistId,
        BeijingTime.FromDateTimeOffset(s.UpdatedAt));
}
