using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>模拟器完整持久化快照（JSON Schema v1）。</summary>
/// <param name="SchemaVersion">快照格式版本号。</param>
/// <param name="LayoutVersion">快照对应的布局版本号。</param>
/// <param name="LayoutFingerprint">布局拓扑 SHA-256 指纹（不含仿真参数）。</param>
/// <param name="SavedAt">保存时间（UTC+8 北京时间偏移）。</param>
/// <param name="Devices">各设备运行态快照集合。</param>
public sealed record SimulatorStateSnapshot(
    int SchemaVersion,
    int LayoutVersion,
    string LayoutFingerprint,
    DateTimeOffset SavedAt,
    IReadOnlyList<DeviceRuntimeSnapshot> Devices)
{
    /// <summary>当前支持的快照 Schema 版本号。</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>单台设备的可持久化运行态快照。</summary>
/// <param name="DeviceId">设备唯一编号。</param>
/// <param name="DeviceType">设备类型。</param>
/// <param name="State">持久化状态（暂态 Busy 落盘前规范化为 Idle）。</param>
/// <param name="Position">当前网格坐标（1-based）。</param>
/// <param name="BatteryLevel">当前电量百分比（0–100）；非电池设备为 <c>null</c>。</param>
/// <param name="ChargingState">当前充电状态（仅穿梭车使用）。</param>
/// <param name="IsLoaded">载货状态（穿梭车与输送线使用）。</param>
/// <param name="InHoist">穿梭车是否位于提升机轿厢内。</param>
/// <param name="HoistId">所在提升机编号；仅 <paramref name="InHoist"/> 为 <c>true</c> 时有值。</param>
/// <param name="ChargingSuppressedAtStation">穿梭车在充电桩执行 StopCharging 后的自动充电抑制标记。</param>
/// <param name="HasCargo">提升机独立载货状态（与轿厢内是否载有穿梭车分离）。</param>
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
    /// <summary>计算给定布局的规范化拓扑 SHA-256 十六进制指纹。</summary>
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
