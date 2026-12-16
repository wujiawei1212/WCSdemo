using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>
/// 设备状态机基类：Idle → Busy → Idle，异常进入 Fault。
/// 任务耗时通过 Tick 推进，耗电与位置变更在任务完成时一次性结算。
/// </summary>
public abstract class SimulatedDeviceBase : ISimulatedDevice
{
    private readonly FaultInjector _faultInjector;
    private readonly object _gate = new();

    private string? _activeStepId;
    private TimeSpan _remaining;
    private bool _willFail;
    private string? _failureCode;
    private Position? _pendingTarget;
    private double _pendingBatteryCost;
    private TimeSpan _sinceStatusReport;

    /// <summary>初始化模拟设备基类状态与坐标。</summary>
    protected SimulatedDeviceBase(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
    {
        DeviceId = spec.DeviceId;
        DeviceType = spec.DeviceType;
        InitialPosition = new Position(spec.Row, spec.Column, spec.Layer);
        CurrentPosition = InitialPosition;
        Parameters = parameters;
        _faultInjector = faultInjector;
    }

    /// <inheritdoc />
    public string DeviceId { get; }

    /// <inheritdoc />
    public DeviceType DeviceType { get; }

    /// <summary>当前设备运行状态。</summary>
    public DeviceState State { get; protected set; } = DeviceState.Idle;

    /// <summary>当前所处 1-based 网格坐标。</summary>
    public Position CurrentPosition { get; protected set; }

    /// <summary>布局定义的初始坐标，供默认复位恢复。</summary>
    protected Position InitialPosition { get; }

    /// <summary>当前生效的仿真参数（耗时、耗电、上报间隔等）。</summary>
    protected SimulationParameters Parameters { get; }

    /// <summary>当前执行的命令名。</summary>
    protected string? LastCommand { get; private set; }

    /// <inheritdoc />
    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _activeStepId is not null;
        }
    }

    /// <inheritdoc />
    public DeviceCommandResult HandleCommand(string stepId, string command, JsonElement args)
    {
        lock (_gate)
        {
            if (State == DeviceState.Fault)
                return DeviceCommandResult.Rejected("DEVICE_FAULT", "设备处于故障状态，请先清障");
            if (_activeStepId is not null)
                return DeviceCommandResult.Rejected("DEVICE_BUSY", "设备正在执行其他任务");

            DeviceCommandPlan? plan;
            try
            {
                plan = TryPlan(command, args);
            }
            catch (CommandRejectedException ex)
            {
                // 业务互锁拒绝转为结构化 DeviceCommandResult.Rejected（由 ClientSession 转为 TaskFailed），不向外抛异常以免中断 TCP 会话
                return DeviceCommandResult.Rejected(ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return DeviceCommandResult.Rejected("INVALID_ARGS", $"任务参数无效：{ex.Message}");
            }

            if (plan is null)
                return DeviceCommandResult.Rejected("UNKNOWN_COMMAND", $"不支持的命令：{command}");

            var fault = _faultInjector.Evaluate();
            _willFail = fault != InjectedFault.None;
            _failureCode = fault switch
            {
                InjectedFault.Random => "RANDOM_FAULT",
                InjectedFault.Scheduled => "SCHEDULED_FAULT",
                _ => null,
            };
            _activeStepId = stepId;
            LastCommand = plan.Command;
            _remaining = plan.Duration;
            _pendingTarget = plan.TargetPosition;
            _pendingBatteryCost = plan.BatteryCost;

            State = DeviceState.Busy;
            ResetStatusReportTimerCore();
            OnCommandStarted();
            return DeviceCommandResult.Ok;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DeviceEvent> Tick(TimeSpan delta)
    {
        lock (_gate)
        {
            var events = new List<DeviceEvent>();
            // 先推进子类周期逻辑（如充电/待机耗电/关联设备脏标记），再结算到期任务步骤
            OnTick(delta, events);

            if (_activeStepId is not null)
            {
                _remaining -= delta;
                if (_remaining <= TimeSpan.Zero)
                {
                    var stepId = _activeStepId;
                    _activeStepId = null;
                    ApplyBatteryCost(_pendingBatteryCost);
                    // 故障任务只消耗电量，不结算目标位置，避免设备与关联设备（如轿厢内穿梭车）位置矛盾
                    if (!_willFail && _pendingTarget is not null)
                        CurrentPosition = _pendingTarget;
                    OnCommandFinished(events, !_willFail);

                    if (_willFail)
                    {
                        State = DeviceState.Fault;
                        events.Add(new TaskFailedEvent(DeviceId, stepId, _failureCode!, "模拟故障注入"));
                    }
                    else
                    {
                        State = DeviceState.Idle;
                        events.Add(new TaskCompletedEvent(DeviceId, stepId));
                    }

                    events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
                }
            }

            // 本 tick 已有本设备的事件驱动状态变更时重置周期计时器，避免同一 tick 重复上报；
            // 否则按 StatusReportIntervalSeconds 统一触发三类设备与全部状态的周期上报。
            if (events.Any(e => e is DeviceStatusChangedEvent
                && string.Equals(e.DeviceId, DeviceId, StringComparison.Ordinal)))
            {
                ResetStatusReportTimerCore();
            }
            else if (Parameters.StatusReportIntervalSeconds > 0 && delta > TimeSpan.Zero)
            {
                _sinceStatusReport += delta;
                var interval = TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds);
                if (_sinceStatusReport >= interval)
                {
                    ResetStatusReportTimerCore();
                    events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
                }
            }

            return events;
        }
    }

    /// <inheritdoc />
    public DeviceStatus Snapshot()
    {
        lock (_gate)
            return SnapshotCore();
    }

    /// <inheritdoc />
    public DeviceRuntimeSnapshot CaptureRuntimeState()
    {
        lock (_gate)
            return CaptureRuntimeStateCore();
    }

    /// <inheritdoc />
    public bool ClearFault()
    {
        lock (_gate)
        {
            if (State != DeviceState.Fault)
                return false;

            State = DeviceState.Idle;
            ResetStatusReportTimerCore();
            return true;
        }
    }

    /// <inheritdoc />
    public virtual void ResetToDefault()
    {
        lock (_gate)
        {
            ClearActiveCommandCore();
            State = DeviceState.Idle;
            CurrentPosition = InitialPosition;
            ResetStatusReportTimerCore();
            OnResetToDefault();
        }
    }

    /// <summary>解析命令并计算耗时、耗电与目标位置；不支持的命令返回 null。</summary>
    protected abstract DeviceCommandPlan? TryPlan(string command, JsonElement args);

    /// <summary>每步推进的附加逻辑（如充电），默认无操作。</summary>
    protected virtual void OnTick(TimeSpan delta, List<DeviceEvent> events) { }

    /// <summary>任务完成时扣减电量，默认无操作。</summary>
    protected virtual void ApplyBatteryCost(double cost) { }

    /// <summary>任务开始时的附加逻辑（如退出充电），默认无操作。</summary>
    protected virtual void OnCommandStarted() { }

    /// <summary>任务结束（成功或失败）时的附加逻辑（如更新载货/轿厢状态），默认无操作。</summary>
    protected virtual void OnCommandFinished(List<DeviceEvent> events, bool succeeded) { }

    /// <summary>默认复位时在设备锁内执行的子类附加清理逻辑，默认无操作。</summary>
    protected virtual void OnResetToDefault() { }

    /// <summary>在设备锁内重置周期性状态上报计时器（调用方须已持有设备锁）。</summary>
    protected void ResetStatusReportTimerCore() => _sinceStatusReport = TimeSpan.Zero;

    /// <summary>在设备锁内清空当前进行中命令状态（调用方须已持有设备锁）。</summary>
    protected void ClearActiveCommandCore()
    {
        _activeStepId = null;
        _remaining = TimeSpan.Zero;
        _willFail = false;
        _failureCode = null;
        _pendingTarget = null;
        _pendingBatteryCost = 0;
        LastCommand = null;
    }

    /// <summary>在设备锁内原子执行子类状态变更。</summary>
    protected void ExecuteLocked(Action action)
    {
        lock (_gate)
            action();
    }

    /// <summary>在设备锁内更新当前位置（供关联设备如提升机同步轿厢内穿梭车坐标）。</summary>
    protected void UpdatePosition(Position position)
    {
        lock (_gate)
            CurrentPosition = position;
    }

    /// <summary>将暂态 Busy 规范化为 Idle，避免进程重启后因无活动步骤而永久卡死。</summary>
    protected static DeviceState NormalizePersistedState(DeviceState state) =>
        state == DeviceState.Busy ? DeviceState.Idle : state;

    /// <summary>在设备锁内恢复基类状态与坐标（调用方须已持有设备锁）。</summary>
    protected void RestoreBaseStateCore(DeviceState state, Position position)
    {
        ClearActiveCommandCore();
        State = NormalizePersistedState(state);
        CurrentPosition = position;
        ResetStatusReportTimerCore();
    }

    /// <summary>在设备锁内生成协议状态快照，供子类追加专属字段。</summary>
    protected virtual DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition);

    /// <summary>在设备锁内生成持久化运行态快照，供子类追加专属字段。</summary>
    protected virtual DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition);
}
