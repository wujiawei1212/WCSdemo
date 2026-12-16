using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;

namespace WcsDemo.Wcs.Drivers;

/// <summary>
/// 单设备独立 TCP 长连接：负责建连/重连、长度前缀帧编解码、
/// 定时心跳发送与无帧超时判定，将报文转为 <see cref="DeviceChannelEvent"/>。
/// </summary>
/// <remarks>
/// 单次会话内读（<c>ReadLoopAsync</c>）、写（<c>WriteLoopAsync</c>）与心跳检测（<c>HeartbeatLoopAsync</c>）
/// 并发分离执行：所有出站报文经受 <c>_sendGate</c> 保护的局部 <c>_outbox</c> 通道串行写入 socket，
/// 任一协程结束或异常即取消整条会话并回落到外层重连退避循环。
/// </remarks>
public sealed class TcpDeviceConnection : IAsyncDisposable
{
    private readonly DeviceEndpoint _endpoint;
    private readonly WcsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ChannelWriter<DeviceChannelEvent> _events;
    private readonly ILogger _logger;
    // 保护 _isConnected 与 _outbox 的建连切换和断连清理，避免出站写入命中已关闭通道
    private readonly Lock _sendGate = new();

    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private Channel<Envelope>? _outbox;
    private volatile bool _isConnected;
    private long _lastReceivedTicks;

    /// <summary>创建单设备 TCP 长连接管理器。</summary>
    public TcpDeviceConnection(
        DeviceEndpoint endpoint,
        WcsOptions options,
        TimeProvider timeProvider,
        ChannelWriter<DeviceChannelEvent> events,
        ILogger logger)
    {
        _endpoint = endpoint;
        _options = options;
        _timeProvider = timeProvider;
        _events = events;
        _logger = logger;
    }

    /// <summary>关联的设备编号。</summary>
    public string DeviceId => _endpoint.DeviceId;

    /// <summary>目标设备 TCP 监听端口。</summary>
    public int Port => _endpoint.Port;

    /// <summary>当前会话是否已建连且出站通道可用。</summary>
    public bool IsConnected => _isConnected;

