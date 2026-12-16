namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器进程级配置，绑定 appsettings.json 的 Simulator 节。仿真参数见 <see cref="SimulationParameters"/>。</summary>
public sealed class SimulatorOptions
{
    /// <summary>appsettings.json 中对应的配置节名称。</summary>
    public const string SectionName = "Simulator";

    /// <summary>仿真步长（毫秒）。</summary>
    public int TickIntervalMilliseconds { get; set; } = 100;

    /// <summary>心跳发送间隔（秒）。</summary>
    public int HeartbeatIntervalSeconds { get; set; } = 3;

    /// <summary>布局文件轮询间隔（秒）。</summary>
    public int LayoutPollIntervalSeconds { get; set; } = 5;

    /// <summary>监听地址，Docker 部署时改为 0.0.0.0。</summary>
    public string ListenAddress { get; set; } = "127.0.0.1";

    /// <summary>布局来源配置（文件或 WebApi）。</summary>
    public LayoutSourceOptions Layout { get; set; } = new();

    /// <summary>设备运行态持久化配置（默认关闭，Docker 部署开启）。</summary>
    public StatePersistenceOptions StatePersistence { get; set; } = new();
}

/// <summary>布局来源配置。</summary>
public sealed class LayoutSourceOptions
{
    /// <summary>来源类型，支持 File 或 Api。</summary>
    public string Type { get; set; } = "File";

    /// <summary>布局 JSON 文件路径（相对路径以内容根为基准；dotnet run 时为项目目录）。</summary>
    public string FilePath { get; set; } = "layout.json";

    /// <summary>WebApi 模拟器布局接口地址（Type 为 Api 时使用）。</summary>
    public string EndpointUrl { get; set; } = "http://localhost:5000/api/v1/layouts/simulator";

    /// <summary>访问 WebApi 模拟器接口的密钥（对应 X-Simulator-Key 请求头，可空）。</summary>
    public string? ApiKey { get; set; }
}

/// <summary>设备运行态本地文件持久化配置。</summary>
public sealed class StatePersistenceOptions
{
    /// <summary>是否启用设备运行态持久化（默认 false 以保持本地/测试无副作用，Docker 默认开启）。</summary>
    public bool Enabled { get; set; }

    /// <summary>状态快照 JSON 文件路径（相对路径以内容根为基准）。</summary>
    public string FilePath { get; set; } = "state/simulator-state.json";

    /// <summary>纯电量等连续变化的定时落盘间隔（秒），最小 1 秒。</summary>
    public int SaveIntervalSeconds { get; set; } = 2;
}
