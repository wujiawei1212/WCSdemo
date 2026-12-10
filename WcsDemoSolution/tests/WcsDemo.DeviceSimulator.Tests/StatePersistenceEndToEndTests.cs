using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using WcsDemo.DeviceSimulator.Persistence;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

/// <summary>端到端验证：模拟器宿主重启保态、仅仿真参数热重载保态、布局切版重置快照。</summary>
public sealed class StatePersistenceEndToEndTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"wcs-sim-persist-e2e-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task HostRestart_RestoresShuttleLiftConveyorPositionsAndStates()
    {
        Directory.CreateDirectory(_tempDir);
        var layoutPath = Path.Combine(_tempDir, "layout.json");
        var statePath = Path.Combine(_tempDir, "state", "simulator-state.json");
        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePortDifferentFrom(shuttlePort);
        var liftPort = GetFreePortDifferentFrom(shuttlePort, conveyorPort);

        await File.WriteAllTextAsync(layoutPath, CreateLayoutJson(
            version: 1, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.02, initialBattery: 90));

        // 1. 启动第一代宿主并修改三类设备状态
        using (var host1 = BuildHost(layoutPath, statePath))
        {
            await host1.StartAsync();
            await WaitForPortsAsync(host1, [shuttlePort, conveyorPort, liftPort]);

            // 输送线设为有货 + Idle
            using (var convClient = await ConnectAsync(conveyorPort))
            {
                var convStream = convClient.GetStream();
                _ = await ReadUntilAsync(convStream, MessageType.StatusReport);
                await SendAsync(convStream, Envelope.Create(
                    MessageType.SetConveyorState, "CONVEYOR-01",
                    new SetConveyorStatePayload(DeviceState.Idle, IsLoaded: true),
                    correlationId: "conv-load-1"));
                var convStatus = await ReadUntilAsync(convStream, MessageType.StatusReport);
                Assert.True(convStatus.Payload.GetProperty("status").GetProperty("isLoaded").GetBoolean());
            }

            // 穿梭车到 (1,1,1) 取货再移动到 (1,3,1) 充电桩格，然后 StopCharging
            using (var shuttleClient = await ConnectAsync(shuttlePort))
            {
                var stream = shuttleClient.GetStream();
                _ = await ReadUntilAsync(stream, MessageType.StatusReport);

                await SendAsync(stream, Envelope.Create(
                    MessageType.TaskRequest, "SHUTTLE-01",
                    TaskRequestPayload.For(DeviceCommands.Fetch, new { row = 1, column = 1, layer = 1 }),
                    correlationId: "fetch-1"));
                _ = await ReadUntilAsync(stream, MessageType.TaskCompleted);

                await SendAsync(stream, Envelope.Create(
                    MessageType.TaskRequest, "SHUTTLE-01",
                    TaskRequestPayload.For(DeviceCommands.MoveTo, new { row = 1, column = 3, layer = 1 }),
                    correlationId: "move-1"));
                _ = await ReadUntilAsync(stream, MessageType.TaskCompleted);

                await SendAsync(stream, Envelope.Create(
                    MessageType.StopCharging, "SHUTTLE-01",
                    new StopChargingPayload(),
                    correlationId: "stop-charge-1"));
                _ = await ReadUntilAsync(stream, MessageType.StatusReport);
            }

            // 提升机移动到 2 层
            using (var liftClient = await ConnectAsync(liftPort))
            {
                var stream = liftClient.GetStream();
                _ = await ReadUntilAsync(stream, MessageType.StatusReport);
                await SendAsync(stream, Envelope.Create(
                    MessageType.TaskRequest, "LIFT-01",
                    TaskRequestPayload.For(DeviceCommands.MoveTo, new { layer = 2 }),
                    correlationId: "lift-1"));
                _ = await ReadUntilAsync(stream, MessageType.TaskCompleted);
            }

            await host1.StopAsync();
        }

        Assert.True(File.Exists(statePath));

        // 2. 重启第二代宿主（模拟 Docker 容器重启），校验 TCP 首帧 StatusReport 恢复重启前状态
        using (var host2 = BuildHost(layoutPath, statePath))
        {
            await host2.StartAsync();
            await WaitForPortsAsync(host2, [shuttlePort, conveyorPort, liftPort]);

            using (var shuttleClient = await ConnectAsync(shuttlePort))
            {
                var first = await ReadUntilAsync(shuttleClient.GetStream(), MessageType.StatusReport);
                var status = first.Payload.GetProperty("status");
                Assert.Equal(1, status.GetProperty("position").GetProperty("layer").GetInt32());
                Assert.Equal(1, status.GetProperty("position").GetProperty("row").GetInt32());
                Assert.Equal(3, status.GetProperty("position").GetProperty("column").GetInt32());
                Assert.True(status.GetProperty("isLoaded").GetBoolean());
                Assert.True(status.GetProperty("batteryLevel").GetDouble() < 90);
                Assert.Equal("Idle", status.GetProperty("state").GetString());
            }

            using (var liftClient = await ConnectAsync(liftPort))
            {
                var first = await ReadUntilAsync(liftClient.GetStream(), MessageType.StatusReport);
                var status = first.Payload.GetProperty("status");
                Assert.Equal(2, status.GetProperty("position").GetProperty("layer").GetInt32());
                Assert.Equal("Idle", status.GetProperty("state").GetString());
            }

            using (var convClient = await ConnectAsync(conveyorPort))
            {
                var first = await ReadUntilAsync(convClient.GetStream(), MessageType.StatusReport);
                var status = first.Payload.GetProperty("status");
                Assert.False(status.GetProperty("isLoaded").GetBoolean()); // 已被穿梭车取走
            }

            await host2.StopAsync();
        }
    }

    [Fact]
    public async Task SimulationParamHotReload_PreservesPositions_WhileVersionBumpResetsDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        var layoutPath = Path.Combine(_tempDir, "layout.json");
        var statePath = Path.Combine(_tempDir, "state", "simulator-state.json");
        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePortDifferentFrom(shuttlePort);
        var liftPort = GetFreePortDifferentFrom(shuttlePort, conveyorPort);

        await File.WriteAllTextAsync(layoutPath, CreateLayoutJson(
            version: 1, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.02, initialBattery: 80));

        using var host = BuildHost(layoutPath, statePath, pollIntervalSeconds: 1);
        await host.StartAsync();
        await WaitForPortsAsync(host, [shuttlePort, conveyorPort, liftPort]);

        // 穿梭车先移动到 (1,3,1)
        using (var shuttleClient = await ConnectAsync(shuttlePort))
        {
            var stream = shuttleClient.GetStream();
            _ = await ReadUntilAsync(stream, MessageType.StatusReport);
            await SendAsync(stream, Envelope.Create(
                MessageType.TaskRequest, "SHUTTLE-01",
                TaskRequestPayload.For(DeviceCommands.MoveTo, new { row = 1, column = 3, layer = 1 }),
                correlationId: "move-before-param-reload"));
            _ = await ReadUntilAsync(stream, MessageType.TaskCompleted);
        }

        var registry = host.Services.GetRequiredService<DeviceRegistry>();
        var beforeParamReload = registry.Find("SHUTTLE-01")!;

        // 仅修改仿真参数（version 保持 1），应重建设备实例但保留坐标 (1,3,1)
        await RewriteAtomicAsync(layoutPath, CreateLayoutJson(
            version: 1, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.05, initialBattery: 80));

        await WaitUntilAsync(() => !ReferenceEquals(registry.Find("SHUTTLE-01"), beforeParamReload));
        var afterParamReload = registry.Find("SHUTTLE-01")!;
        Assert.Equal(new Position(1, 3, 1), afterParamReload.Snapshot().Position);

        // 发布新版本（version 升至 2，initialBattery 改为 45），应按新版本默认值重置
        await RewriteAtomicAsync(layoutPath, CreateLayoutJson(
            version: 2, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.05, initialBattery: 45));

        await WaitUntilAsync(() => !ReferenceEquals(registry.Find("SHUTTLE-01"), afterParamReload));
        var afterVersionBump = registry.Find("SHUTTLE-01")!.Snapshot();
        Assert.Equal(new Position(1, 2, 1), afterVersionBump.Position);
        Assert.Equal(45.0, afterVersionBump.BatteryLevel);

        await host.StopAsync();
    }

    [Fact]
    public async Task PortConflictRollback_PreservesInMemoryAndDiskState()
    {
        Directory.CreateDirectory(_tempDir);
        var layoutPath = Path.Combine(_tempDir, "layout.json");
        var statePath = Path.Combine(_tempDir, "state", "simulator-state.json");
        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePortDifferentFrom(shuttlePort);
        var liftPort = GetFreePortDifferentFrom(shuttlePort, conveyorPort);

        await File.WriteAllTextAsync(layoutPath, CreateLayoutJson(
            version: 1, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.02, initialBattery: 85));

        using var host = BuildHost(layoutPath, statePath, pollIntervalSeconds: 1);
        await host.StartAsync();
        await WaitForPortsAsync(host, [shuttlePort, conveyorPort, liftPort]);

        // 穿梭车移动到 (1,3,1)
        using (var shuttleClient = await ConnectAsync(shuttlePort))
        {
            var stream = shuttleClient.GetStream();
            _ = await ReadUntilAsync(stream, MessageType.StatusReport);
            await SendAsync(stream, Envelope.Create(
                MessageType.TaskRequest, "SHUTTLE-01",
                TaskRequestPayload.For(DeviceCommands.MoveTo, new { row = 1, column = 3, layer = 1 }),
                correlationId: "move-before-conflict"));
            _ = await ReadUntilAsync(stream, MessageType.TaskCompleted);
        }

        // 等待离散变化先落盘
        await WaitUntilAsync(() => File.Exists(statePath));
        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);
        await WaitUntilAsync(() =>
        {
            var snap = store.Load();
            return snap is not null
                && snap.LayoutVersion == 1
                && snap.Devices.Any(d => d.DeviceId == "SHUTTLE-01" && d.Position == new Position(1, 3, 1));
        });

        // 占用一个新端口制造端口冲突
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var blockedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        var registry = host.Services.GetRequiredService<DeviceRegistry>();
        var server = host.Services.GetRequiredService<DeviceTcpServer>();
        var beforeConflict = registry.Find("SHUTTLE-01")!;

        await RewriteAtomicAsync(layoutPath, CreateLayoutJson(
            version: 2, blockedPort, conveyorPort, liftPort, travelSeconds: 0.02, initialBattery: 50));

        // 轮询触发并回滚到旧端口：确认设备实例已重建回滚、旧端口恢复可监听且保留原坐标 (1,3,1)
        await WaitUntilAsync(() =>
            !ReferenceEquals(registry.Find("SHUTTLE-01"), beforeConflict)
            && new[] { shuttlePort, conveyorPort, liftPort }.All(p => server.BoundPorts.Contains(p)));
        Assert.Equal(new Position(1, 3, 1), registry.Find("SHUTTLE-01")!.Snapshot().Position);

        // 验证磁盘快照未被版本 2 污染，且 SavedAt 为北京时间 (+08:00)
        var afterRollbackSnap = store.Load();
        Assert.NotNull(afterRollbackSnap);
        Assert.Equal(1, afterRollbackSnap!.LayoutVersion);
        Assert.Equal(TimeSpan.FromHours(8), afterRollbackSnap.SavedAt.Offset);
        var shuttleSnap = afterRollbackSnap.Devices.Single(d => d.DeviceId == "SHUTTLE-01");
        Assert.Equal(new Position(1, 3, 1), shuttleSnap.Position);

        await host.StopAsync();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task NullOrEmptyPersistedDevices_FallsBackToLayoutDefaultsAndHealsSnapshot(string devicesJson)
    {
        Directory.CreateDirectory(_tempDir);
        var layoutPath = Path.Combine(_tempDir, "layout.json");
        var statePath = Path.Combine(_tempDir, "state", "simulator-state.json");
        var shuttlePort = GetFreePort();
        var conveyorPort = GetFreePortDifferentFrom(shuttlePort);
        var liftPort = GetFreePortDifferentFrom(shuttlePort, conveyorPort);

        var layoutJson = CreateLayoutJson(
            version: 1, shuttlePort, conveyorPort, liftPort, travelSeconds: 0.02, initialBattery: 77);
        await File.WriteAllTextAsync(layoutPath, layoutJson);

        var layout = LayoutValidator.NormalizeAndValidate(
            (await new FileLayoutSource(layoutPath).LoadAsync(CancellationToken.None))!);
        var fingerprint = LayoutFingerprintCalculator.Compute(layout);

        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        await File.WriteAllTextAsync(statePath, $$"""
            {
              "schemaVersion": 1,
              "layoutVersion": 1,
              "layoutFingerprint": "{{fingerprint}}",
              "savedAt": "2026-12-10T12:00:00+08:00",
              "devices": {{devicesJson}}
            }
            """);

        using var host = BuildHost(layoutPath, statePath);
        await host.StartAsync();
        await WaitForPortsAsync(host, [shuttlePort, conveyorPort, liftPort]);

        var registry = host.Services.GetRequiredService<DeviceRegistry>();
        Assert.Equal(new Position(1, 2, 1), registry.Find("SHUTTLE-01")!.Snapshot().Position);
        Assert.Equal(77.0, registry.Find("SHUTTLE-01")!.Snapshot().BatteryLevel);

        await host.StopAsync();

        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);
        var healed = store.Load();
        Assert.NotNull(healed);
        Assert.Equal(3, healed!.Devices.Count);
        Assert.Equal(TimeSpan.FromHours(8), healed.SavedAt.Offset);
    }

    [Fact]
    public void DefaultsAndResolveStateFilePath_DisabledByDefaultAndResolvesPaths()
    {
        var defaults = new SimulatorOptions();
        Assert.False(defaults.StatePersistence.Enabled);
        Assert.Equal("state/simulator-state.json", defaults.StatePersistence.FilePath);
        Assert.Equal(2, defaults.StatePersistence.SaveIntervalSeconds);

        var root = Path.Combine(Path.GetTempPath(), "sim-root");
        var resolvedRelative = SimulatorServiceCollectionExtensions.ResolveStateFilePath("state/sim.json", root);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "state", "sim.json")), resolvedRelative);

        var absolute = Path.Combine(Path.GetTempPath(), "abs-sim.json");
        Assert.Equal(Path.GetFullPath(absolute), SimulatorServiceCollectionExtensions.ResolveStateFilePath(absolute, root));

        Assert.Throws<InvalidOperationException>(() =>
            SimulatorServiceCollectionExtensions.ResolveStateFilePath("   ", root));

        // 未启用时 DI 注册为 NullSimulatorStateStore
        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>()))
            .ConfigureServices((ctx, s) => s.AddDeviceSimulator(ctx.Configuration))
            .Build();
        Assert.Same(NullSimulatorStateStore.Instance, host.Services.GetRequiredService<ISimulatorStateStore>());
        Assert.False(host.Services.GetRequiredService<IOptions<SimulatorOptions>>().Value.StatePersistence.Enabled);
    }

    private static IHost BuildHost(string layoutPath, string statePath, int pollIntervalSeconds = 3600) =>
        Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:TickIntervalMilliseconds"] = "20",
                ["Simulator:LayoutPollIntervalSeconds"] = pollIntervalSeconds.ToString(),
                ["Simulator:HeartbeatIntervalSeconds"] = "3600",
                ["Simulator:Layout:Type"] = "File",
                ["Simulator:Layout:FilePath"] = layoutPath,
                ["Simulator:StatePersistence:Enabled"] = "true",
                ["Simulator:StatePersistence:FilePath"] = statePath,
                ["Simulator:StatePersistence:SaveIntervalSeconds"] = "1",
            }))
            .ConfigureServices((context, services) => services.AddDeviceSimulator(context.Configuration))
            .Build();

    private static string CreateLayoutJson(
        int version,
        int shuttlePort,
        int conveyorPort,
        int liftPort,
        double travelSeconds,
        double initialBattery) => $$"""
        {
          "version": {{version}},
          "warehouse": { "rows": 1, "columns": 4, "layers": 2 },
          "grid": {
            "cells": [
              { "layer": 1, "row": 1, "column": 1, "type": "Conveyor", "connectivity": ["East"] },
              { "layer": 1, "row": 1, "column": 2, "type": "Aisle", "connectivity": ["West", "East"] },
              { "layer": 1, "row": 1, "column": 3, "type": "ChargingStation", "connectivity": ["West", "East"] },
              { "layer": 1, "row": 1, "column": 4, "type": "HoistAccess", "connectivity": ["West"] },
              { "layer": 2, "row": 1, "column": 1, "type": "Location", "connectivity": ["East"] },
              { "layer": 2, "row": 1, "column": 2, "type": "Aisle", "connectivity": ["West", "East"] },
              { "layer": 2, "row": 1, "column": 3, "type": "ChargingStation", "connectivity": ["West", "East"] },
              { "layer": 2, "row": 1, "column": 4, "type": "HoistAccess", "connectivity": ["West"] }
            ]
          },
          "devices": [
            { "deviceId": "CONVEYOR-01", "deviceType": "Conveyor", "port": {{conveyorPort}}, "row": 1, "column": 1, "layer": 1 },
            { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{shuttlePort}}, "row": 1, "column": 2, "layer": 1, "initialBattery": {{initialBattery}} },
            { "deviceId": "LIFT-01", "deviceType": "Lift", "port": {{liftPort}}, "row": 1, "column": 4, "layer": 1 }
          ],
          "chargingStations": [
            { "layer": 1, "row": 1, "column": 3 },
            { "layer": 2, "row": 1, "column": 3 }
          ],
          "simulation": {
            "travelSecondsPerCell": {{travelSeconds}},
            "forkSecondsPerOperation": 0.02,
            "liftSecondsPerLayer": 0.02,
            "standbyBatteryDrainPerMinute": 0,
            "faultInjection": { "randomFailureRate": 0 }
          }
        }
        """;

    private static async Task WaitForPortsAsync(IHost host, int[] expectedPorts)
    {
        var server = host.Services.GetRequiredService<DeviceTcpServer>();
        await WaitUntilAsync(() => expectedPorts.All(p => server.BoundPorts.Contains(p)));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException("等待条件满足超时");
    }

    private static async Task RewriteAtomicAsync(string targetPath, string content)
    {
        var tmp = targetPath + ".tmp";
        await File.WriteAllTextAsync(tmp, content);
        File.Move(tmp, targetPath, overwrite: true);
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

    private static async Task<Envelope> ReadUntilAsync(Stream stream, MessageType type)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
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

    private static int GetFreePortDifferentFrom(params int[] existing)
    {
        while (true)
        {
            var port = GetFreePort();
            if (!existing.Contains(port))
                return port;
        }
    }
}
