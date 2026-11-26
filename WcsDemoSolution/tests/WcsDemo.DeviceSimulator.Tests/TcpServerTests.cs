using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class TcpServerTests : IAsyncLifetime
{
    private readonly DeviceRegistry _registry = new();
    private DeviceTcpServer _server = null!;
    private int _port;

    public async Task InitializeAsync()
    {
        var faultInjector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);
        var device = new FakeDevice(faultInjector);
        _registry.Replace(new Dictionary<string, DeviceBinding>
        {
            [device.DeviceId] = new(device, 0),
        });

        _server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            _registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));

        await _server.StartAsync([0]);
        _port = _server.BoundPorts.Single();
        _registry.Replace(new Dictionary<string, DeviceBinding>
        {
            [device.DeviceId] = new(device, _port),
        });
    }

    public async Task DisposeAsync() => await _server.StopAsync();

    private async Task<NetworkStream> ConnectAsync()
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _port);
        return client.GetStream();
    }

    private static async Task SendAsync(Stream stream, Envelope envelope)
    {
        await stream.WriteAsync(LengthPrefixCodec.Encode(envelope));
        await stream.FlushAsync();
    }

    private static async Task<Envelope> ReadAsync(Stream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await LengthPrefixCodec.ReadAsync(stream, cts.Token)
               ?? throw new IOException("连接已关闭");
    }

    private static async Task<Envelope> ReadUntilAsync(
        Stream stream,
        MessageType type,
        TimeSpan timeout,
        Func<Envelope, bool>? predicate = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var envelope = await ReadAsync(stream, deadline - DateTime.UtcNow);
            if (envelope.MessageType == type && (predicate is null || predicate(envelope)))
                return envelope;
        }
        throw new TimeoutException($"未收到 {type} 消息");
    }

    [Fact]
    public async Task TaskRequest_ReturnsTaskAccepted()
    {
        await using var stream = await ConnectAsync();

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "FAKE-01",
            TaskRequestPayload.For("Wait", new { }),
            correlationId: "step-1"));

        var accepted = await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));
        Assert.Equal("FAKE-01", accepted.DeviceId);
        Assert.Equal("step-1", accepted.CorrelationId);
        Assert.Equal("step-1", accepted.Payload.GetProperty("stepId").GetString());
    }

    [Fact]
    public async Task TaskRequest_ReportsBusyStatus()
    {
        await using var stream = await ConnectAsync();

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "FAKE-01",
            TaskRequestPayload.For("Wait", new { }),
            correlationId: "step-1"));

        var status = await ReadUntilAsync(
            stream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.Payload.GetProperty("status").GetProperty("state").GetString() == "Busy");
        Assert.Equal("Busy", status.Payload.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task TaskRequest_NonObjectPayload_ReturnsInvalidPayload()
    {
        await using var stream = await ConnectAsync();

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "FAKE-01",
            "not-an-object",
            correlationId: "step-1"));

        var failed = await ReadUntilAsync(stream, MessageType.TaskFailed, TimeSpan.FromSeconds(5));
        Assert.Equal("INVALID_PAYLOAD", failed.Payload.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task InvalidJsonFrame_ClosesConnection()
    {
        await using var stream = await ConnectAsync();
        await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        var body = System.Text.Encoding.UTF8.GetBytes("not-json");
        var frame = new byte[4 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame);
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer, cts.Token);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task TaskRequest_UnknownDevice_ReturnsTaskFailed()
    {
        await using var stream = await ConnectAsync();

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "GHOST-99",
            TaskRequestPayload.For("Wait", new { }),
            correlationId: "step-9"));

        var failed = await ReadUntilAsync(stream, MessageType.TaskFailed, TimeSpan.FromSeconds(5));
        Assert.Equal("UNKNOWN_DEVICE", failed.Payload.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task TaskRequest_WhileBusy_ReturnsTaskFailedWithDeviceBusy()
    {
        await using var stream = await ConnectAsync();
        var request = Envelope.Create(MessageType.TaskRequest, "FAKE-01", TaskRequestPayload.For("Wait", new { }), "step-1");
        await SendAsync(stream, request);
        await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));

        await SendAsync(stream, Envelope.Create(MessageType.TaskRequest, "FAKE-01", TaskRequestPayload.For("Wait", new { }), "step-2"));

        var failed = await ReadUntilAsync(stream, MessageType.TaskFailed, TimeSpan.FromSeconds(5));
        Assert.Equal("DEVICE_BUSY", failed.Payload.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ClearFault_InFaultState_ReportsIdleStatus()
    {
        var faultInjector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 }, () => 1.0);
        var device = new FakeDevice(faultInjector);
        _registry.Replace(new Dictionary<string, DeviceBinding> { [device.DeviceId] = new(device, _port) });

        device.HandleCommand("step-1", "Wait", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
        device.Tick(TimeSpan.FromSeconds(1));

        await using var stream = await ConnectAsync();
        await SendAsync(stream, Envelope.Create(MessageType.ClearFault, "FAKE-01", new ClearFaultPayload(), "corr-1"));

        var status = await ReadUntilAsync(
            stream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.Payload.GetProperty("status").GetProperty("state").GetString() == "Idle");
        Assert.Equal("Idle", status.Payload.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task BroadcastHeartbeat_ReachesClient()
    {
        await using var stream = await ConnectAsync();
        await Task.Delay(100);

        _server.BroadcastHeartbeat();

        var heartbeat = await ReadUntilAsync(stream, MessageType.Heartbeat, TimeSpan.FromSeconds(5));
        Assert.Equal("SIMULATOR", heartbeat.DeviceId);
    }

    [Fact]
    public async Task StartAsync_PortConflict_ThrowsAndAllowsRetry()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var blockedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        var faultInjector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);
        var device = new FakeDevice(faultInjector);
        var registry = new DeviceRegistry();
        registry.Replace(new Dictionary<string, DeviceBinding> { [device.DeviceId] = new(device, blockedPort) });

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));

        await Assert.ThrowsAsync<SocketException>(() => server.StartAsync([blockedPort]));
        Assert.Empty(server.BoundPorts);

        blocker.Stop();
        await server.StartAsync([blockedPort]);
        Assert.Equal(blockedPort, server.BoundPorts.Single());
        await server.StopAsync();
    }

    [Fact]
    public async Task InvalidFrame_ClosesConnection()
    {
        await using var stream = await ConnectAsync();
        await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        await stream.WriteAsync(new byte[] { 0, 0, 0, 0 });
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer, cts.Token);
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task Connect_ImmediatelyPushesInitialStatusReport()
    {
        await using var stream = await ConnectAsync();

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        Assert.Equal("FAKE-01", status.DeviceId);
        Assert.Equal("Idle", status.Payload.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task StatusQuery_ReturnsDeviceStatusWithCorrelationId()
    {
        await using var stream = await ConnectAsync();
        // 消费建连初始状态上报
        await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        await SendAsync(stream, Envelope.Create(
            MessageType.StatusQuery, "FAKE-01", new StatusQueryPayload(), correlationId: "query-1"));

        var status = await ReadUntilAsync(
            stream,
            MessageType.StatusReport,
            TimeSpan.FromSeconds(5),
            e => e.CorrelationId == "query-1");
        Assert.Equal("FAKE-01", status.DeviceId);
        Assert.Equal("Idle", status.Payload.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task TaskRequest_WrongPort_ReturnsPortMismatch()
    {
        var otherPort = _port + 1;
        var faultInjector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);
        var otherDevice = new FakeDevice(faultInjector);
        _registry.Replace(new Dictionary<string, DeviceBinding>
        {
            ["FAKE-01"] = new(new FakeDevice(faultInjector), _port),
            ["OTHER-01"] = new(otherDevice, otherPort),
        });

        await using var stream = await ConnectAsync();
        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "OTHER-01",
            TaskRequestPayload.For("Wait", new { }),
            correlationId: "step-wrong-port"));

        var failed = await ReadUntilAsync(stream, MessageType.TaskFailed, TimeSpan.FromSeconds(5));
        Assert.Equal("PORT_MISMATCH", failed.Payload.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task StopAndRestart_CleansUpSessionsAndAllowsReconnect()
    {
        await using var stream = await ConnectAsync();
        await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        await _server.StopAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer, cts.Token);
        Assert.Equal(0, read);

        await _server.StartAsync([_port]);
        await using var reconnected = await ConnectAsync();
        var status = await ReadUntilAsync(reconnected, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        Assert.Equal("FAKE-01", status.DeviceId);
    }
}
