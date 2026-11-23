# WCS+WMS 阶段 1：解决方案骨架与设备协议契约 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 将解决方案重构为 `src/` + `tests/` 分层结构，并实现设备 TCP 协议的契约层（JSON 信封、消息 DTO、4 字节长度前缀编解码），为阶段 2 的模拟器与阶段 5 的 WCS 驱动提供稳定边界。

**Architecture:** 7 个 .NET 项目按 Clean Architecture 方向引用；`WcsDemo.Contracts` 零依赖，只包含协议模型与编解码。本阶段不含任何业务逻辑、TCP 服务器或客户端。

**Tech Stack:** .NET 10（net10.0）、xUnit、System.Text.Json

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

## Global Constraints

- 所有项目 `TargetFramework` 为 `net10.0`，`Nullable` 与 `ImplicitUsings` 开启
- `WcsDemo.Contracts` 与 `WcsDemo.Domain` 不得引用任何第三方 NuGet 包
- 协议 JSON 属性名使用 camelCase；枚举值序列化为 PascalCase 字符串（如 `"TaskRequest"`）
- 帧格式：4 字节**大端**长度前缀 + UTF-8 JSON 正文；单帧上限 1 MB
- 注释与提交信息使用中文；提交信息遵循 Conventional Commits（如 `feat: ...`、`chore: ...`）
- 本阶段禁止实现任何业务逻辑、TCP 监听/连接代码
- 每个任务完成且验证通过后立即提交
- 本计划对应设计文档第 11 节的阶段 1；后续阶段计划在阶段 1 完成后生成

---

### Task 1: 重构解决方案骨架

**Files:**
- Create dirs: `src/`, `tests/`
- Move: `WcsDemoWebApi/` → `src/WcsDemoWebApi/`（保留 git 历史）
- Delete: `WcsDemoWeb/`（Razor MVC 模板，阶段 6 以 `src/WcsDemo.Web` Vue 工程替代）
- Create: 6 个新项目 + 4 个测试项目（见步骤）
- Modify: `WcsDemoSolution.slnx`（重写项目清单）

**Interfaces:**
- Consumes: 无
- Produces: 解决方案内 11 个项目的目录结构与引用关系，供后续所有任务使用

- [ ] **Step 1: 移动现有项目、删除 MVC 模板、创建新项目**

在 `D:/.net/WCSDemo/WcsDemoSolution` 下执行：

```bash
mkdir -p src tests
git mv WcsDemoWebApi src/WcsDemoWebApi
git rm -r WcsDemoWeb

dotnet new classlib -n WcsDemo.Contracts -o src/WcsDemo.Contracts -f net10.0
dotnet new classlib -n WcsDemo.Domain -o src/WcsDemo.Domain -f net10.0
dotnet new classlib -n WcsDemo.Infrastructure -o src/WcsDemo.Infrastructure -f net10.0
dotnet new classlib -n WcsDemo.Wms -o src/WcsDemo.Wms -f net10.0
dotnet new classlib -n WcsDemo.Wcs -o src/WcsDemo.Wcs -f net10.0
dotnet new console -n WcsDemo.DeviceSimulator -o src/WcsDemo.DeviceSimulator -f net10.0

dotnet new xunit -n WcsDemo.Contracts.Tests -o tests/WcsDemo.Contracts.Tests -f net10.0
dotnet new xunit -n WcsDemo.Wms.Tests -o tests/WcsDemo.Wms.Tests -f net10.0
dotnet new xunit -n WcsDemo.Wcs.Tests -o tests/WcsDemo.Wcs.Tests -f net10.0
dotnet new xunit -n WcsDemoWebApi.Tests -o tests/WcsDemoWebApi.Tests -f net10.0
```

删除模板占位文件：

```bash
rm src/WcsDemo.Contracts/Class1.cs
rm src/WcsDemo.Domain/Class1.cs
rm src/WcsDemo.Infrastructure/Class1.cs
rm src/WcsDemo.Wms/Class1.cs
rm src/WcsDemo.Wcs/Class1.cs
rm tests/WcsDemo.Contracts.Tests/UnitTest1.cs
rm tests/WcsDemo.Wms.Tests/UnitTest1.cs
rm tests/WcsDemo.Wcs.Tests/UnitTest1.cs
rm tests/WcsDemoWebApi.Tests/UnitTest1.cs
rm src/WcsDemoWebApi/WeatherForecast.cs
rm src/WcsDemoWebApi/Controllers/WeatherForecastController.cs
```

