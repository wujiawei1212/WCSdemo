using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>
/// 充电策略：DeviceId 为空表示全局默认策略，非空表示单车覆写。
/// <see cref="TargetChargeLevel"/> 为业务层目标电量的唯一事实来源（阶段 4 API 下发给模拟器时同步）。
/// </summary>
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
        ChargingPriority chargeTaskPriority = ChargingPriority.High,
        string? deviceId = null)
    {
        if (deviceId is not null && string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备覆写编号不能为空白");

        DeviceId = deviceId;
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority);
    }

    /// <summary>适用设备编号；为空表示全局默认策略。</summary>
    public string? DeviceId { get; private set; }

    public double LowBatteryThreshold { get; private set; }

    public double CriticalBatteryThreshold { get; private set; }

    /// <summary>目标电量（%）；为业务层与模拟器目标电量的唯一事实来源。</summary>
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
        if (!double.IsFinite(lowBatteryThreshold)
            || !double.IsFinite(criticalBatteryThreshold)
            || !double.IsFinite(targetChargeLevel))
            throw new DomainException("充电阈值必须为有效数值");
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
