using WcsDemo.Domain.Wcs;

namespace WcsDemo.Wcs.Engine;

/// <summary>WCS 引擎运行时健康快照（供 /health 探针读取）。</summary>
public sealed record WcsHealthSnapshot(
    bool Enabled,
    bool IsInitialized,
    int ConnectedDeviceCount,
    int TotalDeviceCount,
    int ActiveTaskCount,
    int ActiveReservationCount,
    long? CurrentLayoutVersionId,
    int? CurrentLayoutVersionNumber);

/// <summary>WebApi 与控制服务调用 WCS 引擎的内部控制契约。</summary>
public interface IWcsEngineControl
{
    void NotifyWakeup(string reason);

    Task RequestLayoutReloadAsync(CancellationToken cancellationToken = default);

    /// <summary>将出库人工确认搬离请求入队至 WCS 单循环执行；引擎未启用时返回 false。</summary>
    Task<bool> ConfirmConveyorPickupAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);

    /// <summary>将设备恢复至布局默认状态的请求入队至 WCS 单循环执行；引擎未启用时返回 false。</summary>
    Task<bool> ResetDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>将输送线站台状态人工覆盖请求入队至 WCS 单循环执行；引擎未启用时返回 false。</summary>
    Task<bool> UpdateConveyorStateAsync(
        string deviceId,
        DeviceRunState state,
        bool isLoaded,
        CancellationToken cancellationToken = default);

    WcsHealthSnapshot GetHealthSnapshot();
}
