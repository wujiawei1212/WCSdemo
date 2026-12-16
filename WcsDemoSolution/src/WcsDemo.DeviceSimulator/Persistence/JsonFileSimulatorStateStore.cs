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

    /// <summary>初始化基于本地 JSON 文件的状态快照存储。</summary>
    /// <param name="filePath">目标快照文件路径。</param>
    /// <param name="logger">日志记录器。</param>
    public JsonFileSimulatorStateStore(string filePath, ILogger<JsonFileSimulatorStateStore> logger)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("持久化状态文件路径不能为空", nameof(filePath));

        _filePath = Path.GetFullPath(filePath);
        _logger = logger;
    }

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public SimulatorStateSnapshot? Load()
    {
        // 与 Save 共用 _ioGate，防止启动加载或测试并发读取时读到替换过程中的半成品文件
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
                // 坏文件或权限异常时降级返回 null，确保模拟器仍能按布局默认状态正常启动
                _logger.LogWarning(ex, "读取设备状态快照文件 {Path} 失败，将回退为布局默认状态", _filePath);
                return null;
            }
        }
    }

    /// <inheritdoc />
    public void Save(SimulatorStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_ioGate)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // 先写 .tmp 并直写刷盘（WriteThrough + Flush(true)），再原子覆盖正式文件，避免掉电/强杀破坏既有快照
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
        // 枚举统一序列化为字符串且禁止整数回退，提升快照可读性并防止枚举重排导致反序列化错位
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
