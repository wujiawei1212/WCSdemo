namespace WcsDemo.Wcs;

/// <summary>WCS 引擎与设备 TCP 通信配置项。</summary>
public sealed class WcsOptions
{
    /// <summary>appsettings 中的配置节名称。</summary>
    public const string SectionName = "Wcs";

    /// <summary>是否启用 WCS 后台调度引擎（WebApi 测试可按需关闭）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>设备模拟器或真实设备网关主机地址。</summary>
    public string SimulatorHost { get; set; } = "127.0.0.1";

    /// <summary>设备 TCP 心跳发送间隔（秒）。</summary>
    public int HeartbeatIntervalSeconds { get; set; } = 3;

    /// <summary>设备 TCP 心跳超时判定阈值（秒，超过该时长未收到任何合法帧则判定掉线）。</summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 9;

    /// <summary>TCP 断线或建连失败后的重连退避间隔（秒）。</summary>
    public int ReconnectDelaySeconds { get; set; } = 2;

    /// <summary>单次 TCP 建连超时时间（秒）。</summary>
    public int ConnectTimeoutSeconds { get; set; } = 5;

    /// <summary>单个在途设备指令步骤的执行超时时间（秒）。</summary>
    public int StepTimeoutSeconds { get; set; } = 30;

    /// <summary>引擎主调度循环周期（毫秒）。</summary>
    public int ScheduleIntervalMs { get; set; } = 200;

    /// <summary>内存设备状态脏快照定期落盘间隔（秒）。</summary>
    public int SnapshotFlushIntervalSeconds { get; set; } = 5;

    /// <summary>穿梭车移动时当前格之外向前预留的滑动窗口格数。</summary>
    public int ReservationWindowAhead { get; set; } = 2;

    /// <summary>改道失败次数达到上限（SimulationSetting.RerouteLimit > 0）后是否自动将任务标记为失败（默认启用）。</summary>
    public bool FailTaskWhenRerouteLimitExceeded { get; set; } = true;

    /// <summary>入库输送线搬运起始段号。</summary>
    public int ConveyorInboundFromSegment { get; set; } = 1;

    /// <summary>入库输送线搬运目标段号（接驳取货位）。</summary>
    public int ConveyorInboundToSegment { get; set; } = 6;

    /// <summary>出库输送线搬运起始段号（接驳放货位）。</summary>
    public int ConveyorOutboundFromSegment { get; set; } = 6;

    /// <summary>出库输送线搬运目标段号（人工确认取货位）。</summary>
    public int ConveyorOutboundToSegment { get; set; } = 1;
}
