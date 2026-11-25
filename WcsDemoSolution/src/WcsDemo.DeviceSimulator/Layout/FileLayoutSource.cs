using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从本地 JSON 文件读取布局与仿真参数。null 视为缺失：充电桩缺省为空列表，仿真参数缺省为默认值。</summary>
public sealed class FileLayoutSource(string filePath) : ILayoutSource
{
    public async Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
            return null;

        await using var stream = File.OpenRead(filePath);
        var layout = await JsonSerializer.DeserializeAsync<SimulatorLayout>(stream, LayoutJson.Options, cancellationToken);
        if (layout is null)
            throw new InvalidDataException("布局文件内容为空");

        layout = layout with
        {
            ChargingStations = layout.ChargingStations ?? Array.Empty<ChargingStationSpec>(),
            Simulation = layout.Simulation ?? new SimulationParameters(),
        };
        if (layout.Simulation.FaultInjection is null)
        {
            layout = layout with
            {
                Simulation = layout.Simulation with { FaultInjection = new FaultInjectionOptions() },
            };
        }

        var gridMap = LayoutValidator.Validate(layout);
        return layout with { GridMap = gridMap };
    }
}
