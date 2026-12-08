using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;

namespace WcsDemo.Wms.Services;

/// <summary>充电策略更新请求。</summary>
public sealed record ChargingPolicyUpdate(
    double LowBatteryThreshold,
    double CriticalBatteryThreshold,
    double TargetChargeLevel,
    bool AllowChargeDuringTask,
    ChargingPriority ChargeTaskPriority,
    double ChargeInterruptibleThreshold = 50,
    double IdleChargeTriggerThreshold = 70,
    int IdleChargeDelayMinutes = 10);

/// <summary>全局仿真参数更新请求。</summary>
public sealed record SimulationSettingUpdate(
    double TravelSecondsPerCell,
    double ForkSecondsPerOperation,
    double ConveyorSecondsPerSegment,
    double LiftSecondsPerLayer,
    double BatteryDrainPerCell,
    double ForkBatteryDrain,
    double ChargeRatePerSecond,
    double TargetChargeLevel,
    int StatusReportIntervalSeconds,
    double RandomFailureRate,
    int FailOnTaskNumber,
    int WaitTimeoutSeconds,
    int RerouteLimit,
    bool AutoConfirmOutboundPickup = true,
    double StandbyBatteryDrainPerMinute = 1.0);

/// <summary>充电策略与全局仿真参数管理服务。</summary>
public interface ISettingsService
{
    Task<ChargingPolicy> GetGlobalChargingPolicyAsync(CancellationToken ct = default);

    Task<IReadOnlyList<ChargingPolicy>> ListChargingPoliciesAsync(CancellationToken ct = default);

