namespace WcsDemo.Domain.Wcs;

/// <summary>设备运行状态。</summary>
public enum DeviceRunState
{
    /// <summary>空闲可用。</summary>
    Idle,

    /// <summary>正在执行任务步骤。</summary>
    Busy,

    /// <summary>正在充电。</summary>
    Charging,

    /// <summary>设备故障，等待复位。</summary>
    Fault,

    /// <summary>离线或未建立连接。</summary>
    Offline,
}