- [ ] **Step 2: 建立项目引用关系**

```bash
dotnet add src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj reference src/WcsDemo.Domain/WcsDemo.Domain.csproj
dotnet add src/WcsDemo.Wms/WcsDemo.Wms.csproj reference src/WcsDemo.Domain/WcsDemo.Domain.csproj
dotnet add src/WcsDemo.Wcs/WcsDemo.Wcs.csproj reference src/WcsDemo.Domain/WcsDemo.Domain.csproj src/WcsDemo.Contracts/WcsDemo.Contracts.csproj
dotnet add src/WcsDemoWebApi/WcsDemoWebApi.csproj reference src/WcsDemo.Wms/WcsDemo.Wms.csproj src/WcsDemo.Wcs/WcsDemo.Wcs.csproj src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj
dotnet add src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj reference src/WcsDemo.Contracts/WcsDemo.Contracts.csproj
dotnet add tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj reference src/WcsDemo.Contracts/WcsDemo.Contracts.csproj
dotnet add tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj reference src/WcsDemo.Wms/WcsDemo.Wms.csproj
dotnet add tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj reference src/WcsDemo.Wcs/WcsDemo.Wcs.csproj
dotnet add tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj reference src/WcsDemoWebApi/WcsDemoWebApi.csproj
```

- [ ] **Step 3: 重写解决方案文件**

将 `WcsDemoSolution.slnx` 内容替换为：

```xml
<Solution>
  <Project Path="src/WcsDemo.Contracts/WcsDemo.Contracts.csproj" />
  <Project Path="src/WcsDemo.Domain/WcsDemo.Domain.csproj" />
  <Project Path="src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj" />
  <Project Path="src/WcsDemo.Wms/WcsDemo.Wms.csproj" />
  <Project Path="src/WcsDemo.Wcs/WcsDemo.Wcs.csproj" />
  <Project Path="src/WcsDemoWebApi/WcsDemoWebApi.csproj" />
  <Project Path="src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj" />
  <Project Path="tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj" />
  <Project Path="tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj" />
  <Project Path="tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj" />
  <Project Path="tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj" />
</Solution>
```

- [ ] **Step 4: 验证解决方案编译通过**

```bash
dotnet build WcsDemoSolution.slnx
```

Expected: `Build succeeded`，0 error（警告可忽略）。

- [ ] **Step 5: 提交**

```bash
git add -A
git commit -m "chore: 重构解决方案骨架为 src/tests 分层结构"
```

---

### Task 2: 协议 JSON 配置、消息类型与消息 DTO

**Files:**
- Create: `src/WcsDemo.Contracts/Protocol/ProtocolJson.cs`
- Create: `src/WcsDemo.Contracts/Protocol/MessageType.cs`
- Create: `src/WcsDemo.Contracts/Devices/Enums.cs`
- Create: `src/WcsDemo.Contracts/Devices/Position.cs`
- Create: `src/WcsDemo.Contracts/Devices/DeviceStatus.cs`
- Create: `src/WcsDemo.Contracts/Protocol/Messages/TaskMessages.cs`
- Create: `src/WcsDemo.Contracts/Protocol/Messages/StatusMessages.cs`
- Create: `src/WcsDemo.Contracts/Protocol/Messages/SystemMessages.cs`
- Test: `tests/WcsDemo.Contracts.Tests/MessageSerializationTests.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts` 项目（Task 1）
- Produces:
  - `WcsDemo.Contracts.Protocol.ProtocolJson.Options : JsonSerializerOptions`
  - `WcsDemo.Contracts.Protocol.MessageType`（Heartbeat / StatusReport / TaskRequest / TaskAccepted / TaskCompleted / TaskFailed / ClearFault）
  - `WcsDemo.Contracts.Devices.DeviceType`（Shuttle / Conveyor / Lift）
  - `WcsDemo.Contracts.Devices.DeviceState`（Offline / Idle / Busy / Charging / Fault）
  - `WcsDemo.Contracts.Devices.ChargingState`（NotCharging / Charging / FullyCharged）
  - `record Position(int Row, int Column, int Layer)`
  - `record DeviceStatus(string DeviceId, DeviceType DeviceType, DeviceState State, Position? Position = null, double? BatteryLevel = null, ChargingState ChargingState = ChargingState.NotCharging)`
  - `record TaskRequestPayload(string Command, JsonElement Args)` 及静态工厂 `For(string command, object args)`
  - `record TaskAcceptedPayload(string StepId)`、`record TaskCompletedPayload(string StepId)`、`record TaskFailedPayload(string StepId, string ErrorCode, string Message)`
  - `record StatusReportPayload(DeviceStatus Status)`、`record HeartbeatPayload()`、`record ClearFaultPayload()`