    Task<ChargingPolicy> UpdateGlobalChargingPolicyAsync(
        ChargingPolicyUpdate update,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<ChargingPolicy> UpsertDeviceChargingPolicyAsync(
        string deviceId,
        ChargingPolicyUpdate update,
        string? operatorName = null,
        CancellationToken ct = default);

    Task<SimulationSetting> GetSimulationSettingAsync(CancellationToken ct = default);

    Task<SimulationSetting> UpdateSimulationSettingAsync(
        SimulationSettingUpdate update,
        string? operatorName = null,
        CancellationToken ct = default);
}

public sealed class SettingsService(
    IChargingPolicyRepository chargingPolicies,
    ISimulationSettingRepository simulationSettings,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : ISettingsService
{
    public async Task<ChargingPolicy> GetGlobalChargingPolicyAsync(CancellationToken ct = default)
    {
        var policy = await chargingPolicies.GetGlobalAsync(ct);
        if (policy is not null)
            return policy;

        // 首次读取时按仿真参数当前目标电量（或默认值 90）初始化全局充电策略
        var sim = await simulationSettings.GetAsync(ct);
        policy = sim is not null
            ? new ChargingPolicy(targetChargeLevel: sim.TargetChargeLevel)
            : new ChargingPolicy();
        await chargingPolicies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return policy;
    }

    public async Task<IReadOnlyList<ChargingPolicy>> ListChargingPoliciesAsync(CancellationToken ct = default)
    {
        await GetGlobalChargingPolicyAsync(ct);
        return await chargingPolicies.ListAllAsync(ct);
    }

    public async Task<ChargingPolicy> UpdateGlobalChargingPolicyAsync(
        ChargingPolicyUpdate update,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var policy = await chargingPolicies.GetGlobalAsync(ct);
        if (policy is null)
        {
            policy = new ChargingPolicy(
                update.LowBatteryThreshold,
                update.CriticalBatteryThreshold,
                update.TargetChargeLevel,
                update.AllowChargeDuringTask,
                update.ChargeTaskPriority,
                deviceId: null,
                update.ChargeInterruptibleThreshold,
                update.IdleChargeTriggerThreshold,
                update.IdleChargeDelayMinutes);
            await chargingPolicies.AddAsync(policy, ct);
        }
        else
        {
            policy.Update(
                update.LowBatteryThreshold,
                update.CriticalBatteryThreshold,
                update.TargetChargeLevel,
                update.AllowChargeDuringTask,
                update.ChargeTaskPriority,
                update.ChargeInterruptibleThreshold,
                update.IdleChargeTriggerThreshold,
                update.IdleChargeDelayMinutes);
        }

        // 双向同步 SimulationSetting.TargetChargeLevel（保留既有 AutoConfirmOutboundPickup 与 StandbyBatteryDrainPerMinute）
        var sim = await simulationSettings.GetAsync(ct);
        if (sim is null)
        {
            sim = new SimulationSetting(targetChargeLevel: policy.TargetChargeLevel);
            await simulationSettings.AddAsync(sim, ct);
        }
        else
        {
            sim.Update(
                sim.TravelSecondsPerCell,
                sim.ForkSecondsPerOperation,
                sim.ConveyorSecondsPerSegment,
                sim.LiftSecondsPerLayer,
                sim.BatteryDrainPerCell,
                sim.ForkBatteryDrain,
                sim.ChargeRatePerSecond,
                policy.TargetChargeLevel,
                sim.StatusReportIntervalSeconds,
                sim.RandomFailureRate,
                sim.FailOnTaskNumber,
                sim.WaitTimeoutSeconds,
                sim.RerouteLimit,
                sim.AutoConfirmOutboundPickup,
                sim.StandbyBatteryDrainPerMinute);
        }

        await operationLogs.AddAsync(
            new OperationLog(
                "Settings",
                $"更新全局充电策略（紧急={policy.CriticalBatteryThreshold}%，低电量={policy.LowBatteryThreshold}%，可中断={policy.ChargeInterruptibleThreshold}%，闲时触发={policy.IdleChargeTriggerThreshold}%/{policy.IdleChargeDelayMinutes}min，目标={policy.TargetChargeLevel}%）",
                operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return policy;
    }

    public async Task<ChargingPolicy> UpsertDeviceChargingPolicyAsync(
        string deviceId,
        ChargingPolicyUpdate update,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalizedDeviceId = deviceId.Trim();
        if (normalizedDeviceId.Length > 32)
            throw new DomainException("设备编号长度不能超过 32");

        var policy = await chargingPolicies.GetByDeviceAsync(normalizedDeviceId, ct);
        if (policy is null)
        {
            policy = new ChargingPolicy(
                update.LowBatteryThreshold,
                update.CriticalBatteryThreshold,
                update.TargetChargeLevel,
                update.AllowChargeDuringTask,
                update.ChargeTaskPriority,
                normalizedDeviceId,
                update.ChargeInterruptibleThreshold,
                update.IdleChargeTriggerThreshold,
                update.IdleChargeDelayMinutes);
            await chargingPolicies.AddAsync(policy, ct);
        }
        else
        {
            policy.Update(
                update.LowBatteryThreshold,
                update.CriticalBatteryThreshold,
                update.TargetChargeLevel,
                update.AllowChargeDuringTask,
                update.ChargeTaskPriority,
                update.ChargeInterruptibleThreshold,
                update.IdleChargeTriggerThreshold,
                update.IdleChargeDelayMinutes);
        }

        await operationLogs.AddAsync(
            new OperationLog(
                "Settings",
                $"更新设备 {normalizedDeviceId} 充电策略（紧急={policy.CriticalBatteryThreshold}%，低电量={policy.LowBatteryThreshold}%，可中断={policy.ChargeInterruptibleThreshold}%，闲时触发={policy.IdleChargeTriggerThreshold}%/{policy.IdleChargeDelayMinutes}min，目标={policy.TargetChargeLevel}%）",
                operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return policy;
    }

    public async Task<SimulationSetting> GetSimulationSettingAsync(CancellationToken ct = default)
    {
        var sim = await simulationSettings.GetAsync(ct);
        if (sim is not null)
            return sim;

        // 首次读取时与全局 ChargingPolicy.TargetChargeLevel 对齐
        var globalPolicy = await chargingPolicies.GetGlobalAsync(ct);
        sim = globalPolicy is not null
            ? new SimulationSetting(targetChargeLevel: globalPolicy.TargetChargeLevel)
            : new SimulationSetting();
        await simulationSettings.AddAsync(sim, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return sim;
    }

    public async Task<SimulationSetting> UpdateSimulationSettingAsync(
        SimulationSettingUpdate update,
        string? operatorName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        // 先校验仿真参数本身与全局充电阈值（紧急 ≤ 低电量 < 可中断 < 闲时触发 ≤ 目标电量），防止失败时污染已跟踪实体
        var candidate = new SimulationSetting(
            update.TravelSecondsPerCell,
            update.ForkSecondsPerOperation,
            update.ConveyorSecondsPerSegment,
            update.LiftSecondsPerLayer,
            update.BatteryDrainPerCell,
            update.ForkBatteryDrain,
            update.ChargeRatePerSecond,
            update.TargetChargeLevel,
            update.StatusReportIntervalSeconds,
            update.RandomFailureRate,
            update.FailOnTaskNumber,
            update.WaitTimeoutSeconds,
            update.RerouteLimit,
            update.AutoConfirmOutboundPickup,
            update.StandbyBatteryDrainPerMinute);

        var globalPolicy = await chargingPolicies.GetGlobalAsync(ct);
        if (globalPolicy is null)
        {
            globalPolicy = new ChargingPolicy(targetChargeLevel: update.TargetChargeLevel);
            await chargingPolicies.AddAsync(globalPolicy, ct);
        }
        else
        {
            globalPolicy.Update(
                globalPolicy.LowBatteryThreshold,
                globalPolicy.CriticalBatteryThreshold,
                update.TargetChargeLevel,
                globalPolicy.AllowChargeDuringTask,
                globalPolicy.ChargeTaskPriority,
                globalPolicy.ChargeInterruptibleThreshold,
                globalPolicy.IdleChargeTriggerThreshold,
                globalPolicy.IdleChargeDelayMinutes);
        }

        var sim = await simulationSettings.GetAsync(ct);
        if (sim is null)
        {
            sim = candidate;
            await simulationSettings.AddAsync(sim, ct);
        }
        else
        {
            sim.Update(
                update.TravelSecondsPerCell,
                update.ForkSecondsPerOperation,
                update.ConveyorSecondsPerSegment,
                update.LiftSecondsPerLayer,
                update.BatteryDrainPerCell,
                update.ForkBatteryDrain,
                update.ChargeRatePerSecond,
                update.TargetChargeLevel,
                update.StatusReportIntervalSeconds,
                update.RandomFailureRate,
                update.FailOnTaskNumber,
                update.WaitTimeoutSeconds,
                update.RerouteLimit,
                update.AutoConfirmOutboundPickup,
                update.StandbyBatteryDrainPerMinute);
        }

        await operationLogs.AddAsync(
            new OperationLog(
                "Settings",
                $"更新全局仿真参数（目标电量={sim.TargetChargeLevel}%，单格耗时={sim.TravelSecondsPerCell}s，待机耗电={sim.StandbyBatteryDrainPerMinute}%/min，出库自动确认取货={(sim.AutoConfirmOutboundPickup ? "开启" : "关闭")}）",
                operatorName),
            ct);
        await unitOfWork.SaveChangesAsync(ct);
        return sim;
    }
}
