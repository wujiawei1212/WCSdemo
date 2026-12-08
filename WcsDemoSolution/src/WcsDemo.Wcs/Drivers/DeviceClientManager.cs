using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;

namespace WcsDemo.Wcs.Drivers;

/// <summary>管理全部设备 TCP 连接与按设备 Id 路由出站指令。</summary>
public sealed class DeviceClientManager : IDeviceClientManager
{
    private readonly WcsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DeviceClientManager> _logger;
    private readonly Channel<DeviceChannelEvent> _events = Channel.CreateUnbounded<DeviceChannelEvent>(
        new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly ConcurrentDictionary<string, TcpDeviceConnection> _connections =
        new(StringComparer.OrdinalIgnoreCase);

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

    public ChannelReader<DeviceChannelEvent> Events => _events.Reader;

    public void PostWakeup(string reason) =>
        _events.Writer.TryWrite(new EngineWakeupEvent(reason, _timeProvider.GetUtcNow()));

    public async Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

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

    public bool IsConnected(string deviceId) =>
        _connections.TryGetValue(deviceId, out var conn) && conn.IsConnected;

    public int GetConnectedCount() =>
        _connections.Values.Count(c => c.IsConnected);

    public async ValueTask DisposeAsync()
    {
        var list = _connections.Values.ToList();
        _connections.Clear();
        foreach (var conn in list)
            await conn.DisposeAsync();
        _events.Writer.TryComplete();
    }
}
