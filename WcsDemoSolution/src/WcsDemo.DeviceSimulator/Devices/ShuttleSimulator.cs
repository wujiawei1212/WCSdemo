using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>穿梭车：命令 Fetch/Store/MoveTo，停靠充电桩时自动充电。</summary>
public sealed class ShuttleSimulator : SimulatedDeviceBase
{
    private readonly IReadOnlyCollection<ChargingStationSpec> _chargingStations;
    private TimeSpan _sinceStatusReport;

    public ShuttleSimulator(
        DeviceSpec spec,
        IReadOnlyCollection<ChargingStationSpec> chargingStations,
        SimulationParameters parameters,
        FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
        _chargingStations = chargingStations;
        BatteryLevel = Math.Clamp(spec.InitialBattery, 0, 100);
    }

    public double BatteryLevel { get; private set; }

    public ChargingState ChargingState { get; private set; } = ChargingState.NotCharging;

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        var isMoveOnly = string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase);
        var isFork = string.Equals(command, "Fetch", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(command, "Store", StringComparison.OrdinalIgnoreCase);
        if (!isMoveOnly && !isFork)
            return null;

        var target = new Position(CurrentPosition.Row,
            args.GetProperty("column").GetInt32(),
            args.GetProperty("layer").GetInt32());
        var cells = Math.Abs(target.Column - CurrentPosition.Column)
                    + Math.Abs(target.Layer - CurrentPosition.Layer);

        var seconds = cells * Parameters.TravelSecondsPerCell;
        var drain = cells * Parameters.BatteryDrainPerCell;
        if (isFork)
        {
            seconds += Parameters.ForkSecondsPerOperation;
            drain += Parameters.ForkBatteryDrain;
        }

        return new DeviceCommandPlan(command, TimeSpan.FromSeconds(seconds), drain, target);
    }

    protected override void ApplyBatteryCost(double cost) =>
        BatteryLevel = BatteryModel.Drain(BatteryLevel, cost);

    protected override void OnCommandStarted() =>
        ChargingState = ChargingState.NotCharging;

    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        if (State is DeviceState.Busy or DeviceState.Fault)
            return;

        var atStation = _chargingStations.Any(s =>
            s.Layer == CurrentPosition.Layer && s.Column == CurrentPosition.Column);

        if (!atStation)
        {
            if (ChargingState != ChargingState.NotCharging)
            {
                ChargingState = ChargingState.NotCharging;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            if (State != DeviceState.Idle || ChargingState != ChargingState.FullyCharged)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (State != DeviceState.Charging)
        {
            State = DeviceState.Charging;
            ChargingState = ChargingState.Charging;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }

        BatteryLevel = BatteryModel.Charge(BatteryLevel, Parameters.ChargeRatePerSecond, delta);
        _sinceStatusReport += delta;

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            BatteryLevel = Parameters.TargetChargeLevel;
            State = DeviceState.Idle;
            ChargingState = ChargingState.FullyCharged;
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
        else if (_sinceStatusReport >= TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds))
        {
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
    }

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, BatteryLevel, ChargingState);
}
