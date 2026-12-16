namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>任务受理结果。</summary>
public sealed record DeviceCommandResult(bool Accepted, string? ErrorCode, string? Message)
{
    /// <summary>表示命令已被设备受理的单例结果。</summary>
    public static DeviceCommandResult Ok { get; } = new(true, null, null);

    /// <summary>构造带错误码和原因描述的拒绝结果。</summary>
    public static DeviceCommandResult Rejected(string errorCode, string message) =>
        new(false, errorCode, message);
}
