using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>模拟器完整持久化快照（JSON Schema v1）。</summary>
public sealed record SimulatorStateSnapshot(
    int SchemaVersion,
    int LayoutVersion,
    string LayoutFingerprint,
    DateTimeOffset SavedAt,
    IReadOnlyList<DeviceRuntimeSnapshot> Devices)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>单台设备的可持久化运行态快照。</summary>
public sealed record DeviceRuntimeSnapshot(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position Position,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging,
    bool IsLoaded = false,
    bool InHoist = false,
    string? HoistId = null,
    bool ChargingSuppressedAtStation = false,
    bool HasCargo = false);

/// <summary>
/// 计算布局拓扑结构指纹（SHA-256）：纳入仓库尺寸、网格单元与设备初始拓扑，
/// 排除 Simulation 仿真参数，确保仅调整速度/耗电参数不会令持久化快照失效。
/// </summary>
public static class LayoutFingerprintCalculator
{
    public static string Compute(SimulatorLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var normalized = layout.GridMap is not null
            ? layout
            : LayoutValidator.NormalizeAndValidate(layout);

        var sb = new StringBuilder(1024);
        sb.Append("W:")
            .Append(normalized.Warehouse.Rows.ToString(CultureInfo.InvariantCulture)).Append('x')
            .Append(normalized.Warehouse.Columns.ToString(CultureInfo.InvariantCulture)).Append('x')
            .Append(normalized.Warehouse.Layers.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var cell in normalized.GridMap!.EnumerateCells()
            .OrderBy(c => c.Position.Layer)
            .ThenBy(c => c.Position.Row)
            .ThenBy(c => c.Position.Column))
        {
            sb.Append("C:")
                .Append(cell.Position.Layer.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(cell.Position.Row.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(cell.Position.Column.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append((int)cell.Type).Append(',')
                .Append((int)cell.Connections).Append('\n');
        }

        foreach (var device in normalized.Devices
            .OrderBy(d => d.DeviceId, StringComparer.Ordinal))
        {
            sb.Append("D:")
                .Append(device.DeviceId).Append(',')
                .Append((int)device.DeviceType).Append(',')
                .Append(device.Port.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Layer.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Row.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Column.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }
}
