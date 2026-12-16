namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>模拟器运行态快照存储抽象。</summary>
public interface ISimulatorStateStore
{
    /// <summary>是否启用持久化。</summary>
    bool IsEnabled { get; }

    /// <summary>加载最近一次持久化的快照；不存在、未启用或损坏时返回 null。</summary>
    SimulatorStateSnapshot? Load();

    /// <summary>原子保存最新快照。</summary>
    void Save(SimulatorStateSnapshot snapshot);
}

/// <summary>未启用持久化时的空实现。</summary>
public sealed class NullSimulatorStateStore : ISimulatorStateStore
{
    /// <summary>全局单例空存储实例。</summary>
    public static readonly NullSimulatorStateStore Instance = new();

    private NullSimulatorStateStore()
    {
    }

    /// <inheritdoc />
    public bool IsEnabled => false;

    /// <inheritdoc />
    public SimulatorStateSnapshot? Load() => null;

    /// <inheritdoc />
    public void Save(SimulatorStateSnapshot snapshot)
    {
    }
}
