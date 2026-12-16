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

    /// <summary>创建充电策略（<paramref name="deviceId"/> 为空表示全局默认策略）。</summary>
    public ChargingPolicy(
        double lowBatteryThreshold = 20,
        double criticalBatteryThreshold = 10,
        double targetChargeLevel = 90,
        bool allowChargeDuringTask = false,
        ChargingPriority chargeTaskPriority = ChargingPriority.High,
        string? deviceId = null,
        double chargeInterruptibleThreshold = 50,
        double idleChargeTriggerThreshold = 70,
        int idleChargeDelayMinutes = 10)
    {
        if (deviceId is not null && string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备覆写编号不能为空白");

        DeviceId = deviceId;
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority,
            chargeInterruptibleThreshold, idleChargeTriggerThreshold, idleChargeDelayMinutes);
    }

    /// <summary>适用设备编号；为空表示全局默认策略。</summary>
    public string? DeviceId { get; private set; }

    /// <summary>低电量预警阈值（%），低于该值且闲时可触发常规充电。</summary>
    public double LowBatteryThreshold { get; private set; }

    /// <summary>紧急低电量阈值（%），低于该值时强制优先充电。</summary>
    public double CriticalBatteryThreshold { get; private set; }

    /// <summary>充电中可被业务任务中断的最低电量阈值（%）。</summary>
    public double ChargeInterruptibleThreshold { get; private set; } = 50;

    /// <summary>闲时主动充电触发电量阈值（%）。</summary>
    public double IdleChargeTriggerThreshold { get; private set; } = 70;

    /// <summary>闲时主动充电触发前需连续空闲的等待时长（分钟）；0 表示空闲立即触发。</summary>
    public int IdleChargeDelayMinutes { get; private set; } = 10;

    /// <summary>目标电量（%）；为业务层与模拟器目标电量的唯一事实来源。</summary>
    public double TargetChargeLevel { get; private set; }

    /// <summary>是否允许在任务间隙低电量时插队充电。</summary>
    public bool AllowChargeDuringTask { get; private set; }

    /// <summary>自动生成的充电任务调度优先级。</summary>
    public ChargingPriority ChargeTaskPriority { get; private set; }

    /// <summary>更新充电策略阈值与优先级配置。</summary>
    public void Update(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority,
        double chargeInterruptibleThreshold = 50,
        double idleChargeTriggerThreshold = 70,
        int idleChargeDelayMinutes = 10)
    {
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority,
            chargeInterruptibleThreshold, idleChargeTriggerThreshold, idleChargeDelayMinutes);
    }

    private void SetValues(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority,
        double chargeInterruptibleThreshold,
        double idleChargeTriggerThreshold,
        int idleChargeDelayMinutes)
    {
        if (!double.IsFinite(lowBatteryThreshold)
            || !double.IsFinite(criticalBatteryThreshold)
            || !double.IsFinite(targetChargeLevel)
            || !double.IsFinite(chargeInterruptibleThreshold)
            || !double.IsFinite(idleChargeTriggerThreshold))
            throw new DomainException("充电阈值必须为有效数值");
        if (lowBatteryThreshold is < 0 or > 100
            || criticalBatteryThreshold is < 0 or > 100
            || targetChargeLevel is < 0 or > 100
            || chargeInterruptibleThreshold is < 0 or > 100
            || idleChargeTriggerThreshold is < 0 or > 100)
            throw new DomainException("充电阈值必须在 0–100 之间");
        // 强制保持各电量阈值单调有序（非交叉）区间，避免低电量、可中断与闲时充电判断交叉冲突。
        if (criticalBatteryThreshold > lowBatteryThreshold
            || lowBatteryThreshold >= chargeInterruptibleThreshold
            || chargeInterruptibleThreshold >= idleChargeTriggerThreshold
            || idleChargeTriggerThreshold > targetChargeLevel)
            throw new DomainException("充电阈值必须满足 0 ≤ 紧急 ≤ 低电量 < 可中断充电 < 闲时充电触发 ≤ 目标电量 ≤ 100");
        if (idleChargeDelayMinutes < 0)
            throw new DomainException("闲时充电等待时长不能为负");

        LowBatteryThreshold = lowBatteryThreshold;
        CriticalBatteryThreshold = criticalBatteryThreshold;
        ChargeInterruptibleThreshold = chargeInterruptibleThreshold;
        IdleChargeTriggerThreshold = idleChargeTriggerThreshold;
        IdleChargeDelayMinutes = idleChargeDelayMinutes;
        TargetChargeLevel = targetChargeLevel;
        AllowChargeDuringTask = allowChargeDuringTask;
        ChargeTaskPriority = chargeTaskPriority;
    }
}
