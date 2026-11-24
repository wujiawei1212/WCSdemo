namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器进程级配置，绑定 appsettings.json 的 Simulator 节。仿真参数见 <see cref="SimulationParameters"/>。</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    /// <summary>仿真步长（毫秒）。</summary>
    public int TickIntervalMilliseconds { get; set; } = 100;

    /// <summary>心跳发送间隔（秒）。</summary>
    public int HeartbeatIntervalSeconds { get; set; } = 3;

    /// <summary>布局文件轮询间隔（秒）。</summary>
    public int LayoutPollIntervalSeconds { get; set; } = 5;

    /// <summary>监听地址，Docker 部署时改为 0.0.0.0。</summary>
    public string ListenAddress { get; set; } = "127.0.0.1";

    public LayoutSourceOptions Layout { get; set; } = new();
}

/// <summary>布局来源配置。</summary>
public sealed class LayoutSourceOptions
{
    /// <summary>来源类型，当前仅支持 File。</summary>
    public string Type { get; set; } = "File";

    /// <summary>布局 JSON 文件路径（相对路径以内容根为基准；dotnet run 时为项目目录）。</summary>
    public string FilePath { get; set; } = "layout.json";
}
