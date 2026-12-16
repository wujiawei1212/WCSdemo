using Microsoft.AspNetCore.SignalR;
using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>
/// 基于 SignalR <c>IHubContext</c> 的实时监控事件广播器，
/// 实现领域层 <see cref="IWcsMonitorNotifier"/> 并将 WCS 调度事件全量推送给所有在线监控大屏。
/// </summary>
public sealed class SignalRMonitorNotifier(IHubContext<MonitorHub, IMonitorHubClient> hubContext)
    : IWcsMonitorNotifier
{
    /// <inheritdoc />
    public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.DeviceStatusChanged(payload);

    /// <inheritdoc />
    public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskProgress(payload);

    /// <inheritdoc />
    public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskCompleted(payload);

    /// <inheritdoc />
    public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskFailed(payload);

    /// <inheritdoc />
    public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.LayoutPublished(payload);

    /// <inheritdoc />
    public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskWaiting(payload);

    /// <inheritdoc />
    public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskRerouted(payload);

    /// <inheritdoc />
    public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.RelocationCreated(payload);
}
