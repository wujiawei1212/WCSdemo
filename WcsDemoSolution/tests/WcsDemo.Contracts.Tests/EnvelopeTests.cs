using System.Text.Json;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class EnvelopeTests
{
    [Fact]
    public void Envelope_Serializes_WithCamelCaseProperties_AndPascalCaseEnum()
    {
        var envelope = Envelope.Create(MessageType.Heartbeat, "SHUTTLE-01", new HeartbeatPayload());

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);

        Assert.Contains("\"protocolVersion\":1", json);
        Assert.Contains("\"messageType\":\"Heartbeat\"", json);
        Assert.Contains("\"deviceId\":\"SHUTTLE-01\"", json);
    }

    [Fact]
    public void Envelope_RoundTrip_PreservesFieldsAndPayload()
    {
        var envelope = Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("Store", new { column = 5, layer = 3 }),
            correlationId: "step-0007");

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        var decoded = JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options)!;

        Assert.Equal(envelope.MessageId, decoded.MessageId);
        Assert.Equal("step-0007", decoded.CorrelationId);
        Assert.Equal(MessageType.TaskRequest, decoded.MessageType);
        Assert.Equal("SHUTTLE-01", decoded.DeviceId);
        Assert.Equal(5, decoded.Payload.GetProperty("args").GetProperty("column").GetInt32());
    }

    [Fact]
    public void Create_GeneratesUniqueMessageId()
    {
        var first = Envelope.Create(MessageType.Heartbeat, "SHUTTLE-01", new HeartbeatPayload());
        var second = Envelope.Create(MessageType.Heartbeat, "SHUTTLE-01", new HeartbeatPayload());

        Assert.NotEqual(first.MessageId, second.MessageId);
        Assert.Equal(32, first.MessageId.Length);
    }
}
