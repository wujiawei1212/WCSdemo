using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Layout;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>充电策略与全局仿真参数配置接口。</summary>
[ApiController]
[Route("api/v1/settings")]
public sealed class SettingsController(ISettingsService settingsService) : ControllerBase
{
    /// <summary>充电策略更新请求。</summary>
    public sealed record UpdateChargingPolicyRequest(
        double LowBatteryThreshold,
        double CriticalBatteryThreshold,
        double TargetChargeLevel,
        bool AllowChargeDuringTask,
        ChargingPriority ChargeTaskPriority,
        double ChargeInterruptibleThreshold = 50,
        double IdleChargeTriggerThreshold = 70,
        int IdleChargeDelayMinutes = 10);

    /// <summary>全局仿真参数更新请求。</summary>
    public sealed record UpdateSimulationSettingRequest(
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

    /// <summary>充电策略响应视图（<c>DeviceId</c> 为空表示全局默认策略，非空表示单车覆写策略）。</summary>
    public sealed record ChargingPolicyResponse(
        long Id,
        string? DeviceId,
        double LowBatteryThreshold,
        double CriticalBatteryThreshold,
        double TargetChargeLevel,
        bool AllowChargeDuringTask,
        ChargingPriority ChargeTaskPriority,
        double ChargeInterruptibleThreshold = 50,
        double IdleChargeTriggerThreshold = 70,
        int IdleChargeDelayMinutes = 10);

    /// <summary>全局仿真参数响应视图。</summary>
    public sealed record SimulationSettingResponse(
        long Id,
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

    /// <summary>查询全部充电策略（含全局默认策略与单车覆写策略）。</summary>
    [HttpGet("charging-policies")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ChargingPolicyResponse>>>> ListChargingPolicies(
        CancellationToken cancellationToken)
    {
        var policies = await settingsService.ListChargingPoliciesAsync(cancellationToken);
        var result = policies.Select(ToChargingPolicyResponse).ToArray();
        return Ok(ApiResponse<IReadOnlyList<ChargingPolicyResponse>>.Ok(result));
    }

    /// <summary>更新全局默认充电策略并双向同步仿真目标电量（仅管理员）。</summary>
    [HttpPut("charging-policy")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<ChargingPolicyResponse>>> UpdateGlobalChargingPolicy(
        [FromBody] UpdateChargingPolicyRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await settingsService.UpdateGlobalChargingPolicyAsync(
            ToChargingPolicyUpdate(request),
            User.Identity?.Name,
            cancellationToken);
        return Ok(ApiResponse<ChargingPolicyResponse>.Ok(
            ToChargingPolicyResponse(updated),
            "全局充电策略更新成功"));
    }

    /// <summary>新增或更新指定设备的充电策略覆写（仅管理员）。</summary>
    [HttpPut("charging-policies/{deviceId}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<ChargingPolicyResponse>>> UpsertDeviceChargingPolicy(
        string deviceId,
        [FromBody] UpdateChargingPolicyRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await settingsService.UpsertDeviceChargingPolicyAsync(
            deviceId,
            ToChargingPolicyUpdate(request),
            User.Identity?.Name,
            cancellationToken);
        return Ok(ApiResponse<ChargingPolicyResponse>.Ok(
            ToChargingPolicyResponse(updated),
            $"设备 {updated.DeviceId} 充电策略更新成功"));
    }

    /// <summary>读取全局仿真参数。</summary>
    [HttpGet("simulation")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<SimulationSettingResponse>>> GetSimulationSetting(
        CancellationToken cancellationToken)
    {
        var setting = await settingsService.GetSimulationSettingAsync(cancellationToken);
        return Ok(ApiResponse<SimulationSettingResponse>.Ok(ToSimulationSettingResponse(setting)));
    }

    /// <summary>更新全局仿真参数并双向同步全局充电目标电量（仅管理员）。</summary>
    [HttpPut("simulation")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<SimulationSettingResponse>>> UpdateSimulationSetting(
        [FromBody] UpdateSimulationSettingRequest request,
        CancellationToken cancellationToken)
    {
        var update = new SimulationSettingUpdate(
            request.TravelSecondsPerCell,
            request.ForkSecondsPerOperation,
            request.ConveyorSecondsPerSegment,
            request.LiftSecondsPerLayer,
            request.BatteryDrainPerCell,
            request.ForkBatteryDrain,
            request.ChargeRatePerSecond,
            request.TargetChargeLevel,
            request.StatusReportIntervalSeconds,
            request.RandomFailureRate,
            request.FailOnTaskNumber,
            request.WaitTimeoutSeconds,
            request.RerouteLimit,
            request.AutoConfirmOutboundPickup,
            request.StandbyBatteryDrainPerMinute);

        var updated = await settingsService.UpdateSimulationSettingAsync(
            update,
            User.Identity?.Name,
            cancellationToken);
        return Ok(ApiResponse<SimulationSettingResponse>.Ok(
            ToSimulationSettingResponse(updated),
            "全局仿真参数更新成功"));
    }

    private static ChargingPolicyUpdate ToChargingPolicyUpdate(UpdateChargingPolicyRequest request) =>
        new(
            request.LowBatteryThreshold,
            request.CriticalBatteryThreshold,
            request.TargetChargeLevel,
            request.AllowChargeDuringTask,
            request.ChargeTaskPriority,
            request.ChargeInterruptibleThreshold,
            request.IdleChargeTriggerThreshold,
            request.IdleChargeDelayMinutes);

    private static ChargingPolicyResponse ToChargingPolicyResponse(ChargingPolicy policy) =>
        new(
            policy.Id,
            policy.DeviceId,
            policy.LowBatteryThreshold,
            policy.CriticalBatteryThreshold,
            policy.TargetChargeLevel,
            policy.AllowChargeDuringTask,
            policy.ChargeTaskPriority,
            policy.ChargeInterruptibleThreshold,
            policy.IdleChargeTriggerThreshold,
            policy.IdleChargeDelayMinutes);

    private static SimulationSettingResponse ToSimulationSettingResponse(SimulationSetting setting) =>
        new(
            setting.Id,
            setting.TravelSecondsPerCell,
            setting.ForkSecondsPerOperation,
            setting.ConveyorSecondsPerSegment,
            setting.LiftSecondsPerLayer,
            setting.BatteryDrainPerCell,
            setting.ForkBatteryDrain,
            setting.ChargeRatePerSecond,
            setting.TargetChargeLevel,
            setting.StatusReportIntervalSeconds,
            setting.RandomFailureRate,
            setting.FailOnTaskNumber,
            setting.WaitTimeoutSeconds,
            setting.RerouteLimit,
            setting.AutoConfirmOutboundPickup,
            setting.StandbyBatteryDrainPerMinute);
}
