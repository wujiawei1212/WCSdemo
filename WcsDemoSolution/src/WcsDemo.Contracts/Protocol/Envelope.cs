using System.Text.Json;

namespace WcsDemo.Contracts.Protocol;

/// <summary>协议信封：所有 TCP 报文的公共外层结构。</summary>
public sealed class Envelope
{
    /// <summary>协议版本。</summary>
    public int ProtocolVersion { get; init; } = 1;

    /// <summary>消息唯一编号。</summary>
    public string MessageId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>请求-响应关联编号（子任务下发时填写）。</summary>
    public string? CorrelationId { get; init; }

    /// <summary>设备编号，如 SHUTTLE-01。</summary>
    public string DeviceId { get; init; } = string.Empty;

    /// <summary>消息类型。</summary>
    public MessageType MessageType { get; init; }

    /// <summary>发送时间（UTC）。</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>消息载荷。</summary>
    public JsonElement Payload { get; init; }

    /// <summary>用强类型载荷创建信封。</summary>
    public static Envelope Create<T>(
        MessageType messageType,
        string deviceId,
        T payload,
        string? correlationId = null) =>
        new()
        {
            MessageType = messageType,
            DeviceId = deviceId,
            CorrelationId = correlationId,
            Payload = JsonSerializer.SerializeToElement(payload, ProtocolJson.Options),
        };
}
