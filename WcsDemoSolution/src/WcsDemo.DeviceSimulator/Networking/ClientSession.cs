using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;

namespace WcsDemo.DeviceSimulator.Networking;

/// <summary>一条 TCP 连接：异步读循环解析入站消息，写队列发送出站消息。</summary>
public sealed class ClientSession : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly IDeviceRegistry _devices;
    private readonly ILogger _logger;
    private readonly Action<ClientSession> _onClosed;
    private readonly Channel<Envelope> _outbox;

    /// <summary>创建一条客户端会话，绑定其监听端口与设备注册表。</summary>
    public ClientSession(
        TcpClient client,
        int port,
        IDeviceRegistry devices,
        ILogger logger,
        Action<ClientSession> onClosed)
    {
        _client = client;
        _stream = client.GetStream();
        Port = port;
        _devices = devices;
        _logger = logger;
        _onClosed = onClosed;
        // 通过无界通道将仿真 Tick/入站回调的并发 Enqueue 串行化给单一 WriteLoopAsync 消费，避免并发写 NetworkStream
        _outbox = Channel.CreateUnbounded<Envelope>(new UnboundedChannelOptions { SingleReader = true });
    }

    /// <summary>该连接所属的设备监听端口。</summary>
    public int Port { get; }

    /// <summary>对端网络终结点描述。</summary>
    public string RemoteEndPoint => _client.Client.RemoteEndPoint?.ToString() ?? "unknown";

    /// <summary>将出站协议信封投递至发送队列（非阻塞）。</summary>
    public void Enqueue(Envelope envelope) => _outbox.Writer.TryWrite(envelope);

    /// <summary>并发运行读写循环，任一方向退出即联动取消并清理连接资源。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var readTask = ReadLoopAsync(cts.Token);
            var writeTask = WriteLoopAsync(cts.Token);
            // 任意一侧因断线或异常结束即取消另一侧，防止半关闭连接残留挂起任务
            await Task.WhenAny(readTask, writeTask);
            cts.Cancel();
            await Task.WhenAll(readTask, writeTask);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException
            or EndOfStreamException or InvalidDataException or JsonException or ObjectDisposedException)
        {
            _logger.LogInformation("会话 {Remote} 结束：{Reason}", RemoteEndPoint, ex.Message);
        }
        finally
        {
            _outbox.Writer.TryComplete();
            _client.Dispose();
            _onClosed(this);
        }
    }

    /// <summary>关闭发送通道并释放底层 TCP 客户端。</summary>
    public async ValueTask DisposeAsync()
    {
        _outbox.Writer.TryComplete();
        _client.Dispose();
        await Task.CompletedTask;
    }

    private async Task WriteLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (var envelope in _outbox.Reader.ReadAllAsync(cancellationToken))
        {
            var frame = LengthPrefixCodec.Encode(envelope);
            await _stream.WriteAsync(frame, cancellationToken);
            _logger.LogInformation(
                "→ {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var envelope = await LengthPrefixCodec.ReadAsync(_stream, cancellationToken);
            if (envelope is null)
                return;

            _logger.LogInformation(
                "← {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);

            HandleIncoming(envelope);
        }
    }

    private void HandleIncoming(Envelope envelope)
    {
        switch (envelope.MessageType)
        {
            case MessageType.TaskRequest:
                HandleTaskRequest(envelope);
                break;
            case MessageType.ClearFault:
                HandleClearFault(envelope);
                break;
            case MessageType.StatusQuery:
                HandleStatusQuery(envelope);
                break;
            case MessageType.ResetDevice:
                HandleResetDevice(envelope);
                break;
            case MessageType.SetConveyorState:
                HandleSetConveyorState(envelope);
                break;
            case MessageType.StopCharging:
                HandleStopCharging(envelope);
                break;
            case MessageType.Heartbeat:
                break;
            default:
                _logger.LogWarning("收到不支持的消息类型：{MessageType}", envelope.MessageType);
                break;
        }
    }

    private void HandleTaskRequest(Envelope envelope)
    {
        TaskRequestPayload? request;
        try
        {
            request = envelope.Payload.Deserialize<TaskRequestPayload>(ProtocolJson.Options);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "TaskRequest 载荷无法解析：{DeviceId}", envelope.DeviceId);
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "TaskRequest 载荷无法解析");
            return;
        }

        if (request is null)
        {
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "TaskRequest 载荷无法解析");
            return;
        }

        if (!TryResolvePortDevice(envelope, out var device))
            return;

        var stepId = envelope.CorrelationId ?? envelope.MessageId;
        var result = device!.HandleCommand(stepId, request.Command, request.Args);

        if (result.Accepted)
        {
            Enqueue(Envelope.Create(MessageType.TaskAccepted, device.DeviceId,
                new TaskAcceptedPayload(stepId), stepId));
            // 状态由 Idle 变为 Busy，按设计 5.2 主动上报一次
            Enqueue(Envelope.Create(MessageType.StatusReport, device.DeviceId,
                new StatusReportPayload(device.Snapshot())));
        }
        else
        {
            Enqueue(Envelope.Create(MessageType.TaskFailed, device.DeviceId,
                new TaskFailedPayload(stepId, result.ErrorCode!, result.Message!), stepId));
        }
    }

    private void HandleClearFault(Envelope envelope)
    {
        if (!TryResolvePortDevice(envelope, out var device))
            return;

        if (device!.ClearFault())
            Enqueue(Envelope.Create(MessageType.StatusReport, device.DeviceId,
                new StatusReportPayload(device.Snapshot()), envelope.CorrelationId));
    }

    private void HandleStatusQuery(Envelope envelope)
    {
        if (!TryResolvePortDevice(envelope, out var device))
            return;

        Enqueue(Envelope.Create(MessageType.StatusReport, device!.DeviceId,
            new StatusReportPayload(device.Snapshot()), envelope.CorrelationId));
    }

    private void HandleResetDevice(Envelope envelope)
    {
        if (!TryResolvePortDevice(envelope, out var device))
            return;

        device!.ResetToDefault();
        Enqueue(Envelope.Create(MessageType.StatusReport, device.DeviceId,
            new StatusReportPayload(device.Snapshot()), envelope.CorrelationId));
    }

    private void HandleSetConveyorState(Envelope envelope)
    {
        SetConveyorStatePayload? payload;
        try
        {
            payload = envelope.Payload.Deserialize<SetConveyorStatePayload>(ProtocolJson.Options);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "SetConveyorState 载荷无法解析：{DeviceId}", envelope.DeviceId);
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "SetConveyorState 载荷无法解析");
            return;
        }

        if (payload is null)
        {
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "SetConveyorState 载荷无法解析");
            return;
        }

        if (!TryResolvePortDevice(envelope, out var device))
            return;

        if (device is not ConveyorSimulator conveyor)
        {
            _logger.LogWarning("设备 {DeviceId} 不是输送线，拒绝执行 SetConveyorState", device!.DeviceId);
            EnqueueFailure(envelope, "UNSUPPORTED_DEVICE", $"设备 {device.DeviceId} 不是输送线，不支持手动设置状态");
            return;
        }

        try
        {
            conveyor.SetPlatformState(payload.State, payload.IsLoaded);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _logger.LogWarning(ex, "SetConveyorState 状态非法：{DeviceId} -> {State}", conveyor.DeviceId, payload.State);
            EnqueueFailure(envelope, "INVALID_STATE", ex.Message);
            return;
        }

        Enqueue(Envelope.Create(MessageType.StatusReport, conveyor.DeviceId,
            new StatusReportPayload(conveyor.Snapshot()), envelope.CorrelationId));
    }

    private void HandleStopCharging(Envelope envelope)
    {
        if (!TryResolvePortDevice(envelope, out var device))
            return;

        if (device is not ShuttleSimulator shuttle)
        {
            _logger.LogWarning("设备 {DeviceId} 不是穿梭车，拒绝执行 StopCharging", device!.DeviceId);
            EnqueueFailure(envelope, "UNSUPPORTED_DEVICE", $"设备 {device.DeviceId} 不是穿梭车，不支持停止充电");
            return;
        }

        shuttle.StopCharging();
        Enqueue(Envelope.Create(MessageType.StatusReport, shuttle.DeviceId,
            new StatusReportPayload(shuttle.Snapshot()), envelope.CorrelationId));
    }

    private bool TryResolvePortDevice(Envelope envelope, out ISimulatedDevice? device)
    {
        var binding = _devices.FindBinding(envelope.DeviceId);
        if (binding is null)
        {
            device = null;
            EnqueueFailure(envelope, "UNKNOWN_DEVICE", $"未知设备：{envelope.DeviceId}");
            return false;
        }

        // 校验请求中的 DeviceId 必须归属当前监听端口，维持“一机一端口”通信隔离
        if (binding.Port != Port)
        {
            device = null;
            EnqueueFailure(envelope, "PORT_MISMATCH", $"设备 {envelope.DeviceId} 不在端口 {Port} 上");
            return false;
        }

        device = binding.Device;
        return true;
    }

    private void EnqueueFailure(Envelope source, string errorCode, string message)
    {
        var stepId = source.CorrelationId ?? source.MessageId;
        Enqueue(Envelope.Create(MessageType.TaskFailed, source.DeviceId,
            new TaskFailedPayload(stepId, errorCode, message), stepId));
    }
}
