namespace WcsDemo.Domain.Wcs;

/// <summary>
/// WCS 任务终态回调契约（进程内解耦 WMS 与 WCS，由 WebApi 组装）。
/// </summary>
public interface ITaskCompletionCallback
{
    Task OnTaskCompletedAsync(long transferTaskId, CancellationToken cancellationToken = default);

    Task OnTaskFailedAsync(long transferTaskId, string errorCode, CancellationToken cancellationToken = default);
}
