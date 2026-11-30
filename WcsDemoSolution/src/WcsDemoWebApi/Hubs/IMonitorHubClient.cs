using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>SignalR 监控大屏客户端强类型方法契约（方法名对齐设计 8.3）。</summary>
public interface IMonitorHubClient
{
    Task DeviceStatusChanged(DeviceStatusChangedEvent payload);
    Task TaskProgress(TaskProgressEvent payload);
    Task TaskCompleted(TaskTerminalEvent payload);
    Task TaskFailed(TaskTerminalEvent payload);
    Task LayoutPublished(LayoutPublishedEvent payload);
    Task TaskWaiting(TaskWaitingEvent payload);
    Task TaskRerouted(TaskReroutedEvent payload);
    Task RelocationCreated(RelocationCreatedEvent payload);
}
