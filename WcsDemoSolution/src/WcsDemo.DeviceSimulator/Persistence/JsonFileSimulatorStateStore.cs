using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>基于本地 JSON 文件的原子快照存储：先写 .tmp 并刷盘，再原子替换目标文件。</summary>
public sealed class JsonFileSimulatorStateStore : ISimulatorStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();
    private readonly string _filePath;
    private readonly ILogger<JsonFileSimulatorStateStore> _logger;
    private readonly object _ioGate = new();

    public JsonFileSimulatorStateStore(string filePath, ILogger<JsonFileSimulatorStateStore> logger)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("持久化状态文件路径不能为空", nameof(filePath));

        _filePath = Path.GetFullPath(filePath);
        _logger = logger;
    }

    public bool IsEnabled => true;

    public SimulatorStateSnapshot? Load()
    {
        lock (_ioGate)
        {
            if (!File.Exists(_filePath))
                return null;

            try
            {
                using var stream = File.OpenRead(_filePath);
                var snapshot = JsonSerializer.Deserialize<SimulatorStateSnapshot>(stream, SerializerOptions);
                if (snapshot is null)
                {
                    _logger.LogWarning("设备状态快照文件 {Path} 内容为空，将使用布局默认状态", _filePath);
                    return null;
                }

                return snapshot;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(ex, "读取设备状态快照文件 {Path} 失败，将回退为布局默认状态", _filePath);
                return null;
            }
        }
    }

    public void Save(SimulatorStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_ioGate)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var tempPath = _filePath + ".tmp";
            using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, snapshot, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
