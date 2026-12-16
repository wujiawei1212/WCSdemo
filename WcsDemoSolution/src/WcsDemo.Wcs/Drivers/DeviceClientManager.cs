using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;

namespace WcsDemo.Wcs.Drivers;

/// <summary>
/// 管理全部设备 TCP 连接与按设备 Id 路由出站指令。
/// </summary>
/// <remarks>
/// 每台设备拥有独立的 <see cref="TcpDeviceConnection"/> 读写长连接，
/// 所有入站事件统一写入单个无界 <see cref="Channel{T}"/>，并关闭同步延续（<c>AllowSynchronousContinuations = false</c>），
/// 防止设备读协程线程直接抢占或阻塞 <c>WcsEngine</c> 单消费循环。
/// </remarks>
public sealed class DeviceClientManager : IDeviceClientManager
{
    private readonly WcsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DeviceClientManager> _logger;
    // 单消费者 + 禁止同步延续：确保多设备 TCP 收包线程不会同步回调进入引擎状态机
    private readonly Channel<DeviceChannelEvent> _events = Channel.CreateUnbounded<DeviceChannelEvent>(
        new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly ConcurrentDictionary<string, TcpDeviceConnection> _connections =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>初始化设备连接管理器。</summary>
    public DeviceClientManager(
        IOptions<WcsOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<DeviceClientManager>();
    }

    /// <inheritdoc />
    public ChannelReader<DeviceChannelEvent> Events => _events.Reader;

    /// <inheritdoc />
    public void PostWakeup(string reason) =>
        _events.Writer.TryWrite(new EngineWakeupEvent(reason, _timeProvider.GetUtcNow()));

    /// <inheritdoc />
    public async Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // 先整体释放旧连接再按新端点建连，避免布局重载端口变更时新旧连接并存串台
        var oldConnections = _connections.Values.ToList();
        _connections.Clear();
        foreach (var old in oldConnections)
            await old.DisposeAsync();

        foreach (var endpoint in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var conn = new TcpDeviceConnection(
                endpoint,
                _options,
                _timeProvider,
                _events.Writer,
                _loggerFactory.CreateLogger<TcpDeviceConnection>());
            if (_connections.TryAdd(endpoint.DeviceId, conn))
                conn.Start();
        }

        _logger.LogInformation("设备连接池已同步，共 {Count} 台设备", _connections.Count);
    }

    /// <inheritdoc />
    public Task<bool> SendTaskRequestAsync(
        string deviceId,
        string correlationId,
        string command,
        object args,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.TaskRequest,
            deviceId,
            TaskRequestPayload.For(command, args),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public Task<bool> SendClearFaultAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.ClearFault,
            deviceId,
            new ClearFaultPayload(),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public Task<bool> SendStatusQueryAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.StatusQuery,
            deviceId,
            new StatusQueryPayload(),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public Task<bool> SendResetDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.ResetDevice,
            deviceId,
            new ResetDevicePayload(),
            $"reset-{Guid.NewGuid():N}");

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public Task<bool> SendSetConveyorStateAsync(
        string deviceId,
        DeviceState state,
        bool isLoaded,
        CancellationToken cancellationToken = default)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.SetConveyorState,
            deviceId,
            new SetConveyorStatePayload(state, isLoaded),
            $"conv-{Guid.NewGuid():N}");

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public Task<bool> SendStopChargingAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.StopCharging,
            deviceId,
            new StopChargingPayload(),
            $"stopchg-{Guid.NewGuid():N}");

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    /// <inheritdoc />
    public bool IsConnected(string deviceId) =>
        _connections.TryGetValue(deviceId, out var conn) && conn.IsConnected;

    /// <inheritdoc />
    public int GetConnectedCount() =>
        _connections.Values.Count(c => c.IsConnected);

    /// <summary>释放全部设备 TCP 连接并关闭统一事件通道写入端。</summary>
    public async ValueTask DisposeAsync()
    {
        var list = _connections.Values.ToList();
        _connections.Clear();
        foreach (var conn in list)
            await conn.DisposeAsync();
        _events.Writer.TryComplete();
    }
}
