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

/// <summary>
/// 网格化端到端用例：穿梭车乘提升机换层、同层分段移动。
/// 每个用例独立临时布局与动态端口，等待均基于消息/轮询而非固定 sleep。
/// </summary>
public class GridShuttleEndToEndTests : IAsyncLifetime
{
    private readonly string _layoutPath =
        Path.Combine(Path.GetTempPath(), $"wcs-grid-{Guid.NewGuid():N}.json");
    private IHost? _host;
    private int _shuttlePort;
    private int _liftPort;

    public async Task InitializeAsync()
    {
        _shuttlePort = GetFreePort();
        _liftPort = GetFreePortDifferentFrom(_shuttlePort);
        await File.WriteAllTextAsync(_layoutPath, $$"""
            {
              "version": 1,
              "warehouse": { "rows": 2, "columns": 2, "layers": 2 },
              "grid": {
                "defaultType": "Location",
                "defaultConnectivity": ["East", "West"],
                "cells": [
                  { "layer": 1, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["South", "East"] },
                  { "layer": 1, "row": 1, "column": 2, "type": "ChargingStation", "connectivity": ["South", "West"] },
                  { "layer": 1, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East"] },
                  { "layer": 1, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "West"] },
                  { "layer": 2, "row": 1, "column": 1, "type": "HoistAccess", "connectivity": ["South", "East"] },
                  { "layer": 2, "row": 1, "column": 2, "type": "ChargingStation", "connectivity": ["South", "West"] },
                  { "layer": 2, "row": 2, "column": 1, "type": "Location", "connectivity": ["North", "East"] },
                  { "layer": 2, "row": 2, "column": 2, "type": "Location", "connectivity": ["North", "West"] }
                ]
              },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{_shuttlePort}}, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
                { "deviceId": "LIFT-01", "deviceType": "Lift", "port": {{_liftPort}}, "row": 1, "column": 1, "layer": 1 }
              ],
              "chargingStations": [],
              "simulation": {
                "travelSecondsPerCell": 0.05,
                "forkSecondsPerOperation": 0.05,
                "liftSecondsPerLayer": 0.05,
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
        while (!server.BoundPorts.Contains(_shuttlePort) || !server.BoundPorts.Contains(_liftPort))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("模拟器端口未启动");
            await Task.Delay(20);
        }
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
            await _host.StopAsync();
        _host?.Dispose();
        if (File.Exists(_layoutPath))
            File.Delete(_layoutPath);
    }

    [Fact]
    public async Task Shuttle_RidesLiftBetweenLayers()
    {
        using var shuttleClient = await ConnectAsync(_shuttlePort);
        using var liftClient = await ConnectAsync(_liftPort);
        var shuttle = shuttleClient.GetStream();
        var lift = liftClient.GetStream();

        // 穿梭车已停靠在提升机相邻外侧格 (L1-R2-C1)，直接 EnterHoist 一步进入井道 (L1-R1-C1)
        await SendAsync(shuttle, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("EnterHoist", new { hoistId = "LIFT-01" }),
            "enter-1"));
        await ReadUntilAsync(shuttle, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        var entered = await ReadUntilAsync(shuttle, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var enteredStatus = entered.Payload.GetProperty("status");
        Assert.True(enteredStatus.GetProperty("inHoist").GetBoolean());
        Assert.Equal(1, enteredStatus.GetProperty("position").GetProperty("row").GetInt32());
        Assert.Equal(1, enteredStatus.GetProperty("position").GetProperty("column").GetInt32());

        await SendAsync(lift, Envelope.Create(
            MessageType.TaskRequest, "LIFT-01",
            TaskRequestPayload.For("MoveTo", new { layer = 2 }),
            "lift-1"));
        await ReadUntilAsync(lift, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        // 换层完成后同步的穿梭车状态必须按设备标识路由到穿梭车端口，而非提升机端口。
        var synced = await ReadUntilAsync(shuttle, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var syncedStatus = synced.Payload.GetProperty("status");
        Assert.True(syncedStatus.GetProperty("inHoist").GetBoolean());
        Assert.Equal(2, syncedStatus.GetProperty("position").GetProperty("layer").GetInt32());
        Assert.Equal("LIFT-01", syncedStatus.GetProperty("hoistId").GetString());

        await SendAsync(shuttle, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("ExitHoist", new { row = 2, column = 1 }),
            "exit-1"));
        await ReadUntilAsync(shuttle, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        var exited = await ReadUntilAsync(shuttle, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var status = exited.Payload.GetProperty("status");
        Assert.False(status.GetProperty("inHoist").GetBoolean());
        Assert.Equal(2, status.GetProperty("position").GetProperty("layer").GetInt32());
        Assert.Equal(2, status.GetProperty("position").GetProperty("row").GetInt32());
        Assert.Equal(1, status.GetProperty("position").GetProperty("column").GetInt32());
    }

    [Fact]
    public async Task Shuttle_MovesSegmentBySegment()
    {
        using var client = await ConnectAsync(_shuttlePort);
        var stream = client.GetStream();

        // 分段下发（绕开 (1,1) 井道格）：先向东至 (2,2)，再向北至 (1,2)
        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("MoveTo", new { row = 2, column = 2 }),
            "move-1"));
        await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("MoveTo", new { row = 1, column = 2 }),
            "move-2"));
        await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var position = status.Payload.GetProperty("status").GetProperty("position");
        Assert.Equal(1, position.GetProperty("row").GetInt32());
        Assert.Equal(2, position.GetProperty("column").GetInt32());
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return client;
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

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int GetFreePortDifferentFrom(int existing)
    {
        while (true)
        {
            var port = GetFreePort();
            if (port != existing)
                return port;
        }
    }
}
