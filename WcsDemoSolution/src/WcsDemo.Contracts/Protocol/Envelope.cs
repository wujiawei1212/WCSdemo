using System.Text.Json;
using System.Text.Json.Serialization;

namespace WcsDemo.Contracts.Protocol;

/// <summary>协议信封：所有 TCP 报文的公共外层结构。必填字段缺失时反序列化抛 <see cref="JsonException"/>。</summary>
public sealed class Envelope
{
    /// <summary>协议版本。</summary>
    [JsonRequired]
    public int ProtocolVersion { get; init; } = 1;

    /// <summary>消息唯一编号。</summary>
    [JsonRequired]
    public string MessageId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>请求-响应关联编号（子任务下发时填写）。</summary>
    public string? CorrelationId { get; init; }

    /// <summary>设备编号，如 SHUTTLE-01。</summary>
    [JsonRequired]
    public string DeviceId { get; init; } = string.Empty;

    /// <summary>消息类型。</summary>
    [JsonRequired]
    public MessageType MessageType { get; init; }

    /// <summary>发送时间（北京时间 UTC+8）。</summary>
    [JsonRequired]
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));

    /// <summary>消息载荷。</summary>
    [JsonRequired]
    public JsonElement Payload { get; init; }

    /// <summary>用强类型载荷创建信封。</summary>
    /// <typeparam name="T">载荷 DTO 类型。</typeparam>
    /// <param name="messageType">报文类型。</param>
    /// <param name="deviceId">目标或上报设备编号。</param>
    /// <param name="payload">强类型载荷实例。</param>
    /// <param name="correlationId">可选请求-响应关联编号（如步骤回执与请求关联）。</param>
    /// <returns>已序列化载荷的协议信封。</returns>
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