- [ ] **Step 1: 编写失败的序列化测试**

创建 `tests/WcsDemo.Contracts.Tests/MessageSerializationTests.cs`：

```csharp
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
}
```

- [ ] **Step 2: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 编译失败，提示找不到 `TaskRequestPayload`、`ProtocolJson` 等类型。

- [ ] **Step 3: 实现协议 JSON 配置与消息类型**

创建 `src/WcsDemo.Contracts/Protocol/ProtocolJson.cs`：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WcsDemo.Contracts.Protocol;

/// <summary>协议 JSON 序列化统一配置。</summary>
public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
```

创建 `src/WcsDemo.Contracts/Protocol/MessageType.cs`：

```csharp
namespace WcsDemo.Contracts.Protocol;

/// <summary>TCP 报文类型。</summary>
public enum MessageType
{
    /// <summary>心跳。</summary>
    Heartbeat,

    /// <summary>设备状态上报。</summary>
    StatusReport,

    /// <summary>下发子任务。</summary>
    TaskRequest,

    /// <summary>任务受理。</summary>
    TaskAccepted,

    /// <summary>任务完成。</summary>
    TaskCompleted,

    /// <summary>任务失败。</summary>
    TaskFailed,

    /// <summary>清故障复位。</summary>
    ClearFault,
}
```

创建 `src/WcsDemo.Contracts/Devices/Enums.cs`：

```csharp
namespace WcsDemo.Contracts.Devices;

/// <summary>设备类型。</summary>
public enum DeviceType
{
    Shuttle,
    Conveyor,
    Lift,
}

/// <summary>设备运行状态。</summary>
public enum DeviceState
{
    Offline,
    Idle,
    Busy,
    Charging,
    Fault,
}

/// <summary>充电状态。</summary>
public enum ChargingState
{
    NotCharging,
    Charging,
    FullyCharged,
}
```

创建 `src/WcsDemo.Contracts/Devices/Position.cs`：

```csharp
namespace WcsDemo.Contracts.Devices;

/// <summary>库位/设备坐标：排、列、层，从 1 开始。</summary>
public sealed record Position(int Row, int Column, int Layer);
```

创建 `src/WcsDemo.Contracts/Devices/DeviceStatus.cs`：

```csharp
namespace WcsDemo.Contracts.Devices;

/// <summary>设备状态快照。</summary>
public sealed record DeviceStatus(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position? Position = null,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging);
```

创建 `src/WcsDemo.Contracts/Protocol/Messages/TaskMessages.cs`：

```csharp
using System.Text.Json;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>子任务下发报文。</summary>
public sealed record TaskRequestPayload(string Command, JsonElement Args)
{
    /// <summary>用匿名对象构造参数。</summary>
    public static TaskRequestPayload For(string command, object args) =>
        new(command, JsonSerializer.SerializeToElement(args, ProtocolJson.Options));
}

/// <summary>子任务受理报文。</summary>
public sealed record TaskAcceptedPayload(string StepId);

/// <summary>子任务完成报文。</summary>
public sealed record TaskCompletedPayload(string StepId);

/// <summary>子任务失败报文。</summary>
public sealed record TaskFailedPayload(string StepId, string ErrorCode, string Message);
```

创建 `src/WcsDemo.Contracts/Protocol/Messages/StatusMessages.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>设备状态上报报文。</summary>
public sealed record StatusReportPayload(DeviceStatus Status);
```

创建 `src/WcsDemo.Contracts/Protocol/Messages/SystemMessages.cs`：

```csharp
namespace WcsDemo.Contracts.Protocol.Messages;

/// <summary>心跳报文。</summary>
public sealed record HeartbeatPayload();

/// <summary>清故障复位报文。</summary>
public sealed record ClearFaultPayload();
```

- [ ] **Step 4: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 4 个测试全部 PASS。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Contracts tests/WcsDemo.Contracts.Tests
git commit -m "feat: 添加设备协议消息模型与 JSON 配置"
```

---

### Task 3: 协议信封 Envelope

**Files:**
- Create: `src/WcsDemo.Contracts/Protocol/Envelope.cs`
- Test: `tests/WcsDemo.Contracts.Tests/EnvelopeTests.cs`