    /// <summary>启动后台建连与自动重连主循环（幂等）。</summary>
    public void Start()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        _runTask = RunLoopAsync(_cts.Token);
    }

    /// <summary>将出站协议信封写入本连接发送队列；未连接时立即返回 false。</summary>
    public bool TryEnqueue(Envelope envelope)
    {
        lock (_sendGate)
        {
            if (!_isConnected || _outbox is null)
                return false;

            return _outbox.Writer.TryWrite(envelope);
        }
    }

    /// <summary>停止重连循环并等待当前会话任务优雅退出。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_cts is null)
            return;

        _cts.Cancel();
        lock (_sendGate)
            _outbox?.Writer.TryComplete();

        if (_runTask is not null)
        {
            try
            {
                await _runTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts.Dispose();
        _cts = null;
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        var reconnectDelay = TimeSpan.FromSeconds(Math.Max(1, _options.ReconnectDelaySeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            var disconnectReason = "CONNECTION_CLOSED";
            try
            {
                // 禁用 Nagle 算法，避免小体积控制指令与心跳帧因合并缓冲产生额外延迟
                using var tcp = new TcpClient { NoDelay = true };
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                connectCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.ConnectTimeoutSeconds)));

                await tcp.ConnectAsync(_options.SimulatorHost, _endpoint.Port, connectCts.Token);

                var outbox = Channel.CreateUnbounded<Envelope>(new UnboundedChannelOptions { SingleReader = true });
                lock (_sendGate)
                {
                    _outbox = outbox;
                    _isConnected = true;
                }

                Interlocked.Exchange(ref _lastReceivedTicks, _timeProvider.GetUtcNow().UtcTicks);

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var stream = tcp.GetStream();

                // 先启动心跳定时器再发布建连事件，确保测试推进时间时定时器已就绪且建连事件先于入站报文
                var heartbeatTask = HeartbeatLoopAsync(outbox, sessionCts.Token);
                _events.TryWrite(new DeviceConnectedEvent(_endpoint.DeviceId, _timeProvider.GetUtcNow()));
                _logger.LogInformation("设备 {DeviceId} 已连接 {Host}:{Port}",
                    _endpoint.DeviceId, _options.SimulatorHost, _endpoint.Port);

                var readTask = ReadLoopAsync(stream, sessionCts.Token);
                var writeTask = WriteLoopAsync(stream, outbox, sessionCts.Token);

                // 读、写、心跳任一协程终止即取消整条会话，统一走断线清理与退避重连
                var completed = await Task.WhenAny(readTask, writeTask, heartbeatTask);
                if (completed == heartbeatTask && heartbeatTask.IsCompletedSuccessfully)
                    disconnectReason = "HEARTBEAT_TIMEOUT";

                sessionCts.Cancel();
                outbox.Writer.TryComplete();

                try
                {
                    await Task.WhenAll(readTask, writeTask, heartbeatTask);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException
                    or EndOfStreamException or InvalidDataException or JsonException or ObjectDisposedException)
                {
                    if (disconnectReason == "CONNECTION_CLOSED" && ex is not OperationCanceledException)
                        disconnectReason = ex.GetType().Name;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                disconnectReason = ex.GetType().Name;
                _logger.LogDebug(ex, "设备 {DeviceId} 连接 {Host}:{Port} 失败，等待重连",
                    _endpoint.DeviceId, _options.SimulatorHost, _endpoint.Port);
            }
            finally
            {
                bool wasConnected;
                lock (_sendGate)
                {
                    wasConnected = _isConnected;
                    _isConnected = false;
                    _outbox?.Writer.TryComplete();
                    _outbox = null;
                }

                // 仅当本次会话曾实际建连成功时才发布断线事件，避免建连重试失败期间反复刷屏
                if (wasConnected)
                {
                    _events.TryWrite(new DeviceDisconnectedEvent(
                        _endpoint.DeviceId, disconnectReason, _timeProvider.GetUtcNow()));
                    _logger.LogWarning("设备 {DeviceId} 断开连接：{Reason}", _endpoint.DeviceId, disconnectReason);
                }
            }

            if (stoppingToken.IsCancellationRequested)
                break;

            try
            {
                await Task.Delay(reconnectDelay, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var envelope = await LengthPrefixCodec.ReadAsync(stream, ct);
            if (envelope is null)
                return;

            // 收到任意合法报文（含 DeviceId="SIMULATOR" 的心跳）即刷新连接存活时间戳
            Interlocked.Exchange(ref _lastReceivedTicks, _timeProvider.GetUtcNow().UtcTicks);
            HandleInboundEnvelope(envelope);
        }
    }

    private async Task WriteLoopAsync(NetworkStream stream, Channel<Envelope> outbox, CancellationToken ct)
    {
        await foreach (var envelope in outbox.Reader.ReadAllAsync(ct))
        {
            var frame = LengthPrefixCodec.Encode(envelope);
            await stream.WriteAsync(frame, ct);
            _logger.LogDebug("→ {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);
        }
    }

    private async Task HeartbeatLoopAsync(Channel<Envelope> outbox, CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.HeartbeatIntervalSeconds));
        var timeout = TimeSpan.FromSeconds(Math.Max(2, _options.HeartbeatTimeoutSeconds));

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(interval, _timeProvider, ct);

            var now = _timeProvider.GetUtcNow();
            // 跨读写协程无锁读取最后收帧时间戳，避免在心跳检测与读包之间引入锁竞争
            var lastTicks = Interlocked.Read(ref _lastReceivedTicks);
            var elapsed = now - new DateTimeOffset(lastTicks, TimeSpan.Zero);
            if (elapsed >= timeout)
            {
                _logger.LogWarning("设备 {DeviceId} 超过 {Timeout}s 未收到报文，判定掉线",
                    _endpoint.DeviceId, timeout.TotalSeconds);
                return;
            }

            var hb = Envelope.Create(MessageType.Heartbeat, _endpoint.DeviceId, new HeartbeatPayload());
            outbox.Writer.TryWrite(hb);
        }
    }

    private void HandleInboundEnvelope(Envelope envelope)
    {
        var now = _timeProvider.GetUtcNow();
        switch (envelope.MessageType)
        {
            case MessageType.Heartbeat:
                break;

            case MessageType.StatusReport:
            {
                var payload = envelope.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options);
                if (payload?.Status is not null)
                    _events.TryWrite(new DeviceStatusReportedEvent(payload.Status.DeviceId, payload.Status, now));
                break;
            }

            case MessageType.TaskAccepted:
            {
                var payload = envelope.Payload.Deserialize<TaskAcceptedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId;
                if (!string.IsNullOrWhiteSpace(corr))
                    _events.TryWrite(new DeviceTaskAcceptedEvent(envelope.DeviceId, corr, now));
                break;
            }

            case MessageType.TaskCompleted:
            {
                var payload = envelope.Payload.Deserialize<TaskCompletedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId;
                if (!string.IsNullOrWhiteSpace(corr))
                    _events.TryWrite(new DeviceTaskCompletedEvent(envelope.DeviceId, corr, now));
                break;
            }

            case MessageType.TaskFailed:
            {
                var payload = envelope.Payload.Deserialize<TaskFailedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId ?? string.Empty;
                var errorCode = payload?.ErrorCode ?? "DEVICE_FAILED";
                var message = payload?.Message ?? "设备执行失败";
                _events.TryWrite(new DeviceTaskFailedEvent(envelope.DeviceId, corr, errorCode, message, now));
                break;
            }

            default:
                _logger.LogWarning("收到未知消息类型 {MessageType} 来自 {DeviceId}",
                    envelope.MessageType, envelope.DeviceId);
                break;
        }
    }
}
