using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

/// <summary>
/// 布局热重载端到端用例：轮询间隔设为 1 秒，改写临时 layout.json 后验证新布局生效或失败回滚。
/// 每个用例独立临时文件与端口，禁止用固定长 sleep 作为唯一等待手段。
/// </summary>
public class HotReloadEndToEndTests : IAsyncLifetime
{
    private static readonly TimeSpan ReloadTimeout = TimeSpan.FromSeconds(10);

    private readonly string _layoutPath = Path.Combine(Path.GetTempPath(), $"wcs-reload-{Guid.NewGuid():N}.json");
    private readonly CollectingLoggerProvider _logs = new();
    private IHost? _host;
    private DeviceTcpServer? _server;
    private int _initialPort;

    public async Task InitializeAsync()
    {
        _initialPort = GetFreePort();
        await File.WriteAllTextAsync(_layoutPath, LayoutJson(version: 1, port: _initialPort, initialBattery: 80));

        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:TickIntervalMilliseconds"] = "20",
                ["Simulator:LayoutPollIntervalSeconds"] = "1",
                ["Simulator:HeartbeatIntervalSeconds"] = "3600",
                ["Simulator:Layout:FilePath"] = _layoutPath,
            }))
            .ConfigureLogging(logging => logging.AddProvider(_logs))
            .ConfigureServices((context, services) => services.AddDeviceSimulator(context.Configuration))
            .Build();

        await _host.StartAsync();

        _server = _host.Services.GetRequiredService<DeviceTcpServer>();
        await WaitUntilAsync(
            () => _server.BoundPorts.Contains(_initialPort),
            TimeSpan.FromSeconds(5),
            $"模拟器未在初始端口 {_initialPort} 启动监听");
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
            await _host.StopAsync();
        _host?.Dispose();
        _logs.Dispose();
        DeleteIfExists(_layoutPath);
        DeleteIfExists(_layoutPath + ".tmp");
    }

    [Fact]
    public async Task VersionChanged_AppliesNewLayout()
    {
        var newPort = GetFreePortDifferentFrom(_initialPort);
        await RewriteLayoutAsync(LayoutJson(version: 2, port: newPort, initialBattery: 30));

        // 新端口一旦可连接，说明新布局（端口 + 初始电量 30）已经应用；
        // 连接重试同时充当热重载完成的轮询等待。
        using var client = await ConnectWithRetryAsync(newPort, ReloadTimeout);
        var stream = client.GetStream();

        await SendAsync(stream, Envelope.Create(
            MessageType.TaskRequest, "SHUTTLE-01",
            TaskRequestPayload.For("Fetch", new { column = 2, layer = 1 }),
            correlationId: "reload-1"));

        var accepted = await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));
        Assert.Equal("reload-1", accepted.CorrelationId);

        var completed = await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
        Assert.Equal("reload-1", completed.CorrelationId);

        // 任务完成后的电量应基于新布局的初始电量 30（一次 Fetch 约耗 0.7），而非旧布局的 80。
        var finalStatus = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
        var battery = finalStatus.Payload.GetProperty("status").GetProperty("batteryLevel").GetDouble();
        Assert.True(battery < 30, $"电量应基于新布局初始值 30 结算，实际 {battery}");
        Assert.True(battery > 25, $"电量不应偏离新初始值过多，实际 {battery}");
    }

    [Fact]
    public async Task PortConflict_RollsBackToPreviousLayout()
    {
        var blocked = new TcpListener(IPAddress.Loopback, 0);
        blocked.Start();
        try
        {
            var blockedPort = ((IPEndPoint)blocked.LocalEndpoint).Port;

            await RewriteLayoutAsync(LayoutJson(version: 2, port: blockedPort, initialBattery: 80));

            // 以「回滚日志」作为一次热重载失败并触发回滚的确定性信号。
            await WaitUntilAsync(
                () => _logs.Contains("启动失败"),
                ReloadTimeout,
                $"未在 {ReloadTimeout.TotalSeconds:0} 秒内观察到端口冲突回滚日志（已记录 {_logs.Count} 条日志）");

            // 回滚发生在日志之后（先记录错误，再恢复旧布局与监听器），因此仍需轮询等待旧端口恢复。
            await WaitUntilAsync(
                () => _server!.BoundPorts.Contains(_initialPort),
                TimeSpan.FromSeconds(5),
                $"回滚后旧端口 {_initialPort} 未恢复监听（当前绑定：{string.Join(", ", _server!.BoundPorts)}）");

            using var client = await ConnectWithRetryAsync(_initialPort, TimeSpan.FromSeconds(5));
            var stream = client.GetStream();

            await SendAsync(stream, Envelope.Create(
                MessageType.TaskRequest, "SHUTTLE-01",
                TaskRequestPayload.For("Fetch", new { column = 2, layer = 1 }),
                correlationId: "rollback-1"));

            var accepted = await ReadUntilAsync(stream, MessageType.TaskAccepted, TimeSpan.FromSeconds(5));
            Assert.Equal("rollback-1", accepted.CorrelationId);

            var completed = await ReadUntilAsync(stream, MessageType.TaskCompleted, TimeSpan.FromSeconds(5));
            Assert.Equal("rollback-1", completed.CorrelationId);

            // 宿主未退出：旧布局仍在注册表中，且监听器仍绑定旧端口。
            Assert.NotNull(_host!.Services.GetRequiredService<DeviceRegistry>().Find("SHUTTLE-01"));
            Assert.Contains(_initialPort, _server.BoundPorts);
        }
        finally
        {
            blocked.Stop();
        }
    }

    [Fact]
    public async Task StandbyBatteryDrainChanged_HotReloadsWithoutVersionBump()
    {
        var initialShuttle = _host!.Services.GetRequiredService<DeviceRegistry>().Find("SHUTTLE-01");
        Assert.NotNull(initialShuttle);

        // 仅修改 standbyBatteryDrainPerMinute（版本号保持 1 不变），应触发热重载
        await RewriteLayoutAsync(LayoutJson(version: 1, port: _initialPort, initialBattery: 80, standbyBatteryDrainPerMinute: 2.5));

        await WaitUntilAsync(
            () => _logs.Contains("已热重载"),
            ReloadTimeout,
            "修改 standbyBatteryDrainPerMinute 后未触发热重载");

        var reloadedShuttle = _host.Services.GetRequiredService<DeviceRegistry>().Find("SHUTTLE-01");
        Assert.NotNull(reloadedShuttle);
        Assert.NotSame(initialShuttle, reloadedShuttle);
    }

    private static string LayoutJson(int version, int port, double initialBattery, double standbyBatteryDrainPerMinute = 1.0) => $$"""
        {
          "version": {{version}},
          "warehouse": { "rows": 1, "columns": 10, "layers": 5 },
          "devices": [
            { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{port}}, "row": 1, "column": 1, "layer": 1, "initialBattery": {{initialBattery}} }
          ],
          "chargingStations": [ { "layer": 1, "column": 10 } ],
          "simulation": {
            "travelSecondsPerCell": 0.05,
            "forkSecondsPerOperation": 0.05,
            "standbyBatteryDrainPerMinute": {{standbyBatteryDrainPerMinute}},
            "faultInjection": { "randomFailureRate": 0 }
          }
        }
        """;

    /// <summary>先写临时文件再替换，避免宿主正在读取时读到半截 JSON；替换遇短暂占用时重试。</summary>
    private async Task RewriteLayoutAsync(string json)
    {
        var tempPath = _layoutPath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json);
        await MoveWithRetryAsync(tempPath, _layoutPath);
    }

    private static async Task MoveWithRetryAsync(string source, string destination)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string failureMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(100);
        }
        throw new TimeoutException(failureMessage);
    }

    private static async Task<TcpClient> ConnectWithRetryAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;
        while (DateTime.UtcNow < deadline)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                return client;
            }
            catch (SocketException ex)
            {
                lastError = ex;
                client.Dispose();
                await Task.Delay(100);
            }
        }
        throw new TimeoutException(
            $"在 {timeout.TotalSeconds:0} 秒内无法连接端口 {port}（最后一次错误：{lastError?.Message}）");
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

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // 测试清理尽力而为，避免隐藏真正的断言失败。
        }
    }

    /// <summary>收集日志的测试辅助提供程序，用于等待热重载回滚等确定性信号。</summary>
    private sealed class CollectingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public int Count => _messages.Count;

        public bool Contains(string fragment) => _messages.Any(m => m.Contains(fragment, StringComparison.Ordinal));

        public ILogger CreateLogger(string categoryName) => new CollectingLogger(_messages);

        public void Dispose()
        {
        }

        private sealed class CollectingLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception));
        }
    }
}