**Interfaces:**
- Consumes: `ProtocolJson.Options`、`MessageType`
- Produces:
  - `class Envelope`，属性：`int ProtocolVersion`（默认 1）、`string MessageId`（默认 `Guid.NewGuid().ToString("N")`）、`string? CorrelationId`、`string DeviceId`、`MessageType MessageType`、`DateTimeOffset Timestamp`（默认 `UtcNow`）、`JsonElement Payload`
  - `static Envelope Envelope.Create<T>(MessageType messageType, string deviceId, T payload, string? correlationId = null)`

- [ ] **Step 1: 编写失败的信封测试**

创建 `tests/WcsDemo.Contracts.Tests/EnvelopeTests.cs`：

```csharp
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
        Assert.Equal(5, decoded.Payload.GetProperty("column").GetInt32());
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
```

- [ ] **Step 2: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 编译失败，找不到 `Envelope`。

- [ ] **Step 3: 实现 Envelope**

创建 `src/WcsDemo.Contracts/Protocol/Envelope.cs`：

```csharp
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
```

- [ ] **Step 4: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 全部 PASS。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Contracts/Protocol/Envelope.cs tests/WcsDemo.Contracts.Tests/EnvelopeTests.cs
git commit -m "feat: 添加协议信封 Envelope"
```

---

### Task 4: 长度前缀编解码器 LengthPrefixCodec

**Files:**
- Create: `src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs`
- Test: `tests/WcsDemo.Contracts.Tests/LengthPrefixCodecTests.cs`

**Interfaces:**
- Consumes: `Envelope`、`ProtocolJson.Options`
- Produces:
  - `const int LengthPrefixCodec.MaxFrameBytes = 1_048_576`
  - `static byte[] LengthPrefixCodec.Encode(Envelope envelope)`
  - `static bool LengthPrefixCodec.TryDecode(ReadOnlySpan<byte> buffer, out Envelope? envelope, out int consumedBytes)`——缓冲不足返回 `false` 且 `consumedBytes = 0`；长度非法抛 `InvalidDataException`
  - `static Task<Envelope?> LengthPrefixCodec.ReadAsync(Stream stream, CancellationToken cancellationToken = default)`——流结束返回 `null`

- [ ] **Step 1: 编写失败的编解码测试**

创建 `tests/WcsDemo.Contracts.Tests/LengthPrefixCodecTests.cs`：

```csharp
using System.Buffers.Binary;
using System.Text;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class LengthPrefixCodecTests
{
    private static Envelope Heartbeat(string deviceId = "SHUTTLE-01") =>
        Envelope.Create(MessageType.Heartbeat, deviceId, new HeartbeatPayload());

    [Fact]
    public void Encode_WritesBigEndianLengthPrefix()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());

        var length = BinaryPrimitives.ReadInt32BigEndian(frame);
        Assert.Equal(frame.Length - 4, length);
    }

    [Fact]
    public void EncodeThenTryDecode_RoundTrips()
    {
        var original = Heartbeat();

        var frame = LengthPrefixCodec.Encode(original);
        var ok = LengthPrefixCodec.TryDecode(frame, out var decoded, out var consumed);

        Assert.True(ok);
        Assert.Equal(frame.Length, consumed);
        Assert.NotNull(decoded);
        Assert.Equal(original.MessageId, decoded!.MessageId);
        Assert.Equal(MessageType.Heartbeat, decoded.MessageType);
    }

    [Fact]
    public void TryDecode_PartialFrame_ReturnsFalseWithoutConsuming()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());
        var partial = frame.AsSpan(0, frame.Length / 2);

        var ok = LengthPrefixCodec.TryDecode(partial, out var decoded, out var consumed);

        Assert.False(ok);
        Assert.Null(decoded);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void TryDecode_StickyFrames_DecodesFirstFrameOnly()
    {
        var first = Heartbeat("SHUTTLE-01");
        var second = Heartbeat("SHUTTLE-02");
        var buffer = LengthPrefixCodec.Encode(first)
            .Concat(LengthPrefixCodec.Encode(second))
            .ToArray();

        var ok = LengthPrefixCodec.TryDecode(buffer, out var decoded, out var consumed);

        Assert.True(ok);
        Assert.Equal(first.MessageId, decoded!.MessageId);
        Assert.True(consumed < buffer.Length);
        Assert.True(LengthPrefixCodec.TryDecode(buffer.AsSpan(consumed), out var next, out _));
        Assert.Equal(second.MessageId, next!.MessageId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_048_577)]
    public void TryDecode_InvalidLength_Throws(int invalidLength)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(buffer, invalidLength);

        Assert.Throws<InvalidDataException>(() =>
            LengthPrefixCodec.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public async Task ReadAsync_ReadsOneFrameThenReturnsNullAtEndOfStream()
    {
        var envelope = Heartbeat();
        var frame = LengthPrefixCodec.Encode(envelope);
        using var stream = new MemoryStream(frame);

        var decoded = await LengthPrefixCodec.ReadAsync(stream);
        var end = await LengthPrefixCodec.ReadAsync(stream);

        Assert.NotNull(decoded);
        Assert.Equal(envelope.MessageId, decoded!.MessageId);
        Assert.Null(end);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 编译失败，找不到 `LengthPrefixCodec`。

- [ ] **Step 3: 实现 LengthPrefixCodec**

创建 `src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs`：

```csharp
using System.Buffers.Binary;
using System.Text.Json;

namespace WcsDemo.Contracts.Protocol;

/// <summary>4 字节大端长度前缀 + UTF-8 JSON 帧编解码。</summary>
public static class LengthPrefixCodec
{
    /// <summary>单帧最大字节数（1 MB）。</summary>
    public const int MaxFrameBytes = 1024 * 1024;

    /// <summary>将信封编码为完整帧。</summary>
    public static byte[] Encode(Envelope envelope)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>
    /// 尝试从缓冲区解析一帧。
    /// 数据不足返回 false（consumedBytes = 0）；长度非法抛 <see cref="InvalidDataException"/>。
    /// </summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> buffer,
        out Envelope? envelope,
        out int consumedBytes)
    {
        envelope = null;
        consumedBytes = 0;

        if (buffer.Length < 4)
            return false;

        var length = BinaryPrimitives.ReadInt32BigEndian(buffer);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        if (buffer.Length < 4 + length)
            return false;

        envelope = JsonSerializer.Deserialize<Envelope>(buffer.Slice(4, length), ProtocolJson.Options)
                   ?? throw new InvalidDataException("帧内容为空");
        consumedBytes = 4 + length;
        return true;
    }

    /// <summary>从流中读取一帧；流已结束返回 null。</summary>
    public static async Task<Envelope?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
            return null;

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, cancellationToken).ConfigureAwait(false))
            throw new EndOfStreamException("帧正文不完整");

        return JsonSerializer.Deserialize<Envelope>(body, ProtocolJson.Options)
               ?? throw new InvalidDataException("帧内容为空");
    }

    /// <summary>读取足量字节；流先结束返回 false。</summary>
    private static async Task<bool> ReadExactAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.Contracts.Tests/WcsDemo.Contracts.Tests.csproj
```

Expected: 全部 PASS（含 Theory 3 组参数）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs tests/WcsDemo.Contracts.Tests/LengthPrefixCodecTests.cs
git commit -m "feat: 添加长度前缀帧编解码器"
```

---

### Task 5: 阶段收尾验收

**Files:**
- Modify: `CLAUDE.md`（更新「当前阶段」为阶段 1 完成）

**Interfaces:**
- Consumes: 前 4 个任务的全部产出
- Produces: 阶段 1 可交付状态

- [ ] **Step 1: 运行全解决方案测试**

```bash
cd D:/.net/WCSDemo/WcsDemoSolution
dotnet test WcsDemoSolution.slnx
```

Expected: 所有测试项目 PASS，0 failed。

- [ ] **Step 2: 确认没有越界实现**

检查 `src/` 下不存在 `Socket`、`TcpListener`、`TcpClient`、EF Core、ASP.NET 控制器等业务/通信代码（本阶段产出应只有项目骨架与 Contracts 类型）。

```bash
grep -r "TcpListener\|TcpClient\|DbContext\|ControllerBase" src --include="*.cs" || echo "OK: 无越界代码"
```

Expected: 输出 `OK: 无越界代码`。

- [ ] **Step 3: 更新 CLAUDE.md 当前阶段**

将 `CLAUDE.md` 中「## 当前阶段（2026年11月23日）」一节替换为：

```markdown
## 当前阶段（2026年11月23日）

阶段 1（解决方案骨架 + 协议契约）已完成，测试全绿。下一步：按
`WcsDemoSolution/docs/superpowers/plans/2026-11-23-wcs-wms-phase-1-foundation.md`
之后的阶段计划继续实施（阶段 2：设备模拟器）。
```

- [ ] **Step 4: 提交**

```bash
git add CLAUDE.md
git commit -m "docs: 阶段 1 收尾，更新当前进度"
```
