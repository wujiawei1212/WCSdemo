namespace WcsDemo.Wcs;

/// <summary>WCS 引擎与设备 TCP 通信配置项。</summary>
public sealed class WcsOptions
{
    public const string SectionName = "Wcs";

    /// <summary>是否启用 WCS 后台调度引擎（WebApi 测试可按需关闭）。</summary>
    public bool Enabled { get; set; } = true;

    public string SimulatorHost { get; set; } = "127.0.0.1";

    public int HeartbeatIntervalSeconds { get; set; } = 3;

    public int HeartbeatTimeoutSeconds { get; set; } = 9;

    public int ReconnectDelaySeconds { get; set; } = 2;

    public int ConnectTimeoutSeconds { get; set; } = 5;

    public int StepTimeoutSeconds { get; set; } = 30;

    public int ScheduleIntervalMs { get; set; } = 200;

    public int SnapshotFlushIntervalSeconds { get; set; } = 5;

    public int ReservationWindowAhead { get; set; } = 2;

    /// <summary>改道失败次数达到上限（SimulationSetting.RerouteLimit > 0）后是否自动将任务标记为失败（默认启用）。</summary>
    public bool FailTaskWhenRerouteLimitExceeded { get; set; } = true;

    public int ConveyorInboundFromSegment { get; set; } = 1;

    public int ConveyorInboundToSegment { get; set; } = 6;

    public int ConveyorOutboundFromSegment { get; set; } = 6;

    public int ConveyorOutboundToSegment { get; set; } = 1;
}
