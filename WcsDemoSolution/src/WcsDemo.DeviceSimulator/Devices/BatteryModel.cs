namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>电量计算（纯函数）。</summary>
public static class BatteryModel
{
    /// <summary>扣减电量并钳制到 0–100。</summary>
    public static double Drain(double batteryLevel, double cost) =>
        Math.Clamp(batteryLevel - cost, 0, 100);

    /// <summary>按速率充电并钳制到 0–100。</summary>
    public static double Charge(double batteryLevel, double ratePerSecond, TimeSpan delta) =>
        Math.Clamp(batteryLevel + ratePerSecond * delta.TotalSeconds, 0, 100);
}
