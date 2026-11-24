namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>任务受理结果。</summary>
public sealed record DeviceCommandResult(bool Accepted, string? ErrorCode, string? Message)
{
    public static DeviceCommandResult Ok { get; } = new(true, null, null);

    public static DeviceCommandResult Rejected(string errorCode, string message) =>
        new(false, errorCode, message);
}
