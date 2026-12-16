using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>WCS 设备实时状态、空间预约视图与人工清故障控制接口。</summary>
[ApiController]
[Route("api/v1/devices")]
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class DevicesController(IWcsControlService wcsControl) : ControllerBase
{
    /// <summary>人工覆盖输送线站台状态请求 DTO。</summary>
    public sealed record UpdateConveyorStateRequest(DeviceRunState State, bool IsLoaded);

    /// <summary>查询全部设备实时状态。</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DeviceViewDto>>>> List(
        CancellationToken cancellationToken)
    {
        var devices = await wcsControl.ListDevicesAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<DeviceViewDto>>.Ok(devices));
    }

    /// <summary>查询当前有效空间预约视图。</summary>
    [HttpGet("reservations")]
    public ActionResult<ApiResponse<IReadOnlyList<ReservationViewDto>>> ListReservations()
    {
        var entries = wcsControl.ListReservations();
        return Ok(ApiResponse<IReadOnlyList<ReservationViewDto>>.Ok(entries));
    }

    /// <summary>按设备编号查询单台设备实时状态。</summary>
    [HttpGet("{deviceId}")]
    public async Task<ActionResult<ApiResponse<DeviceViewDto>>> GetById(
        string deviceId,
        CancellationToken cancellationToken)
    {
        var device = await wcsControl.GetDeviceAsync(deviceId, cancellationToken);
        return Ok(ApiResponse<DeviceViewDto>.Ok(device));
    }

    /// <summary>人工向设备发送清故障指令（操作员及以上）。</summary>
    /// <remarks>清故障操作需校验操作员及以上权限并记录操作人审计日志，由控制服务校验设备当前是否允许清故障。</remarks>
    [HttpPost("{deviceId}/clear-fault")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<object?>>> ClearFault(
        string deviceId,
        CancellationToken cancellationToken)
    {
        await wcsControl.ClearFaultAsync(deviceId, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<object?>.Ok(null, $"已向设备 {deviceId} 发送清故障指令"));
    }

    /// <summary>向设备发送状态主动查询指令（操作员及以上）。</summary>
    [HttpPost("{deviceId}/query-status")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<object?>>> QueryStatus(
        string deviceId,
        CancellationToken cancellationToken)
    {
        await wcsControl.QueryStatusAsync(deviceId, cancellationToken);
        return Ok(ApiResponse<object?>.Ok(null, $"已向设备 {deviceId} 发送状态查询"));
    }

    /// <summary>按输送线设备编号人工确认出库货物已搬离（操作员及以上）。</summary>
    /// <remarks>用于手动出库确认模式下解除出库口占用并推进关联出库搬运任务完成。</remarks>
    [HttpPost("{deviceId}/confirm-pickup")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<TasksController.TransferTaskResponse>>> ConfirmPickup(
        string deviceId,
        CancellationToken cancellationToken)
    {
        var task = await wcsControl.ConfirmConveyorPickupAsync(deviceId, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<TasksController.TransferTaskResponse>.Ok(
            TasksController.ToTaskResponse(task),
            $"已确认出库口 {deviceId} 货物搬离，任务 {task.TaskNo} 已完成"));
    }

    /// <summary>人工恢复单台设备为当前布局默认状态（操作员及以上）。</summary>
    /// <remarks>用于异常人工恢复，由控制服务校验设备是否仍关联活动任务以免破坏在途调度状态。</remarks>
    [HttpPost("{deviceId}/reset")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<DeviceViewDto>>> ResetDevice(
        string deviceId,
        CancellationToken cancellationToken)
    {
        var device = await wcsControl.ResetDeviceAsync(deviceId, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<DeviceViewDto>.Ok(device, $"设备 {device.DeviceId} 已恢复默认状态"));
    }

    /// <summary>人工修改输送线站台状态与载货标志（操作员及以上）。</summary>
    /// <remarks>仅用于人工恢复被错误占用的输送线站台，由控制服务校验目标设备类型及在途任务保护边界。</remarks>
    [HttpPut("{deviceId}/conveyor-state")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<DeviceViewDto>>> UpdateConveyorState(
        string deviceId,
        [FromBody] UpdateConveyorStateRequest request,
        CancellationToken cancellationToken)
    {
        var device = await wcsControl.UpdateConveyorStateAsync(
            deviceId,
            request.State,
            request.IsLoaded,
            User.Identity?.Name,
            cancellationToken);
        return Ok(ApiResponse<DeviceViewDto>.Ok(device, $"输送线 {device.DeviceId} 状态已更新"));
    }
}
