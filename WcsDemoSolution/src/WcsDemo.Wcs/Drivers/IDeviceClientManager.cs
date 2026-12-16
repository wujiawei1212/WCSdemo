using System.Threading.Channels;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Drivers;

/// <summary>设备 TCP 连接端点定义。</summary>
public sealed record DeviceEndpoint(string DeviceId, DeviceKind Kind, int Port);

/// <summary>WCS 设备通信驱动门面（支持真实 TCP 与测试替身）。</summary>
public interface IDeviceClientManager : IAsyncDisposable
{
    /// <summary>汇聚全部设备入站事件与外部调度唤醒的只读通道。</summary>
    ChannelReader<DeviceChannelEvent> Events { get; }

    /// <summary>向引擎事件通道投递唤醒信号，促使主循环立即触发下一轮调度评估。</summary>
    void PostWakeup(string reason);

    /// <summary>按当前布局设备端点重建设备 TCP 连接池（先关闭旧连接再建立新连接）。</summary>
    Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken);

    /// <summary>向指定设备下发搬运/动作任务指令。</summary>
    Task<bool> SendTaskRequestAsync(
        string deviceId,
        string correlationId,
        string command,
        object args,
        CancellationToken cancellationToken);

    /// <summary>向指定设备下发清故障复位指令。</summary>
    Task<bool> SendClearFaultAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    /// <summary>向指定设备下发主动状态查询指令。</summary>
    Task<bool> SendStatusQueryAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    /// <summary>向指定设备下发人工复位至布局默认状态指令。</summary>
    Task<bool> SendResetDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>向指定输送线设备下发人工状态覆盖指令。</summary>
    Task<bool> SendSetConveyorStateAsync(
        string deviceId,
        DeviceState state,
        bool isLoaded,
        CancellationToken cancellationToken = default);

    /// <summary>向穿梭车下发主动停止充电指令。</summary>
    Task<bool> SendStopChargingAsync(
        string deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>查询指定设备当前是否处于 TCP 已连接状态。</summary>
    bool IsConnected(string deviceId);

    /// <summary>统计当前已建立 TCP 连接的设备数量。</summary>
    int GetConnectedCount();
}
