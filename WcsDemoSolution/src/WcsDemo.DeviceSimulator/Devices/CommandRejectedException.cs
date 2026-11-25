namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>命令被拒绝（携带错误码），由基类转换为 TaskFailed。</summary>
public sealed class CommandRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
