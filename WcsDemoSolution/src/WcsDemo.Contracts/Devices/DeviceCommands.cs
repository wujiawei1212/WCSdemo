namespace WcsDemo.Contracts.Devices;

/// <summary>设备任务命令名，WCS 与模拟器共用。</summary>
public static class DeviceCommands
{
    public const string MoveTo = "MoveTo";
    public const string Fetch = "Fetch";
    public const string Store = "Store";
    public const string Transfer = "Transfer";
    public const string EnterHoist = "EnterHoist";
    public const string ExitHoist = "ExitHoist";
}
