namespace WcsDemo.DeviceSimulator;

/// <summary>
/// 运行时仿真参数，随布局文件提供、随布局版本热重载。
/// 阶段 4 起由前端设备管理页编辑，经 API 返回。
/// </summary>
public sealed record SimulationParameters
{
    /// <summary>穿梭车每移动一格耗时（秒）。</summary>
    public double TravelSecondsPerCell { get; init; } = 1.0;

    /// <summary>穿梭车叉取/放货耗时（秒）。</summary>
    public double ForkSecondsPerOperation { get; init; } = 2.0;

    /// <summary>输送线每段耗时（秒）。</summary>
    public double ConveyorSecondsPerSegment { get; init; } = 1.5;

    /// <summary>提升机每层耗时（秒）。</summary>
    public double LiftSecondsPerLayer { get; init; } = 4.0;

    /// <summary>每移动一格耗电（%）。</summary>
    public double BatteryDrainPerCell { get; init; } = 0.2;

    /// <summary>每次叉取耗电（%）。</summary>
    public double ForkBatteryDrain { get; init; } = 0.5;

    /// <summary>穿梭车待机耗电速率（%/分钟，0 表示关闭待机耗电）。</summary>
    public double StandbyBatteryDrainPerMinute { get; init; } = 1.0;

    /// <summary>充电速率（%/秒）。</summary>
    public double ChargeRatePerSecond { get; init; } = 0.5;

    /// <summary>目标电量（%），达到后停止充电。</summary>
    public double TargetChargeLevel { get; init; } = 90;

    /// <summary>设备状态周期上报间隔（秒）。</summary>
    public int StatusReportIntervalSeconds { get; init; } = 5;

    /// <summary>故障注入配置。</summary>
    public FaultInjectionOptions FaultInjection { get; init; } = new();
}

/// <summary>故障注入配置。</summary>
public sealed class FaultInjectionOptions
{
    /// <summary>随机故障概率（0–1）。</summary>
    public double RandomFailureRate { get; set; } = 0.01;

    /// <summary>指定第 N 次任务必故障（0 表示关闭）。</summary>
    public int FailOnTaskNumber { get; set; }
}
