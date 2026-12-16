using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;

namespace WcsDemo.DeviceSimulator.Networking;

/// <summary>按端口监听设备连接；入站消息按 DeviceId 路由到设备，出站消息按端口广播。</summary>
public sealed class DeviceTcpServer : IAsyncDisposable
{
    private readonly ILogger<DeviceTcpServer> _logger;
    private readonly IDeviceRegistry _devices;
    private readonly SimulatorOptions _options;
    private readonly object _gate = new();
    private readonly List<TcpListener> _listeners = new();
    private readonly Dictionary<ClientSession, Task> _sessions = new();
    private readonly List<Task> _acceptTasks = new();
    private CancellationTokenSource? _cts;

    /// <summary>初始化多端口设备 TCP 服务器。</summary>
    public DeviceTcpServer(
        ILogger<DeviceTcpServer> logger,
        IDeviceRegistry devices,
        IOptions<SimulatorOptions> options)
    {
        _logger = logger;
        _devices = devices;
        _options = options.Value;
    }

    /// <summary>当前正在监听的实际端口号列表。</summary>
    public IReadOnlyList<int> BoundPorts { get; private set; } = Array.Empty<int>();

    /// <summary>在指定端口集合上启动 TCP 监听；任一端口绑定失败时自动回滚已启动的监听器。</summary>
    public Task StartAsync(IReadOnlyList<int> ports)
    {
        lock (_gate)
        {
            _cts = new CancellationTokenSource();
            var address = IPAddress.Parse(_options.ListenAddress);
            try
            {
                foreach (var port in ports.Distinct())
                {
                    var listener = new TcpListener(address, port);
                    listener.Start();
                    _listeners.Add(listener);
                    var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                    _acceptTasks.Add(AcceptLoopAsync(listener, actualPort, _cts.Token));
                    _logger.LogInformation("端口 {Port} 开始监听", actualPort);
                }
                BoundPorts = _listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToArray();
            }
            catch
            {
                // 启动失败时清理已绑定的监听器，保证可以重试或回滚
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
                foreach (var listener in _listeners)
                    listener.Stop();
                _listeners.Clear();
                _acceptTasks.Clear();
                BoundPorts = Array.Empty<int>();
                throw;
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>停止全部端口监听并等待现有会话与接收循环收尾退出。</summary>
    public async Task StopAsync()
    {
        List<Task> tasksToAwait;
        CancellationTokenSource? ctsToDispose;
        lock (_gate)
        {
            ctsToDispose = _cts;
            _cts = null;
            ctsToDispose?.Cancel();
            foreach (var listener in _listeners)
                listener.Stop();
            _listeners.Clear();
            // 在锁内快照待等待任务列表后释放锁，避免 RemoveSession 回调再次请求 _gate 时死锁
            tasksToAwait = [.. _acceptTasks, .. _sessions.Values];
            _acceptTasks.Clear();
            _sessions.Clear();
            BoundPorts = Array.Empty<int>();
        }

        try
        {
            await Task.WhenAll(tasksToAwait);
        }
        finally
        {
            ctsToDispose?.Dispose();
        }
    }

    /// <summary>向指定端口上的所有会话发送消息。</summary>
    public void SendToPort(int port, Envelope envelope)
    {
        ClientSession[] targets;
        lock (_gate)
            targets = _sessions.Keys.Where(s => s.Port == port).ToArray();

        foreach (var session in targets)
            session.Enqueue(envelope);
    }

    /// <summary>向所有会话发送心跳。</summary>
    public void BroadcastHeartbeat()
    {
        ClientSession[] targets;
        lock (_gate)
            targets = _sessions.Keys.ToArray();

        var heartbeat = Envelope.Create(MessageType.Heartbeat, "SIMULATOR", new HeartbeatPayload());
        foreach (var session in targets)
            session.Enqueue(heartbeat);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task AcceptLoopAsync(TcpListener listener, int port, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                _logger.LogWarning(ex, "端口 {Port} 接受连接失败", port);
                continue;
            }

            _logger.LogInformation("端口 {Port} 接受连接：{Remote}", port, client.Client.RemoteEndPoint);
            // 禁用 Nagle 算法，降低短协议帧（ACK/StatusReport）的发送延迟
            client.NoDelay = true;

            var session = new ClientSession(client, port, _devices, _logger, RemoveSession);
            // 新连接建立时立即推送该端口绑定设备的当前快照，确保 WCS 断线重连后第一时间同步状态
            foreach (var device in _devices.FindByPort(port))
            {
                session.Enqueue(Envelope.Create(
                    MessageType.StatusReport,
                    device.DeviceId,
                    new StatusReportPayload(device.Snapshot())));
            }

            lock (_gate)
            {
                // 二次检查服务器是否已进入停机流程，避免 Accept 与 StopAsync 竞态导致泄漏游离会话
                if (_cts is null || cancellationToken.IsCancellationRequested)
                {
                    client.Dispose();
                    return;
                }

                _sessions[session] = session.RunAsync(cancellationToken);
            }
        }
    }

    private void RemoveSession(ClientSession session)
    {
        lock (_gate)
            _sessions.Remove(session);
    }
}
