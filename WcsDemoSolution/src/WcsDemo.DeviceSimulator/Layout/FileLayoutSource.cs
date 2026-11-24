using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从本地 JSON 文件读取布局与仿真参数。</summary>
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

        LayoutValidator.Validate(layout);
        return layout;
    }
}
