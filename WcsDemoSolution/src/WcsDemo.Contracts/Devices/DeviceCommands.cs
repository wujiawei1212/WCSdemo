namespace WcsDemo.Contracts.Devices;

/// <summary>设备任务命令名，WCS 与模拟器共用。</summary>
public static class DeviceCommands
{
    /// <summary>移动到指定坐标（穿梭车水平移至目标格，提升机升降至目标层）。</summary>
    public const string MoveTo = "MoveTo";

    /// <summary>穿梭车在目标格执行取货动作。</summary>
    public const string Fetch = "Fetch";

    /// <summary>穿梭车向目标格执行放货动作。</summary>
    public const string Store = "Store";

    /// <summary>输送线沿分段传输货物。</summary>
    public const string Transfer = "Transfer";

    /// <summary>穿梭车驶入提升机轿厢。</summary>
    public const string EnterHoist = "EnterHoist";

    /// <summary>穿梭车驶出提升机轿厢。</summary>
    public const string ExitHoist = "ExitHoist";
}
