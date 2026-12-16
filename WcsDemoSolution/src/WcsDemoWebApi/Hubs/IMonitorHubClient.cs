using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>SignalR 监控大屏客户端强类型推送方法契约。</summary>
public interface IMonitorHubClient
{
    /// <summary>推送设备实时状态、坐标、电量或运行态变更事件。</summary>
    Task DeviceStatusChanged(DeviceStatusChangedEvent payload);

    /// <summary>推送搬运任务及步骤执行进度事件。</summary>
    Task TaskProgress(TaskProgressEvent payload);

    /// <summary>推送搬运任务正常完成事件。</summary>
    Task TaskCompleted(TaskTerminalEvent payload);

    /// <summary>推送搬运任务执行失败事件。</summary>
    Task TaskFailed(TaskTerminalEvent payload);

    /// <summary>推送仓库布局新版本发布或回滚事件，通知前端刷新地图。</summary>
    Task LayoutPublished(LayoutPublishedEvent payload);

    /// <summary>推送任务因拥堵、锁定或电量等待让行/清障事件。</summary>
    Task TaskWaiting(TaskWaitingEvent payload);

    /// <summary>推送任务触发重路由换道事件。</summary>
    Task TaskRerouted(TaskReroutedEvent payload);

    /// <summary>推送清障/移库/恢复子任务创建事件。</summary>
    Task RelocationCreated(RelocationCreatedEvent payload);
}
