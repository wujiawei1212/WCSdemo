using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ApiLayoutSourceTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(handler(request));
        }
    }

    [Fact]
    public async Task LoadAsync_ValidApiResponse_ReturnsNormalizedAndValidatedLayout()
    {
        const string json = """
            {
              "version": 2,
              "warehouse": { "rows": 2, "columns": 5, "layers": 1 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 1, "column": 1, "layer": 1, "initialBattery": 85 },
                { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301, "row": 1, "column": 5, "layer": 1 }
              ],
              "chargingStations": null,
              "simulation": null
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator", "sim-key");

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(2, layout!.Version);
        Assert.NotNull(layout.GridMap);
        Assert.NotNull(layout.ChargingStations);
        Assert.Empty(layout.ChargingStations);
        Assert.NotNull(layout.Simulation);
        Assert.NotNull(layout.Simulation.FaultInjection);
        Assert.True(handler.LastRequest!.Headers.TryGetValues("X-Simulator-Key", out var keys));
        Assert.Equal("sim-key", keys!.Single());
    }

    [Fact]
    public async Task LoadAsync_FullSimulatorExportResponse_ParsesGridAndSimulation()
    {
        const string json = """
            {
              "version": 4,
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
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 2, "column": 1, "layer": 1, "initialBattery": 75 },
                { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301, "row": 1, "column": 1, "layer": 1, "initialBattery": 100 }
              ],
              "chargingStations": [
                { "layer": 1, "column": 2, "row": 1 },
                { "layer": 2, "column": 2, "row": 1 }
              ],
              "simulation": {
                "travelSecondsPerCell": 0.6,
                "forkSecondsPerOperation": 1.2,
                "conveyorSecondsPerSegment": 1.1,
                "liftSecondsPerLayer": 3.0,
                "batteryDrainPerCell": 0.3,
                "forkBatteryDrain": 0.4,
                "chargeRatePerSecond": 1.2,
                "targetChargeLevel": 92,
                "statusReportIntervalSeconds": 4,
                "faultInjection": {
                  "randomFailureRate": 0.05,
                  "failOnTaskNumber": 3
                }
              }
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator");

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(4, layout!.Version);
        Assert.NotNull(layout.GridMap);
        Assert.Equal(GridCellType.HoistAccess, layout.GridMap!.Get(1, 1, 1).Type);
        Assert.Equal(GridCellType.ChargingStation, layout.GridMap.Get(2, 1, 2).Type);
        Assert.Equal(2, layout.Devices.Count);
        Assert.Equal(DeviceType.Shuttle, layout.Devices[0].DeviceType);
        Assert.Equal(75, layout.Devices[0].InitialBattery);
        Assert.Equal(2, layout.ChargingStations.Count);
        Assert.Equal(0.6, layout.Simulation.TravelSecondsPerCell);
        Assert.Equal(92, layout.Simulation.TargetChargeLevel);
        Assert.Equal(4, layout.Simulation.StatusReportIntervalSeconds);
        Assert.Equal(0.05, layout.Simulation.FaultInjection.RandomFailureRate);
        Assert.Equal(3, layout.Simulation.FaultInjection.FailOnTaskNumber);
        Assert.False(handler.LastRequest!.Headers.Contains("X-Simulator-Key"));
    }

    [Fact]
    public async Task LoadAsync_NotFound_ReturnsNull()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator");

        var layout = await source.LoadAsync();

        Assert.Null(layout);
    }

    [Fact]
    public async Task LoadAsync_MissingDeviceType_ThrowsJsonException()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 3, "layers": 1 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "port": 5101 }
              ],
              "chargingStations": []
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator");

        await Assert.ThrowsAsync<JsonException>(() => source.LoadAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task LoadAsync_HttpFailureStatus_ThrowsHttpRequestException(HttpStatusCode statusCode)
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(statusCode));
        using var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator");

        await Assert.ThrowsAsync<HttpRequestException>(() => source.LoadAsync());
    }

    [Fact]
    public void AddDeviceSimulator_ApiType_RegistersApiLayoutSource()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:Layout:Type"] = "Api",
                ["Simulator:Layout:EndpointUrl"] = "http://localhost:5000/api/v1/layouts/simulator",
                ["Simulator:Layout:ApiKey"] = "key-1",
            }))
            .ConfigureServices((context, services) => services.AddDeviceSimulator(context.Configuration))
            .Build();

        var source = host.Services.GetRequiredService<ILayoutSource>();

        Assert.IsType<ApiLayoutSource>(source);
    }

    [Fact]
    public async Task HostedService_ApiMode_RetriesStartupThenHotReloadsOnlyWhenSimulationChanges()
    {
        var port = GetFreePort();
        var requestCount = 0;
        var mode = 0; // 0: startup, 1: same, 2: changed, 3: error

        string BuildJson(double travelSecondsPerCell) => $$"""
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 1 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": {{port}}, "row": 1, "column": 1, "layer": 1, "initialBattery": 80 }
              ],
              "chargingStations": [ { "layer": 1, "column": 5 } ],
              "simulation": {
                "travelSecondsPerCell": {{travelSecondsPerCell}},
                "forkSecondsPerOperation": 0.05,
                "faultInjection": { "randomFailureRate": 0, "failOnTaskNumber": 0 }
              }
            }
            """;

        var handler = new StubHttpHandler(_ =>
        {
            var seq = Interlocked.Increment(ref requestCount);
            var currentMode = Volatile.Read(ref mode);
            if (currentMode == 0)
            {
                if (seq == 1)
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (seq == 2)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

                Volatile.Write(ref mode, 1);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(BuildJson(0.05), Encoding.UTF8, "application/json"),
                };
            }

            if (currentMode == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(BuildJson(0.05), Encoding.UTF8, "application/json"),
                };
            }

            if (currentMode == 2)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(BuildJson(0.25), Encoding.UTF8, "application/json"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });

        using var httpClient = new HttpClient(handler);
        using var logs = new CollectingLoggerProvider();

        using var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulator:TickIntervalMilliseconds"] = "20",
                ["Simulator:LayoutPollIntervalSeconds"] = "1",
                ["Simulator:HeartbeatIntervalSeconds"] = "3600",
                ["Simulator:Layout:Type"] = "Api",
                ["Simulator:Layout:EndpointUrl"] = "http://localhost:5000/api/v1/layouts/simulator",
            }))
            .ConfigureLogging(logging => logging.AddProvider(logs))
            .ConfigureServices((context, services) =>
            {
                services.AddDeviceSimulator(context.Configuration);
                services.AddSingleton<ILayoutSource>(
                    new ApiLayoutSource(httpClient, "http://localhost:5000/api/v1/layouts/simulator"));
            })
            .Build();

        await host.StartAsync();
        try
        {
            var server = host.Services.GetRequiredService<DeviceTcpServer>();
            await WaitUntilAsync(
                () => server.BoundPorts.Contains(port),
                TimeSpan.FromSeconds(8),
                "API 重试后模拟器未能启动监听");

            var initialShuttle = host.Services.GetRequiredService<DeviceRegistry>().Find("SHUTTLE-01");
            Assert.NotNull(initialShuttle);

            // 等待至少两次同参数轮询完成，验证不同 FaultInjectionOptions 实例不会误触发无限热重载
            var baselineRequests = Volatile.Read(ref requestCount);
            await WaitUntilAsync(
                () => Volatile.Read(ref requestCount) >= baselineRequests + 2,
                TimeSpan.FromSeconds(5),
                "未等到同参数轮询执行");
            Assert.Equal(0, logs.CountContaining("已热重载"));

            // 修改仿真参数（保持版本仍为 1），应触发一次热重载并替换设备实例
            Volatile.Write(ref mode, 2);
            await WaitUntilAsync(
                () => logs.CountContaining("已热重载") >= 1,
                TimeSpan.FromSeconds(5),
                "仿真参数变化未触发热重载");
            var reloadedShuttle = host.Services.GetRequiredService<DeviceRegistry>().Find("SHUTTLE-01");
            Assert.NotSame(initialShuttle, reloadedShuttle);

            // API 临时 500 应记录警告并保留当前布局
            Volatile.Write(ref mode, 3);
            await WaitUntilAsync(
                () => logs.CountContaining("读取布局失败，保留当前布局") >= 1,
                TimeSpan.FromSeconds(5),
                "API 返回 500 未记录保留当前布局警告");
            Assert.Contains(port, server.BoundPorts);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string failureMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(50);
        }

        throw new TimeoutException(failureMessage);
    }

    private sealed class CollectingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public int CountContaining(string fragment) =>
            _messages.Count(m => m.Contains(fragment, StringComparison.Ordinal));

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
