using WcsDemo.Contracts.Devices;

namespace WcsDemo.Wcs.Drivers;

/// <summary>
/// WCS 引擎统一事件通道基类（所有 TCP 报文与控制唤醒均汇聚到单消费循环）。
/// </summary>
/// <remarks>
/// 通过单一无界 <see cref="System.Threading.Channels.Channel{T}"/> 汇聚多条设备连接的并发收包事件，
/// 使 <c>WcsEngine</c> 无需跨任务/跨设备加锁即可串行推进状态机与空间预约。
/// </remarks>
public abstract record DeviceChannelEvent(DateTimeOffset OccurredAt);

/// <summary>设备 TCP 连接建立成功事件。</summary>
public sealed record DeviceConnectedEvent(
    string DeviceId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>设备 TCP 连接断开事件。</summary>
public sealed record DeviceDisconnectedEvent(
    string DeviceId,
    string Reason,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>收到设备状态上报事件。</summary>
public sealed record DeviceStatusReportedEvent(
    string DeviceId,
    DeviceStatus Status,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>设备确认接收任务指令事件。</summary>
public sealed record DeviceTaskAcceptedEvent(
    string DeviceId,
    string CorrelationId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>设备完成任务步骤事件。</summary>
public sealed record DeviceTaskCompletedEvent(
    string DeviceId,
    string CorrelationId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>设备执行任务失败事件。</summary>
public sealed record DeviceTaskFailedEvent(
    string DeviceId,
    string CorrelationId,
    string ErrorCode,
    string Message,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

/// <summary>引擎调度唤醒事件。</summary>
public sealed record EngineWakeupEvent(
    string Reason,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);
