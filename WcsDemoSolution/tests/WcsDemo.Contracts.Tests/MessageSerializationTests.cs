using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class MessageSerializationTests
{
    [Fact]
    public void TaskRequestPayload_RoundTrips_WithCamelCaseArgs()
    {
        var payload = TaskRequestPayload.For("Store", new { column = 5, layer = 3 });

        var json = JsonSerializer.Serialize(payload, ProtocolJson.Options);
        var decoded = JsonSerializer.Deserialize<TaskRequestPayload>(json, ProtocolJson.Options)!;

        Assert.Equal("Store", decoded.Command);
        Assert.Equal(5, decoded.Args.GetProperty("column").GetInt32());
        Assert.Equal(3, decoded.Args.GetProperty("layer").GetInt32());
    }

    [Fact]
    public void DeviceStatus_SerializesEnumsAsPascalCaseStrings()
    {
        var status = new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Charging,
            new Position(1, 3, 2), 46.5, ChargingState.Charging);

        var json = JsonSerializer.Serialize(status, ProtocolJson.Options);

        Assert.Contains("\"deviceType\":\"Shuttle\"", json);
        Assert.Contains("\"state\":\"Charging\"", json);
        Assert.Contains("\"chargingState\":\"Charging\"", json);
        Assert.Contains("\"batteryLevel\":46.5", json);
    }

    [Fact]
    public void StatusReportPayload_RoundTrips()
    {
        var payload = new StatusReportPayload(
            new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 3)));

        var json = JsonSerializer.Serialize(payload, ProtocolJson.Options);
        var decoded = JsonSerializer.Deserialize<StatusReportPayload>(json, ProtocolJson.Options)!;

        Assert.Equal("LIFT-01", decoded.Status.DeviceId);
        Assert.Equal(DeviceState.Idle, decoded.Status.State);
        Assert.Equal(3, decoded.Status.Position!.Layer);
        Assert.Null(decoded.Status.BatteryLevel);
    }

    [Fact]
    public void TaskFailedPayload_RoundTrips()
    {
        var payload = new TaskFailedPayload("step-0007", "E1001", "穿梭车取货超时");

        var json = JsonSerializer.Serialize(payload, ProtocolJson.Options);
        var decoded = JsonSerializer.Deserialize<TaskFailedPayload>(json, ProtocolJson.Options)!;

        Assert.Equal("step-0007", decoded.StepId);
        Assert.Equal("E1001", decoded.ErrorCode);
        Assert.Equal("穿梭车取货超时", decoded.Message);
    }

    /// <summary>枚举只接受 PascalCase 字符串，数字值属于协议错误，必须拒绝。</summary>
    [Fact]
    public void Deserialize_IntegerEnumValue_Throws()
    {
        const string json =
            """{"protocolVersion":1,"messageId":"a","deviceId":"D","messageType":3,"timestamp":"2026-11-24T00:00:00+00:00","payload":{}}""";

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options));
    }

    [Fact]
    public void StatusQueryPayload_RoundTrips()
    {
        var envelope = Envelope.Create(
            MessageType.StatusQuery, "SHUTTLE-01", new StatusQueryPayload(), correlationId: "query-1");

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        var decoded = JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options)!;
        var payload = decoded.Payload.Deserialize<StatusQueryPayload>(ProtocolJson.Options);

        Assert.Equal(MessageType.StatusQuery, decoded.MessageType);
        Assert.Equal("query-1", decoded.CorrelationId);
        Assert.NotNull(payload);
    }

    [Fact]
    public void ResetDevicePayload_RoundTrips()
    {
        var envelope = Envelope.Create(
            MessageType.ResetDevice, "SHUTTLE-01", new ResetDevicePayload(), correlationId: "reset-1");

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        Assert.Contains("\"messageType\":\"ResetDevice\"", json);

        var decoded = JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options)!;
        var payload = decoded.Payload.Deserialize<ResetDevicePayload>(ProtocolJson.Options);

        Assert.Equal(MessageType.ResetDevice, decoded.MessageType);
        Assert.Equal("reset-1", decoded.CorrelationId);
        Assert.NotNull(payload);
    }

    [Fact]
    public void SetConveyorStatePayload_RoundTrips_WithPascalCaseEnum_AndRejectsIntegerEnum()
    {
        var envelope = Envelope.Create(
            MessageType.SetConveyorState,
            "CONV-IN-01",
            new SetConveyorStatePayload(DeviceState.Fault, true),
            correlationId: "conv-override-1");

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        Assert.Contains("\"messageType\":\"SetConveyorState\"", json);
        Assert.Contains("\"state\":\"Fault\"", json);
        Assert.Contains("\"isLoaded\":true", json);

        var decoded = JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options)!;
        var payload = decoded.Payload.Deserialize<SetConveyorStatePayload>(ProtocolJson.Options)!;

        Assert.Equal(MessageType.SetConveyorState, decoded.MessageType);
        Assert.Equal("conv-override-1", decoded.CorrelationId);
        Assert.Equal(DeviceState.Fault, payload.State);
        Assert.True(payload.IsLoaded);

        const string intEnumJson = """{"state":2,"isLoaded":true}""";
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<SetConveyorStatePayload>(intEnumJson, ProtocolJson.Options));
    }

    [Fact]
    public void StopChargingPayload_RoundTrips()
    {
        var envelope = Envelope.Create(
            MessageType.StopCharging,
            "SHUTTLE-01",
            new StopChargingPayload(),
            correlationId: "stop-charge-1");

        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        Assert.Contains("\"messageType\":\"StopCharging\"", json);

        var frame = LengthPrefixCodec.Encode(envelope);
        Assert.True(LengthPrefixCodec.TryDecode(frame, out var decoded, out var consumed));
        Assert.Equal(frame.Length, consumed);
        Assert.NotNull(decoded);

        var payload = decoded!.Payload.Deserialize<StopChargingPayload>(ProtocolJson.Options);
        Assert.Equal(MessageType.StopCharging, decoded.MessageType);
        Assert.Equal("SHUTTLE-01", decoded.DeviceId);
        Assert.Equal("stop-charge-1", decoded.CorrelationId);
        Assert.NotNull(payload);
    }
}
