using Microsoft.Extensions.Diagnostics.HealthChecks;
using WcsDemo.Wcs.Engine;

namespace WcsDemoWebApi.Common;

/// <summary>WCS 引擎、设备连接与预约队列健康检查。</summary>
public sealed class WcsHealthCheck(IWcsEngineControl engineControl) : IHealthCheck
{
    /// <summary>采集 WCS 引擎运行时快照并返回健康等级与诊断指标。</summary>
    /// <remarks>未加载布局或部分设备离线仅返回 <c>Degraded</c> 而非 <c>Unhealthy</c>，避免短暂设备重连触发容器误重启。</remarks>
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var snapshot = engineControl.GetHealthSnapshot();
        var data = new Dictionary<string, object>
        {
            ["enabled"] = snapshot.Enabled,
            ["initialized"] = snapshot.IsInitialized,
            ["connectedDevices"] = snapshot.ConnectedDeviceCount,
            ["totalDevices"] = snapshot.TotalDeviceCount,
            ["activeTasks"] = snapshot.ActiveTaskCount,
            ["activeReservations"] = snapshot.ActiveReservationCount,
            ["layoutVersionNumber"] = snapshot.CurrentLayoutVersionNumber ?? 0,
        };

        if (!snapshot.Enabled)
            return Task.FromResult(HealthCheckResult.Healthy("WCS 调度引擎已禁用", data));

        if (!snapshot.IsInitialized)
            return Task.FromResult(HealthCheckResult.Degraded("WCS 尚未加载已发布布局", null, data));

        if (snapshot.TotalDeviceCount > 0 && snapshot.ConnectedDeviceCount < snapshot.TotalDeviceCount)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                $"部分设备离线（已连接 {snapshot.ConnectedDeviceCount}/{snapshot.TotalDeviceCount}）",
                null,
                data));
        }

        return Task.FromResult(HealthCheckResult.Healthy("WCS 引擎与设备连接正常", data));
    }
}
