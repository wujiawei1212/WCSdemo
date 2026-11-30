using Microsoft.AspNetCore.SignalR;
using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>基于 SignalR IHubContext 的实时监控事件广播器。</summary>
public sealed class SignalRMonitorNotifier(IHubContext<MonitorHub, IMonitorHubClient> hubContext)
    : IWcsMonitorNotifier
{
    public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.DeviceStatusChanged(payload);

    public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskProgress(payload);

    public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskCompleted(payload);

    public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskFailed(payload);

    public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.LayoutPublished(payload);

    public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskWaiting(payload);

    public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskRerouted(payload);

    public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.RelocationCreated(payload);
}
