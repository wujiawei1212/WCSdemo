using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>全局充电策略（预留每车覆写）。</summary>
public sealed class ChargingPolicy : Entity
{
    private ChargingPolicy()
    {
    }

    public ChargingPolicy(
        double lowBatteryThreshold = 20,
        double criticalBatteryThreshold = 10,
        double targetChargeLevel = 90,
        bool allowChargeDuringTask = false,
        ChargingPriority chargeTaskPriority = ChargingPriority.High)
    {
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority);
    }

    public double LowBatteryThreshold { get; private set; }

    public double CriticalBatteryThreshold { get; private set; }

    public double TargetChargeLevel { get; private set; }

    public bool AllowChargeDuringTask { get; private set; }

    public ChargingPriority ChargeTaskPriority { get; private set; }

    public void Update(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority)
    {
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority);
    }

    private void SetValues(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority)
    {
        if (lowBatteryThreshold is < 0 or > 100
            || criticalBatteryThreshold is < 0 or > 100
            || targetChargeLevel is < 0 or > 100)
            throw new DomainException("充电阈值必须在 0–100 之间");
        if (criticalBatteryThreshold > lowBatteryThreshold || lowBatteryThreshold > targetChargeLevel)
            throw new DomainException("充电阈值必须满足 紧急 ≤ 低电量 ≤ 目标电量");

        LowBatteryThreshold = lowBatteryThreshold;
        CriticalBatteryThreshold = criticalBatteryThreshold;
        TargetChargeLevel = targetChargeLevel;
        AllowChargeDuringTask = allowChargeDuringTask;
        ChargeTaskPriority = chargeTaskPriority;
    }
}
