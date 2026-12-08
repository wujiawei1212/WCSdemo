namespace WcsDemo.Contracts.Protocol;

/// <summary>TCP 报文类型。</summary>
public enum MessageType
{
    /// <summary>心跳。</summary>
    Heartbeat,

    /// <summary>设备状态上报。</summary>
    StatusReport,

    /// <summary>下发子任务。</summary>
    TaskRequest,

    /// <summary>任务受理。</summary>
    TaskAccepted,

    /// <summary>任务完成。</summary>
    TaskCompleted,

    /// <summary>任务失败。</summary>
    TaskFailed,

    /// <summary>清故障复位。</summary>
    ClearFault,

    /// <summary>主动查询设备状态。</summary>
    StatusQuery,

    /// <summary>复位设备至初始默认状态。</summary>
    ResetDevice,

    /// <summary>手动覆写输送线状态与载货标志。</summary>
    SetConveyorState,

    /// <summary>主动停止穿梭车充电。</summary>
    StopCharging,
}
