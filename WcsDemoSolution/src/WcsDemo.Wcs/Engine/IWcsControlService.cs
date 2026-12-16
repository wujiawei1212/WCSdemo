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
    /// <summary>查询当前布局全部设备的内存实时状态列表。</summary>
    Task<IReadOnlyList<DeviceViewDto>> ListDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>按设备编号查询单台设备的实时状态视图。</summary>
    Task<DeviceViewDto> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>查询当前所有活动空间预约条目（含物理占格、移动窗口与独占设备锁）。</summary>
    IReadOnlyList<ReservationViewDto> ListReservations();

    /// <summary>向指定设备发送清故障复位指令，并唤醒调度引擎。</summary>
    Task ClearFaultAsync(string deviceId, string? operatorName = null, CancellationToken cancellationToken = default);

    /// <summary>向指定设备发送主动状态查询报文。</summary>
    Task QueryStatusAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>人工将失败任务重新放回调度队列（同步校验关联单据及库位恢复前置条件）。</summary>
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

    /// <summary>人工介入：将单台设备恢复至当前布局默认状态（清任务、清预约、发复位、刷库并广播）。</summary>
    Task<DeviceViewDto> ResetDeviceAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);

    /// <summary>人工介入：覆盖输送线站台的运行状态（Idle/Fault）与载货标志。</summary>
    Task<DeviceViewDto> UpdateConveyorStateAsync(
        string deviceId,
        DeviceRunState state,
        bool isLoaded,
        string? operatorName = null,
        CancellationToken cancellationToken = default);
}
