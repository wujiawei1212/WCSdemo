namespace WcsDemo.Domain.Wcs;

/// <summary>
/// WCS 任务终态回调契约（进程内解耦 WMS 与 WCS，由 WebApi 组装）。
/// </summary>
public interface ITaskCompletionCallback
{
    /// <summary>WCS 任务成功到达终态时回调通知 WMS 更新单据与库存。</summary>
    /// <param name="transferTaskId">完成或确认取货的 WCS 任务编号。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task OnTaskCompletedAsync(long transferTaskId, CancellationToken cancellationToken = default);

    /// <summary>WCS 任务执行失败时回调通知 WMS 回滚预留或标错。</summary>
    /// <param name="transferTaskId">失败的 WCS 任务编号。</param>
    /// <param name="errorCode">故障或失败错误码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task OnTaskFailedAsync(long transferTaskId, string errorCode, CancellationToken cancellationToken = default);
}
