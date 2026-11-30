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

    WcsHealthSnapshot GetHealthSnapshot();
}
