using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class SimulatorEndToEndTests : IAsyncLifetime
{
    private readonly string _layoutPath = Path.Combine(Path.GetTempPath(), $"wcs-e2e-{Guid.NewGuid():N}.json");
    private IHost? _host;
    private int _port;

    public async Task InitializeAsync()
    {
        _port = GetFreePort();
        await File.WriteAllTextAsync(_layoutPath, $$"""
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 10, "layers": 5 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{_port}}, "row": 1, "column": 1, "layer": 1, "initialBattery": 80 }
              ],
              "chargingStations": [ { "layer": 1, "column": 10 } ],
              "simulation": {
                "travelSecondsPerCell": 0.05,
                "forkSecondsPerOperation": 0.05,
                "faultInjection": { "randomFailureRate": 0 }
              }
            }
            """);

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:TickIntervalMilliseconds"] = "20",
                ["Simulator:LayoutPollIntervalSeconds"] = "3600",
                ["Simulator:HeartbeatIntervalSeconds"] = "3600",
                ["Simulator:Layout:FilePath"] = _layoutPath,
            }))
            .ConfigureServices((context, services) => services.AddDeviceSimulator(context.Configuration))
            .Build();

        await _host.StartAsync();

        var server = _host.Services.GetRequiredService<DeviceTcpServer>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.BoundPorts.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Equal(_port, server.BoundPorts.Single());
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
            await _host.StopAsync();
        _host?.Dispose();
        if (File.Exists(_layoutPath))
            File.Delete(_layoutPath);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<(TcpClient Client, NetworkStream Stream)> ConnectAsync()
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _port);
        return (client, client.GetStream());
    }

    private static async Task SendAsync(Stream stream, Envelope envelope)
    {
        await stream.WriteAsync(LengthPrefixCodec.Encode(envelope));
        await stream.FlushAsync();
    }

    private static async Task<Envelope> ReadUntilAsync(Stream stream, MessageType type, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            using var cts = new CancellationTokenSource(deadline - DateTime.UtcNow);
            var envelope = await LengthPrefixCodec.ReadAsync(stream, cts.Token);
            if (envelope is null)
                throw new IOException("连接已关闭");
            if (envelope.MessageType == type)
                return envelope;
        }
        throw new TimeoutException($"未收到 {type} 消息");
    }

    [Fact]
    public async Task FetchTask_Completes_ThroughFullLoop()
    {
        var (client, stream) = await ConnectAsync();
        using var _ = client;

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("Fetch", new { column = 2, layer = 1 }),
            correlationId: "step-1"));

        var accepted = await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));
        Assert.Equal("step-1", accepted.CorrelationId);

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        Assert.Equal("Busy", status.Payload.GetProperty("status").GetProperty("state").GetString());

        var completed = await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        Assert.Equal("step-1", completed.CorrelationId);
        Assert.Equal("step-1", completed.Payload.GetProperty("stepId").GetString());
    }

    [Fact]
    public async Task FetchTask_ReducesBatteryFromInitialValue()
    {
        var (client, stream) = await ConnectAsync();
        using var _ = client;

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("Fetch", new { column = 2, layer = 1 }),
            correlationId: "step-1"));

        await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));

        // TaskCompleted 之后设备才补发最终状态（电量已结算），因此需读到完成消息后的第一条状态上报
        await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        var finalStatus = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));

        var battery = finalStatus.Payload.GetProperty("status").GetProperty("batteryLevel").GetDouble();
        Assert.True(battery < 80, $"电量应低于初始值，实际 {battery}");
        Assert.True(battery > 70, $"电量不应骤降，实际 {battery}");
    }
}
