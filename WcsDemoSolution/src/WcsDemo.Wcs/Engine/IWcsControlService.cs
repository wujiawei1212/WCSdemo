using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;

namespace WcsDemo.Wcs.Engine;

/// <summary>设备实时状态视图 DTO。</summary>
public sealed record DeviceViewDto(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    bool IsConnected,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    int? Row,
    int? Column,
    int? Layer,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTimeOffset UpdatedAt);

/// <summary>空间预约条目视图 DTO。</summary>
public sealed record ReservationViewDto(
    string ResourceKey,
    ReservationResourceType ResourceType,
    string DeviceId,
    long? TaskId,
    ReservationKind Kind,
    string Direction,
    DateTimeOffset AcquiredAt);

/// <summary>面向 API 的设备控制、预约查看与失败任务重发服务。</summary>
public interface IWcsControlService
{
    Task<IReadOnlyList<DeviceViewDto>> ListDevicesAsync(CancellationToken cancellationToken = default);

    Task<DeviceViewDto> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    IReadOnlyList<ReservationViewDto> ListReservations();

    Task ClearFaultAsync(string deviceId, string? operatorName = null, CancellationToken cancellationToken = default);

    Task QueryStatusAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<TransferTask> RequeueTaskAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);

    /// <summary>按搬运任务主键确认出库货物已从输送线搬离。</summary>
    Task<TransferTask> ConfirmTaskPickupAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);

    /// <summary>按输送线设备编号确认当前等待搬离的出库任务已完成取货。</summary>
    Task<TransferTask> ConfirmConveyorPickupAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);
}
