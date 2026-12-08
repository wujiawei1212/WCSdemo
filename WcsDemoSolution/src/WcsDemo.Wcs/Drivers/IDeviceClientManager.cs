using System.Threading.Channels;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Drivers;

/// <summary>设备 TCP 连接端点定义。</summary>
public sealed record DeviceEndpoint(string DeviceId, DeviceKind Kind, int Port);

/// <summary>WCS 设备通信驱动门面（支持真实 TCP 与测试替身）。</summary>
public interface IDeviceClientManager : IAsyncDisposable
{
    ChannelReader<DeviceChannelEvent> Events { get; }

    void PostWakeup(string reason);

    Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken);

    Task<bool> SendTaskRequestAsync(
        string deviceId,
        string correlationId,
        string command,
        object args,
        CancellationToken cancellationToken);

    Task<bool> SendClearFaultAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    Task<bool> SendStatusQueryAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    Task<bool> SendResetDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default);

    Task<bool> SendSetConveyorStateAsync(
        string deviceId,
        DeviceState state,
        bool isLoaded,
        CancellationToken cancellationToken = default);

    /// <summary>向穿梭车下发主动停止充电指令。</summary>
    Task<bool> SendStopChargingAsync(
        string deviceId,
        CancellationToken cancellationToken = default);

    bool IsConnected(string deviceId);

    int GetConnectedCount();
}
