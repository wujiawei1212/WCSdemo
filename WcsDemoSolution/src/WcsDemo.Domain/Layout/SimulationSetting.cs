using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>全局仿真参数（耗时、耗电、充电、故障注入、等待与改道阈值）。</summary>
public sealed class SimulationSetting : Entity
{
    private SimulationSetting()
    {
    }

    public SimulationSetting(
        double travelSecondsPerCell = 1.0,
        double forkSecondsPerOperation = 2.0,
        double conveyorSecondsPerSegment = 1.5,
        double liftSecondsPerLayer = 4.0,
        double batteryDrainPerCell = 0.2,
        double forkBatteryDrain = 0.5,
        double chargeRatePerSecond = 0.5,
        double targetChargeLevel = 90,
        int statusReportIntervalSeconds = 5,
        double randomFailureRate = 0.01,
        int failOnTaskNumber = 0,
        int waitTimeoutSeconds = 60,
        int rerouteLimit = 1,
        bool autoConfirmOutboundPickup = true,
        double standbyBatteryDrainPerMinute = 1.0)
    {
        SetValues(travelSecondsPerCell, forkSecondsPerOperation, conveyorSecondsPerSegment,
            liftSecondsPerLayer, batteryDrainPerCell, forkBatteryDrain, chargeRatePerSecond,
            targetChargeLevel, statusReportIntervalSeconds, randomFailureRate,
            failOnTaskNumber, waitTimeoutSeconds, rerouteLimit, autoConfirmOutboundPickup,
            standbyBatteryDrainPerMinute);
    }

    public double TravelSecondsPerCell { get; private set; }

    public double ForkSecondsPerOperation { get; private set; }

    public double ConveyorSecondsPerSegment { get; private set; }

    public double LiftSecondsPerLayer { get; private set; }

    public double BatteryDrainPerCell { get; private set; }

    public double ForkBatteryDrain { get; private set; }

    public double ChargeRatePerSecond { get; private set; }

    public double TargetChargeLevel { get; private set; }

    public int StatusReportIntervalSeconds { get; private set; }

    public double RandomFailureRate { get; private set; }

    public int FailOnTaskNumber { get; private set; }

    public int WaitTimeoutSeconds { get; private set; }

    public int RerouteLimit { get; private set; }

    /// <summary>出库送达出库口后是否自动确认取货（关闭后需人工确认取货）。</summary>
    public bool AutoConfirmOutboundPickup { get; private set; } = true;

    /// <summary>穿梭车空闲待机耗电速率（%/min）；0 表示关闭待机耗电。</summary>
    public double StandbyBatteryDrainPerMinute { get; private set; } = 1.0;

    public void Update(
        double travelSecondsPerCell,
        double forkSecondsPerOperation,
        double conveyorSecondsPerSegment,
        double liftSecondsPerLayer,
        double batteryDrainPerCell,
        double forkBatteryDrain,
        double chargeRatePerSecond,
        double targetChargeLevel,
        int statusReportIntervalSeconds,
        double randomFailureRate,
        int failOnTaskNumber,
        int waitTimeoutSeconds,
        int rerouteLimit,
        bool autoConfirmOutboundPickup = true,
        double standbyBatteryDrainPerMinute = 1.0)
    {
        SetValues(travelSecondsPerCell, forkSecondsPerOperation, conveyorSecondsPerSegment,
            liftSecondsPerLayer, batteryDrainPerCell, forkBatteryDrain, chargeRatePerSecond,
            targetChargeLevel, statusReportIntervalSeconds, randomFailureRate,
            failOnTaskNumber, waitTimeoutSeconds, rerouteLimit, autoConfirmOutboundPickup,
            standbyBatteryDrainPerMinute);
    }

    private void SetValues(
        double travelSecondsPerCell,
        double forkSecondsPerOperation,
        double conveyorSecondsPerSegment,
        double liftSecondsPerLayer,
        double batteryDrainPerCell,
        double forkBatteryDrain,
        double chargeRatePerSecond,
        double targetChargeLevel,
        int statusReportIntervalSeconds,
        double randomFailureRate,
        int failOnTaskNumber,
        int waitTimeoutSeconds,
        int rerouteLimit,
        bool autoConfirmOutboundPickup = true,
        double standbyBatteryDrainPerMinute = 1.0)
    {
        if (!double.IsFinite(travelSecondsPerCell)
            || !double.IsFinite(forkSecondsPerOperation)
            || !double.IsFinite(conveyorSecondsPerSegment)
            || !double.IsFinite(liftSecondsPerLayer)
            || !double.IsFinite(batteryDrainPerCell)
            || !double.IsFinite(forkBatteryDrain)
            || !double.IsFinite(chargeRatePerSecond)
            || !double.IsFinite(targetChargeLevel)
            || !double.IsFinite(randomFailureRate)
            || !double.IsFinite(standbyBatteryDrainPerMinute))
            throw new DomainException("仿真参数必须为有限数值");
        if (travelSecondsPerCell <= 0
            || conveyorSecondsPerSegment <= 0
            || liftSecondsPerLayer <= 0
            || chargeRatePerSecond <= 0
            || statusReportIntervalSeconds <= 0
            || waitTimeoutSeconds <= 0)
            throw new DomainException("耗时/充电速率/上报间隔/等待超时必须大于 0");
        if (forkSecondsPerOperation < 0 || batteryDrainPerCell < 0 || forkBatteryDrain < 0)
            throw new DomainException("叉取耗时与耗电不能为负");
        if (standbyBatteryDrainPerMinute < 0)
            throw new DomainException("待机耗电速率不能为负");
        if (targetChargeLevel is < 0 or > 100)
            throw new DomainException("目标电量必须在 0–100 之间");
        if (randomFailureRate is < 0 or > 1)
            throw new DomainException("随机故障概率必须在 0–1 之间");
        if (failOnTaskNumber < 0 || rerouteLimit < 0)
            throw new DomainException("故障注入序号与改道阈值不能为负");

        TravelSecondsPerCell = travelSecondsPerCell;
        ForkSecondsPerOperation = forkSecondsPerOperation;
        ConveyorSecondsPerSegment = conveyorSecondsPerSegment;
        LiftSecondsPerLayer = liftSecondsPerLayer;
        BatteryDrainPerCell = batteryDrainPerCell;
        ForkBatteryDrain = forkBatteryDrain;
        ChargeRatePerSecond = chargeRatePerSecond;
        TargetChargeLevel = targetChargeLevel;
        StatusReportIntervalSeconds = statusReportIntervalSeconds;
        RandomFailureRate = randomFailureRate;
        FailOnTaskNumber = failOnTaskNumber;
        WaitTimeoutSeconds = waitTimeoutSeconds;
        RerouteLimit = rerouteLimit;
        AutoConfirmOutboundPickup = autoConfirmOutboundPickup;
        StandbyBatteryDrainPerMinute = standbyBatteryDrainPerMinute;
    }
}
