# WCS+WMS 阶段 2：设备模拟器 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 将 `WcsDemo.DeviceSimulator` 从 Hello World 实现为可独立运行的设备模拟器进程：三类设备（穿梭车/输送线/提升机）的状态机与耗时模型、穿梭车电量与充电桩仿真、故障注入、TCP 服务端、基于文件的布局与仿真参数加载及热重载，并偿还阶段 1 遗留的契约层技术债。

**Architecture:** 设备仿真逻辑为纯同步状态机，由宿主循环以固定 tick 推进（`Tick(TimeSpan)`），不依赖真实时钟，因而完全可单元测试；TCP 层只负责帧收发与消息路由（按 `Envelope.DeviceId` 路由到设备，按端口广播状态与心跳）。模拟器不依赖 Domain/Infrastructure/WebApi，只依赖 `WcsDemo.Contracts`。配置分两级：进程级配置（监听地址、tick、轮询间隔）来自 appsettings；**运行时可配置的仿真参数**（耗时、耗电、充电、故障注入）随布局一起提供，阶段 4 改由前端设备管理页编辑、API 返回。

**Tech Stack:** .NET 10（net10.0）、Microsoft.Extensions.Hosting 10.0.1、System.Text.Json、System.Threading.Channels、xUnit

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（第 5 节）

## Global Constraints

- 所有项目 `TargetFramework` 为 `net10.0`，`Nullable` 与 `ImplicitUsings` 开启
- `WcsDemo.Contracts` 保持零第三方依赖；`WcsDemo.DeviceSimulator` 只引用 `WcsDemo.Contracts`
- 协议 JSON：属性 camelCase；枚举 PascalCase 字符串，**拒绝整数值**
- 帧格式：4 字节**大端**长度前缀 + UTF-8 JSON；单帧上限 1 MB
- 端口规划：按设备类型分段——穿梭车从 5101 起、输送线从 5201 起、提升机从 5301 起；**每台设备独立端口**，布局校验要求端口唯一
- 设备状态机：`Idle → Busy → Idle`，异常进入 `Fault`（需 `ClearFault` 复位）；充电时穿梭车为 `Charging`
- 默认仿真参数：每格移动 1.0s（设计未定，本计划裁决）、叉取 2.0s（裁决）、输送线每段 1.5s、提升机每层 4s、耗电 0.2%/格、叉取耗电 0.5%/次（裁决）、充电 0.5%/秒、目标电量 90%
- 注释与提交信息使用中文；提交信息遵循 Conventional Commits
- 每个任务完成且测试通过后立即提交
- 本阶段**不实现**：WCS 客户端、HTTP API、数据库、SignalR、前端页面

## 本阶段裁决（写入 progress.md）

1. **布局来源**：阶段 2 用本地 JSON 文件（`ILayoutSource` 抽象 + `FileLayoutSource`，每 5 秒轮询，比较 `version` 字段判断变化）。阶段 4 接入 API 时新增 `ApiLayoutSource`，其余代码不变。
2. **仿真参数与布局同源**：耗时、耗电、充电、故障注入等参数写在布局 JSON 的 `simulation` 节，与设备清单共用 `version` 热重载；阶段 4 改由前端设备管理页编辑、API 返回。进程级参数（监听地址、tick 间隔、心跳/轮询间隔）仍留在 appsettings。
3. **参数粒度**：阶段 2 为全局参数；每设备覆写（如单台车速度不同）留到后续需要时扩展 `DeviceSpec`，不提前实现。
4. **任务关联键**：TaskAccepted/TaskCompleted/TaskFailed 的 `StepId` = 请求信封的 `CorrelationId`，为空时回退 `MessageId`（为解决阶段 1 技术债 7：阶段 5 驱动必须使用 `CorrelationId`）。
5. **心跳信封**：模拟器发出的心跳 `deviceId` 固定为 `"SIMULATOR"`，WCS 侧按连接而非 DeviceId 校验心跳。
6. **热重载语义**：应用新布局时重建全部设备实例（电量回到布局初始值），仅在无运行中任务时执行；端口集合变化时重启监听器；故障注入计数随新布局重置。
7. **穿梭车层间移动**按 `TravelSecondsPerCell` 计（列差 + 层差）；电量在任务完成时一次性扣减。
8. **充电结束**：达到 `TargetChargeLevel` 后停止充电、`State` 回 `Idle`、`ChargingState` 置 `FullyCharged`，位置保持在桩位（不模拟离桩位移）。
9. **消息广播**：状态上报与任务结果只发给设备所在**端口**的所有已连接会话；心跳广播给全部会话。
10. **端口规划**：按类型分段（穿梭车 5101+、输送线 5201+、提升机 5301+），每台设备独立端口，布局校验要求端口唯一。WCS 驱动（阶段 5）按**端口**建立连接，消息按 `Envelope.DeviceId` 路由到设备，因此一台车一个连接，与真实设备一机一端口一致。

---

### Task 1: Contracts 入站校验与编解码加固

偿还阶段 1 技术债 1–5：缺字段被默认值掩盖、枚举接受整数、截断帧头当 EOF、`Encode(null)`、分片流未覆盖。

**Files:**
- Modify: `src/WcsDemo.Contracts/Protocol/Envelope.cs`
- Modify: `src/WcsDemo.Contracts/Protocol/ProtocolJson.cs`
- Modify: `src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs`
- Test: `tests/WcsDemo.Contracts.Tests/EnvelopeTests.cs`
- Test: `tests/WcsDemo.Contracts.Tests/MessageSerializationTests.cs`
- Test: `tests/WcsDemo.Contracts.Tests/LengthPrefixCodecTests.cs`

**Interfaces:**
- Consumes: 阶段 1 的 `Envelope`、`ProtocolJson.Options`、`LengthPrefixCodec`
- Produces: 与阶段 1 相同签名，行为更严格：
  - `LengthPrefixCodec.ReadAsync` 在干净 EOF 返回 `null`，帧头/正文截断抛 `EndOfStreamException`
  - `LengthPrefixCodec.Encode(Envelope envelope)` 为 null 抛 `ArgumentNullException`
  - `ProtocolJson.Options` 拒绝整数值枚举

- [ ] **Step 1: 写失败测试（信封必填字段）**

在 `tests/WcsDemo.Contracts.Tests/EnvelopeTests.cs` 的类内追加：

```csharp
    private const string ValidEnvelopeJson =
        """{"protocolVersion":1,"messageId":"a","deviceId":"D","messageType":"Heartbeat","timestamp":"2026-11-24T00:00:00+00:00","payload":{}}""";

    [Theory]
    [InlineData("protocolVersion")]
    [InlineData("messageId")]
    [InlineData("deviceId")]
    [InlineData("messageType")]
    [InlineData("timestamp")]
    [InlineData("payload")]
    public void Deserialize_MissingRequiredField_Throws(string fieldName)
    {
        var node = JsonNode.Parse(ValidEnvelopeJson)!.AsObject();
        node.Remove(fieldName);

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<Envelope>(node.ToJsonString(), ProtocolJson.Options));
    }
```

在文件顶部补 `using System.Text.Json.Nodes;`。

- [ ] **Step 2: 写失败测试（枚举拒绝整数）**

在 `tests/WcsDemo.Contracts.Tests/MessageSerializationTests.cs` 的类内追加：

```csharp
    [Fact]
    public void Deserialize_IntegerEnumValue_Throws()
    {
        const string json =
            """{"protocolVersion":1,"messageId":"a","deviceId":"D","messageType":3,"timestamp":"2026-11-24T00:00:00+00:00","payload":{}}""";

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options));
    }
```

- [ ] **Step 3: 写失败测试（编解码加固）**

在 `tests/WcsDemo.Contracts.Tests/LengthPrefixCodecTests.cs` 的类内追加：

```csharp
    [Fact]
    public void Encode_NullEnvelope_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => LengthPrefixCodec.Encode(null!));
    }

    [Fact]
    public async Task ReadAsync_FragmentedStream_ReadsWholeFrame()
    {
        var envelope = Heartbeat();
        var frame = LengthPrefixCodec.Encode(envelope);
        await using var stream = new OneByteAtATimeStream(frame);

        var decoded = await LengthPrefixCodec.ReadAsync(stream);

        Assert.NotNull(decoded);
        Assert.Equal(envelope.MessageId, decoded!.MessageId);
    }

    [Fact]
    public async Task ReadAsync_TruncatedHeader_Throws()
    {
        using var stream = new MemoryStream(new byte[] { 0, 0 });

        await Assert.ThrowsAsync<EndOfStreamException>(() => LengthPrefixCodec.ReadAsync(stream));
    }

    [Fact]
    public async Task ReadAsync_TruncatedBody_Throws()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());
        using var stream = new MemoryStream(frame, 0, frame.Length - 5);

        await Assert.ThrowsAsync<EndOfStreamException>(() => LengthPrefixCodec.ReadAsync(stream));
    }

    private sealed class OneByteAtATimeStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= data.Length)
                return ValueTask.FromResult(0);
            buffer.Span[0] = data[_position++];
            return ValueTask.FromResult(1);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
```

- [ ] **Step 4: 运行测试确认失败**

```bash
cd WcsDemoSolution
dotnet test tests/WcsDemo.Contracts.Tests -v minimal
```

Expected: 新增用例失败（缺少 `[JsonRequired]`、整数枚举被接受、`ReadAsync` 截断帧头返回 null、`Encode(null)` 抛 `NullReferenceException` 而非 `ArgumentNullException`）。

- [ ] **Step 5: 修改 `Envelope`**

将 `src/WcsDemo.Contracts/Protocol/Envelope.cs` 替换为：

```csharp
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

    /// <summary>发送时间（UTC）。</summary>
    [JsonRequired]
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>消息载荷。</summary>
    [JsonRequired]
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

- [ ] **Step 6: 修改 `ProtocolJson`**

将 `Create()` 中的转换器行替换为：

```csharp
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
```

- [ ] **Step 7: 修改 `LengthPrefixCodec`**

将 `src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs` 替换为：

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
        ArgumentNullException.ThrowIfNull(envelope);

        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
        if (payload.Length > MaxFrameBytes)
            throw new InvalidOperationException($"帧正文超过 {MaxFrameBytes} 字节：{payload.Length}");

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

    /// <summary>从流中读取一帧；流在帧边界干净结束返回 null，帧头或正文截断抛 <see cref="EndOfStreamException"/>。</summary>
    public static async Task<Envelope?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        var headerRead = await ReadUpToAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (headerRead == 0)
            return null;
        if (headerRead < header.Length)
            throw new EndOfStreamException("帧头不完整");

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        var body = new byte[length];
        if (await ReadUpToAsync(stream, body, cancellationToken).ConfigureAwait(false) < length)
            throw new EndOfStreamException("帧正文不完整");

        return JsonSerializer.Deserialize<Envelope>(body, ProtocolJson.Options)
               ?? throw new InvalidDataException("帧内容为空");
    }

    /// <summary>读取至多 buffer.Length 字节，返回实际读取字节数；流提前结束则返回已读数量。</summary>
    private static async Task<int> ReadUpToAsync(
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
                break;
            offset += read;
        }
        return offset;
    }
}
```

- [ ] **Step 8: 运行全部契约测试**

```bash
dotnet test tests/WcsDemo.Contracts.Tests -v minimal
```

Expected: 全部通过（原有 16 个 + 新增用例）。

- [ ] **Step 9: 提交**

```bash
git add src/WcsDemo.Contracts tests/WcsDemo.Contracts.Tests
git commit -m "fix: 加固协议信封校验与长度前缀编解码"
```

---

### Task 2: 模拟器项目骨架、配置分离与设备抽象

建立测试项目、进程级配置、运行时仿真参数、设备事件/结果类型、设备状态机基类与故障注入器。本任务的 `FakeDevice` 测试替身供后续任务复用。

**Files:**
- Modify: `src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj`
- Modify: `WcsDemoSolution.slnx`
- Create: `src/WcsDemo.DeviceSimulator/SimulatorOptions.cs`
- Create: `src/WcsDemo.DeviceSimulator/SimulationParameters.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/DeviceSpec.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceEvent.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceCommandResult.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceCommandPlan.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/FaultInjector.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs`
- Create: `tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj`（模板生成）
- Create: `tests/WcsDemo.DeviceSimulator.Tests/TestDevices.cs`
- Create: `tests/WcsDemo.DeviceSimulator.Tests/SimulatedDeviceBaseTests.cs`
- Create: `tests/WcsDemo.DeviceSimulator.Tests/FaultInjectorTests.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts.Devices`（`DeviceType`、`DeviceState`、`DeviceStatus`、`Position`）
- Produces:
  - `SimulatorOptions`（进程级，配置节 `Simulator`）+ `LayoutSourceOptions`
  - `SimulationParameters`（运行时参数，来自布局文件）：`TravelSecondsPerCell`、`ForkSecondsPerOperation`、`ConveyorSecondsPerSegment`、`LiftSecondsPerLayer`、`BatteryDrainPerCell`、`ForkBatteryDrain`、`ChargeRatePerSecond`、`TargetChargeLevel`、`StatusReportIntervalSeconds`、`FaultInjection`
  - `FaultInjectionOptions`、`FaultInjector.Evaluate()` 返回 `InjectedFault`、`FaultInjector.Update(FaultInjectionOptions)`
  - `DeviceSpec(string DeviceId, DeviceType DeviceType, int Port, int Row = 1, int Column = 1, int Layer = 1, double InitialBattery = 100)`
  - `ISimulatedDevice`：`DeviceId`、`DeviceType`、`IsBusy`、`HandleCommand(string stepId, string command, JsonElement args)`、`Tick(TimeSpan delta)`、`ClearFault()`、`Snapshot()`
  - `DeviceEvent` 及其派生 `TaskCompletedEvent`、`TaskFailedEvent`、`DeviceStatusChangedEvent`
  - `DeviceCommandResult`、`DeviceCommandPlan`
  - `SimulatedDeviceBase`：构造 `(DeviceSpec, SimulationParameters, FaultInjector)`；子类实现 `TryPlan`，可选覆写 `OnTick`/`ApplyBatteryCost`/`OnCommandStarted`/`OnCommandFinished`/`SnapshotCore`

- [ ] **Step 1: 创建测试项目并接入解决方案**

在 `WcsDemoSolution` 目录执行：

```bash
dotnet new xunit -n WcsDemo.DeviceSimulator.Tests -o tests/WcsDemo.DeviceSimulator.Tests -f net10.0
rm tests/WcsDemo.DeviceSimulator.Tests/UnitTest1.cs
dotnet add tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj reference src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj
```

在 `WcsDemoSolution.slnx` 中追加一行（放在最后一个测试项目之后）：

```xml
  <Project Path="tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj" />
```

- [ ] **Step 2: 更新模拟器 csproj**

将 `src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj` 替换为：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="10.0.1" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\WcsDemo.Contracts\WcsDemo.Contracts.csproj" />
  </ItemGroup>

  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <None Update="appsettings.json" CopyToOutputDirectory="PreserveNewest" />
    <None Update="layout.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>

</Project>
```

- [ ] **Step 3: 写失败测试（故障注入器）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/FaultInjectorTests.cs`：

```csharp
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class FaultInjectorTests
{
    [Fact]
    public void Evaluate_ZeroRate_ReturnsNone()
    {
        var injector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 0.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
    }

    [Fact]
    public void Evaluate_FullRate_ReturnsRandom()
    {
        var injector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 1 }, () => 0.0);

        Assert.Equal(InjectedFault.Random, injector.Evaluate());
    }

    [Fact]
    public void Evaluate_ScheduledTaskNumber_FailsOnlyThatTask()
    {
        var injector = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 2 },
            () => 1.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
        Assert.Equal(InjectedFault.Scheduled, injector.Evaluate());
        Assert.Equal(InjectedFault.None, injector.Evaluate());
    }

    [Fact]
    public void Update_ReplacesOptionsAndResetsCounter()
    {
        var injector = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0 },
            () => 1.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
        injector.Update(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });

        Assert.Equal(InjectedFault.Scheduled, injector.Evaluate());
    }
}
```

- [ ] **Step 4: 写失败测试（设备基类与参数默认值）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/TestDevices.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Tests;

/// <summary>测试替身：支持 Wait 命令，耗时由 WaitDuration 控制。</summary>
public sealed class FakeDevice : SimulatedDeviceBase
{
    public FakeDevice(FaultInjector faultInjector, SimulationParameters? parameters = null)
        : base(new DeviceSpec("FAKE-01", DeviceType.Lift, 5301), parameters ?? new SimulationParameters(), faultInjector)
    {
    }

    public TimeSpan WaitDuration { get; set; } = TimeSpan.FromSeconds(1);

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args) =>
        string.Equals(command, "Wait", StringComparison.OrdinalIgnoreCase)
            ? new DeviceCommandPlan(command, WaitDuration, 0, null)
            : null;
}
```

创建 `tests/WcsDemo.DeviceSimulator.Tests/SimulatedDeviceBaseTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class SimulatedDeviceBaseTests
{
    private static JsonElement NoArgs =>
        JsonSerializer.SerializeToElement(new { });

    private static FakeDevice CreateDevice(FaultInjectionOptions? faultOptions = null) =>
        new(new FaultInjector(faultOptions ?? new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));

    [Fact]
    public void DefaultSimulationParameters_MatchDesignDefaults()
    {
        var parameters = new SimulationParameters();

        Assert.Equal(1.0, parameters.TravelSecondsPerCell);
        Assert.Equal(2.0, parameters.ForkSecondsPerOperation);
        Assert.Equal(1.5, parameters.ConveyorSecondsPerSegment);
        Assert.Equal(4.0, parameters.LiftSecondsPerLayer);
        Assert.Equal(0.2, parameters.BatteryDrainPerCell);
        Assert.Equal(0.5, parameters.ForkBatteryDrain);
        Assert.Equal(0.5, parameters.ChargeRatePerSecond);
        Assert.Equal(90.0, parameters.TargetChargeLevel);
        Assert.Equal(5, parameters.StatusReportIntervalSeconds);
    }

    [Fact]
    public void NewDevice_IsIdle()
    {
        var device = CreateDevice();

        Assert.Equal(DeviceState.Idle, device.State);
        Assert.False(device.IsBusy);
    }

    [Fact]
    public void HandleCommand_WhenIdle_AcceptsAndBecomesBusy()
    {
        var device = CreateDevice();

        var result = device.HandleCommand("step-1", "Wait", NoArgs);

        Assert.True(result.Accepted);
        Assert.Equal(DeviceState.Busy, device.State);
        Assert.True(device.IsBusy);
    }

    [Fact]
    public void HandleCommand_WhenBusy_IsRejected()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var result = device.HandleCommand("step-2", "Wait", NoArgs);

        Assert.False(result.Accepted);
        Assert.Equal("DEVICE_BUSY", result.ErrorCode);
    }

    [Fact]
    public void HandleCommand_UnknownCommand_IsRejected()
    {
        var device = CreateDevice();

        var result = device.HandleCommand("step-1", "Fly", NoArgs);

        Assert.False(result.Accepted);
        Assert.Equal("UNKNOWN_COMMAND", result.ErrorCode);
    }

    [Fact]
    public void Tick_WhenDurationElapsed_EmitsCompletedAndReturnsIdle()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is TaskCompletedEvent { StepId: "step-1" });
        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Idle, device.State);
        Assert.False(device.IsBusy);
    }

    [Fact]
    public void Tick_BeforeDurationElapsed_KeepsBusy()
    {
        var device = CreateDevice();
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromMilliseconds(400));

        Assert.DoesNotContain(events, e => e is TaskCompletedEvent);
        Assert.Equal(DeviceState.Busy, device.State);
    }

    [Fact]
    public void Tick_ScheduledFault_EmitsFailedAndEntersFaultState()
    {
        var device = CreateDevice(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });
        device.HandleCommand("step-1", "Wait", NoArgs);

        var events = device.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is TaskFailedEvent { StepId: "step-1", ErrorCode: "SCHEDULED_FAULT" });
        Assert.Equal(DeviceState.Fault, device.State);
    }

    [Fact]
    public void HandleCommand_InFaultState_IsRejectedUntilCleared()
    {
        var device = CreateDevice(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });
        device.HandleCommand("step-1", "Wait", NoArgs);
        device.Tick(TimeSpan.FromSeconds(1));

        var rejected = device.HandleCommand("step-2", "Wait", NoArgs);
        var cleared = device.ClearFault();

        Assert.False(rejected.Accepted);
        Assert.Equal("DEVICE_FAULT", rejected.ErrorCode);
        Assert.True(cleared);
        Assert.Equal(DeviceState.Idle, device.State);
    }
}
```

- [ ] **Step 5: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 编译失败（`SimulationParameters`、`FaultInjector`、`SimulatedDeviceBase` 等类型不存在，`CS0246`）。

- [ ] **Step 6: 实现配置类型**

创建 `src/WcsDemo.DeviceSimulator/SimulatorOptions.cs`（**仅进程级配置**）：

```csharp
namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器进程级配置，绑定 appsettings.json 的 Simulator 节。仿真参数见 <see cref="SimulationParameters"/>。</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    /// <summary>仿真步长（毫秒）。</summary>
    public int TickIntervalMilliseconds { get; set; } = 100;

    /// <summary>心跳发送间隔（秒）。</summary>
    public int HeartbeatIntervalSeconds { get; set; } = 3;

    /// <summary>布局文件轮询间隔（秒）。</summary>
    public int LayoutPollIntervalSeconds { get; set; } = 5;

    /// <summary>监听地址，Docker 部署时改为 0.0.0.0。</summary>
    public string ListenAddress { get; set; } = "127.0.0.1";

    public LayoutSourceOptions Layout { get; set; } = new();
}

/// <summary>布局来源配置。</summary>
public sealed class LayoutSourceOptions
{
    /// <summary>来源类型，当前仅支持 File。</summary>
    public string Type { get; set; } = "File";

    /// <summary>布局 JSON 文件路径（相对路径以程序目录为基准）。</summary>
    public string FilePath { get; set; } = "layout.json";
}
```

创建 `src/WcsDemo.DeviceSimulator/SimulationParameters.cs`（**运行时可配置**）：

```csharp
namespace WcsDemo.DeviceSimulator;

/// <summary>
/// 运行时仿真参数，随布局文件提供、随布局版本热重载。
/// 阶段 4 起由前端设备管理页编辑，经 API 返回。
/// </summary>
public sealed record SimulationParameters
{
    /// <summary>穿梭车每移动一格耗时（秒）。</summary>
    public double TravelSecondsPerCell { get; init; } = 1.0;

    /// <summary>穿梭车叉取/放货耗时（秒）。</summary>
    public double ForkSecondsPerOperation { get; init; } = 2.0;

    /// <summary>输送线每段耗时（秒）。</summary>
    public double ConveyorSecondsPerSegment { get; init; } = 1.5;

    /// <summary>提升机每层耗时（秒）。</summary>
    public double LiftSecondsPerLayer { get; init; } = 4.0;

    /// <summary>每移动一格耗电（%）。</summary>
    public double BatteryDrainPerCell { get; init; } = 0.2;

    /// <summary>每次叉取耗电（%）。</summary>
    public double ForkBatteryDrain { get; init; } = 0.5;

    /// <summary>充电速率（%/秒）。</summary>
    public double ChargeRatePerSecond { get; init; } = 0.5;

    /// <summary>目标电量（%），达到后停止充电。</summary>
    public double TargetChargeLevel { get; init; } = 90;

    /// <summary>充电中电量上报间隔（秒）。</summary>
    public int StatusReportIntervalSeconds { get; init; } = 5;

    /// <summary>故障注入配置。</summary>
    public FaultInjectionOptions FaultInjection { get; init; } = new();
}

/// <summary>故障注入配置。</summary>
public sealed class FaultInjectionOptions
{
    /// <summary>随机故障概率（0–1）。</summary>
    public double RandomFailureRate { get; set; } = 0.01;

    /// <summary>指定第 N 次任务必故障（0 表示关闭）。</summary>
    public int FailOnTaskNumber { get; set; }
}
```

- [ ] **Step 7: 实现设备模型类型**

创建 `src/WcsDemo.DeviceSimulator/Layout/DeviceSpec.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局中的单个设备定义。</summary>
public sealed record DeviceSpec(
    string DeviceId,
    DeviceType DeviceType,
    int Port,
    int Row = 1,
    int Column = 1,
    int Layer = 1,
    double InitialBattery = 100);
```

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceCommandResult.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>任务受理结果。</summary>
public sealed record DeviceCommandResult(bool Accepted, string? ErrorCode, string? Message)
{
    public static DeviceCommandResult Ok { get; } = new(true, null, null);

    public static DeviceCommandResult Rejected(string errorCode, string message) =>
        new(false, errorCode, message);
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceCommandPlan.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备对一条命令的执行计划：耗时、耗电、完成后的位置。</summary>
public sealed record DeviceCommandPlan(
    string Command,
    TimeSpan Duration,
    double BatteryCost,
    Position? TargetPosition);
```

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceEvent.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备仿真产生的事件，由宿主翻译为协议消息。</summary>
public abstract record DeviceEvent(string DeviceId);

/// <summary>任务完成。</summary>
public sealed record TaskCompletedEvent(string DeviceId, string StepId) : DeviceEvent(DeviceId);

/// <summary>任务失败。</summary>
public sealed record TaskFailedEvent(
    string DeviceId,
    string StepId,
    string ErrorCode,
    string Message) : DeviceEvent(DeviceId);

/// <summary>设备状态变化，需要上报 StatusReport。</summary>
public sealed record DeviceStatusChangedEvent(DeviceStatus Status) : DeviceEvent(Status.DeviceId);
```

创建 `src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>可被调度推进的模拟设备。</summary>
public interface ISimulatedDevice
{
    string DeviceId { get; }

    DeviceType DeviceType { get; }

    bool IsBusy { get; }

    /// <summary>受理一条任务命令；立即返回受理或拒绝结果。</summary>
    DeviceCommandResult HandleCommand(string stepId, string command, JsonElement args);

    /// <summary>推进仿真时钟，返回本步产生的事件。</summary>
    IReadOnlyList<DeviceEvent> Tick(TimeSpan delta);

    /// <summary>清除故障；非故障状态返回 false。</summary>
    bool ClearFault();

    DeviceStatus Snapshot();
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/FaultInjector.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>故障注入类型。</summary>
public enum InjectedFault
{
    None,
    Random,
    Scheduled,
}

/// <summary>按任务次数评估是否注入故障；所有设备共享同一实例使「第 N 次任务」为全局计数。</summary>
public sealed class FaultInjector
{
    private readonly Func<double> _nextDouble;
    private volatile FaultInjectionOptions _options;
    private int _taskCount;

    public FaultInjector(FaultInjectionOptions? options = null, Func<double>? nextDouble = null)
    {
        _options = options ?? new FaultInjectionOptions();
        _nextDouble = nextDouble ?? Random.Shared.NextDouble;
    }

    /// <summary>替换配置并重置任务计数；布局热重载时调用。</summary>
    public void Update(FaultInjectionOptions options)
    {
        _options = options;
        Interlocked.Exchange(ref _taskCount, 0);
    }

    /// <summary>登记一次新任务并给出故障决策。</summary>
    public InjectedFault Evaluate()
    {
        var options = _options;
        var taskNumber = Interlocked.Increment(ref _taskCount);
        if (options.FailOnTaskNumber > 0 && taskNumber == options.FailOnTaskNumber)
            return InjectedFault.Scheduled;

        return _nextDouble() < options.RandomFailureRate
            ? InjectedFault.Random
            : InjectedFault.None;
    }
}
```

- [ ] **Step 8: 实现 `SimulatedDeviceBase`**

创建 `src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>
/// 设备状态机基类：Idle → Busy → Idle，异常进入 Fault。
/// 任务耗时通过 Tick 推进，耗电与位置变更在任务完成时一次性结算。
/// </summary>
public abstract class SimulatedDeviceBase : ISimulatedDevice
{
    private readonly FaultInjector _faultInjector;
    private readonly object _gate = new();

    private string? _activeStepId;
    private TimeSpan _remaining;
    private bool _willFail;
    private string? _failureCode;
    private Position? _pendingTarget;
    private double _pendingBatteryCost;

    protected SimulatedDeviceBase(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
    {
        DeviceId = spec.DeviceId;
        DeviceType = spec.DeviceType;
        CurrentPosition = new Position(spec.Row, spec.Column, spec.Layer);
        Parameters = parameters;
        _faultInjector = faultInjector;
    }

    public string DeviceId { get; }

    public DeviceType DeviceType { get; }

    public DeviceState State { get; protected set; } = DeviceState.Idle;

    public Position CurrentPosition { get; protected set; }

    protected SimulationParameters Parameters { get; }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _activeStepId is not null;
        }
    }

    public DeviceCommandResult HandleCommand(string stepId, string command, JsonElement args)
    {
        lock (_gate)
        {
            if (State == DeviceState.Fault)
                return DeviceCommandResult.Rejected("DEVICE_FAULT", "设备处于故障状态，请先清障");
            if (_activeStepId is not null)
                return DeviceCommandResult.Rejected("DEVICE_BUSY", "设备正在执行其他任务");

            DeviceCommandPlan? plan;
            try
            {
                plan = TryPlan(command, args);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return DeviceCommandResult.Rejected("INVALID_ARGS", $"任务参数无效：{ex.Message}");
            }

            if (plan is null)
                return DeviceCommandResult.Rejected("UNKNOWN_COMMAND", $"不支持的命令：{command}");

            var fault = _faultInjector.Evaluate();
            _willFail = fault != InjectedFault.None;
            _failureCode = fault switch
            {
                InjectedFault.Random => "RANDOM_FAULT",
                InjectedFault.Scheduled => "SCHEDULED_FAULT",
                _ => null,
            };
            _activeStepId = stepId;
            _remaining = plan.Duration;
            _pendingTarget = plan.TargetPosition;
            _pendingBatteryCost = plan.BatteryCost;

            State = DeviceState.Busy;
            OnCommandStarted();
            return DeviceCommandResult.Ok;
        }
    }

    public IReadOnlyList<DeviceEvent> Tick(TimeSpan delta)
    {
        lock (_gate)
        {
            var events = new List<DeviceEvent>();
            OnTick(delta, events);

            if (_activeStepId is null)
                return events;

            _remaining -= delta;
            if (_remaining > TimeSpan.Zero)
                return events;

            var stepId = _activeStepId;
            _activeStepId = null;
            ApplyBatteryCost(_pendingBatteryCost);
            if (_pendingTarget is not null)
                CurrentPosition = _pendingTarget;
            OnCommandFinished();

            if (_willFail)
            {
                State = DeviceState.Fault;
                events.Add(new TaskFailedEvent(DeviceId, stepId, _failureCode!, "模拟故障注入"));
            }
            else
            {
                State = DeviceState.Idle;
                events.Add(new TaskCompletedEvent(DeviceId, stepId));
            }

            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            return events;
        }
    }

    public DeviceStatus Snapshot()
    {
        lock (_gate)
            return SnapshotCore();
    }

    public bool ClearFault()
    {
        lock (_gate)
        {
            if (State != DeviceState.Fault)
                return false;

            State = DeviceState.Idle;
            return true;
        }
    }

    /// <summary>解析命令并计算耗时、耗电与目标位置；不支持的命令返回 null。</summary>
    protected abstract DeviceCommandPlan? TryPlan(string command, JsonElement args);

    /// <summary>每步推进的附加逻辑（如充电），默认无操作。</summary>
    protected virtual void OnTick(TimeSpan delta, List<DeviceEvent> events) { }

    /// <summary>任务完成时扣减电量，默认无操作。</summary>
    protected virtual void ApplyBatteryCost(double cost) { }

    /// <summary>任务开始时的附加逻辑（如退出充电），默认无操作。</summary>
    protected virtual void OnCommandStarted() { }

    /// <summary>任务结束（成功或失败）时的附加逻辑，默认无操作。</summary>
    protected virtual void OnCommandFinished() { }

    protected virtual DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition);
}
```

- [ ] **Step 9: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: FaultInjectorTests 4 个 + SimulatedDeviceBaseTests 9 个全部通过。

- [ ] **Step 10: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests WcsDemoSolution.slnx
git commit -m "feat: 添加设备模拟器基础抽象、仿真参数与故障注入"
```

---

### Task 3: 穿梭车模拟器（电量与充电）

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Layout/ChargingStationSpec.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/BatteryModel.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/BatteryModelTests.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs`

**Interfaces:**
- Consumes: `SimulatedDeviceBase`、`DeviceCommandPlan`、`DeviceSpec`、`SimulationParameters`
- Produces:
  - `ChargingStationSpec(int Layer, int Column)`
  - `BatteryModel.Drain(double batteryLevel, double cost)`、`BatteryModel.Charge(double batteryLevel, double ratePerSecond, TimeSpan delta)`
  - `ShuttleSimulator(DeviceSpec spec, IReadOnlyCollection<ChargingStationSpec> chargingStations, SimulationParameters parameters, FaultInjector faultInjector)`，命令 `Fetch`/`Store`/`MoveTo`，参数 `{ "column": int, "layer": int }`
  - 公开属性 `BatteryLevel`、`ChargingState`

- [ ] **Step 1: 写失败测试（电量计算）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/BatteryModelTests.cs`：

```csharp
using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class BatteryModelTests
{
    [Fact]
    public void Drain_SubtractsAndClampsAtZero()
    {
        Assert.Equal(54.0, BatteryModel.Drain(60, 6));
        Assert.Equal(0.0, BatteryModel.Drain(3, 10));
    }

    [Fact]
    public void Charge_AddsRateTimesSeconds()
    {
        Assert.Equal(45.0, BatteryModel.Charge(40, 0.5, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Charge_ClampsAtHundred()
    {
        Assert.Equal(100.0, BatteryModel.Charge(99, 0.5, TimeSpan.FromSeconds(10)));
    }
}
```

- [ ] **Step 2: 写失败测试（穿梭车）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ShuttleSimulatorTests
{
    private static readonly ChargingStationSpec[] Stations = [new(1, 10), new(2, 10)];

    private static ShuttleSimulator CreateShuttle(
        int column = 1,
        int layer = 1,
        double battery = 80)
    {
        return new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: column, Layer: layer, InitialBattery: battery),
            Stations,
            new SimulationParameters(),
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));
    }

    private static JsonElement Args(int column, int layer) =>
        JsonSerializer.SerializeToElement(new { column, layer });

    [Fact]
    public void MoveTo_TravelTimeIsCellsTimesPerCell()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1);
        shuttle.HandleCommand("step-1", "MoveTo", Args(4, 2));

        // 列差 3 + 层差 1 = 4 格 × 1.0s = 4s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(3.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(new Position(1, 4, 2), shuttle.CurrentPosition);
    }

    [Fact]
    public void Fetch_AddsForkTime()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1);
        shuttle.HandleCommand("step-1", "Fetch", Args(2, 1));

        // 1 格 × 1.0s + 叉取 2.0s = 3s
        Assert.Empty(shuttle.Tick(TimeSpan.FromSeconds(2.9)));
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void CompletingTask_DrainsBattery()
    {
        var shuttle = CreateShuttle(battery: 80);
        shuttle.HandleCommand("step-1", "Fetch", Args(3, 1));

        // 2 格移动 2s + 叉取 2s = 4s
        shuttle.Tick(TimeSpan.FromSeconds(4));

        // (2 格 × 0.2) + 叉取 0.5 = 0.9
        Assert.Equal(79.1, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void CustomParameters_AreUsed()
    {
        var shuttle = new ShuttleSimulator(
            new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Column: 1, Layer: 1),
            Stations,
            new SimulationParameters { TravelSecondsPerCell = 0.5, ForkSecondsPerOperation = 0.5 },
            new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0));

        shuttle.HandleCommand("step-1", "MoveTo", Args(3, 1));

        // 2 格 × 0.5s = 1s
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void IdleAtChargingStation_StartsCharging()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 50);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
        Assert.Equal(DeviceState.Charging, shuttle.State);
        Assert.Equal(ChargingState.Charging, shuttle.ChargingState);
        Assert.Equal(50.5, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void Charging_ReachesTarget_StopsAndBecomesIdle()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 89.5);

        var events = shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.FullyCharged, shuttle.ChargingState);
        Assert.Equal(90.0, shuttle.BatteryLevel, 3);
        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
    }

    [Fact]
    public void Charging_EmitsPeriodicStatusReport()
    {
        var shuttle = CreateShuttle(column: 10, layer: 1, battery: 50);

        shuttle.Tick(TimeSpan.FromSeconds(1));
        var events = shuttle.Tick(TimeSpan.FromSeconds(5));

        Assert.Contains(events, e => e is DeviceStatusChangedEvent);
    }

    [Fact]
    public void IdleNotAtStation_DoesNotCharge()
    {
        var shuttle = CreateShuttle(column: 1, layer: 1, battery: 50);

        shuttle.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(50.0, shuttle.BatteryLevel, 3);
    }

    [Fact]
    public void HandleCommand_WithMissingArgs_IsRejectedWithInvalidArgs()
    {
        var shuttle = CreateShuttle();

        var result = shuttle.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { column = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_ARGS", result.ErrorCode);
    }
}
```

- [ ] **Step 3: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 编译失败（`ShuttleSimulator`、`BatteryModel`、`ChargingStationSpec` 不存在）。

- [ ] **Step 4: 实现**

创建 `src/WcsDemo.DeviceSimulator/Layout/ChargingStationSpec.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>充电桩位置：每层一个，各排共用。</summary>
public sealed record ChargingStationSpec(int Layer, int Column);
```

创建 `src/WcsDemo.DeviceSimulator/Devices/BatteryModel.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>电量计算（纯函数）。</summary>
public static class BatteryModel
{
    /// <summary>扣减电量并钳制到 0–100。</summary>
    public static double Drain(double batteryLevel, double cost) =>
        Math.Clamp(batteryLevel - cost, 0, 100);

    /// <summary>按速率充电并钳制到 0–100。</summary>
    public static double Charge(double batteryLevel, double ratePerSecond, TimeSpan delta) =>
        Math.Clamp(batteryLevel + ratePerSecond * delta.TotalSeconds, 0, 100);
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>穿梭车：命令 Fetch/Store/MoveTo，停靠充电桩时自动充电。</summary>
public sealed class ShuttleSimulator : SimulatedDeviceBase
{
    private readonly IReadOnlyCollection<ChargingStationSpec> _chargingStations;
    private TimeSpan _sinceStatusReport;

    public ShuttleSimulator(
        DeviceSpec spec,
        IReadOnlyCollection<ChargingStationSpec> chargingStations,
        SimulationParameters parameters,
        FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
        _chargingStations = chargingStations;
        BatteryLevel = Math.Clamp(spec.InitialBattery, 0, 100);
    }

    public double BatteryLevel { get; private set; }

    public ChargingState ChargingState { get; private set; } = ChargingState.NotCharging;

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        var isMoveOnly = string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase);
        var isFork = string.Equals(command, "Fetch", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(command, "Store", StringComparison.OrdinalIgnoreCase);
        if (!isMoveOnly && !isFork)
            return null;

        var target = new Position(CurrentPosition.Row,
            args.GetProperty("column").GetInt32(),
            args.GetProperty("layer").GetInt32());
        var cells = Math.Abs(target.Column - CurrentPosition.Column)
                    + Math.Abs(target.Layer - CurrentPosition.Layer);

        var seconds = cells * Parameters.TravelSecondsPerCell;
        var drain = cells * Parameters.BatteryDrainPerCell;
        if (isFork)
        {
            seconds += Parameters.ForkSecondsPerOperation;
            drain += Parameters.ForkBatteryDrain;
        }

        return new DeviceCommandPlan(command, TimeSpan.FromSeconds(seconds), drain, target);
    }

    protected override void ApplyBatteryCost(double cost) =>
        BatteryLevel = BatteryModel.Drain(BatteryLevel, cost);

    protected override void OnCommandStarted() =>
        ChargingState = ChargingState.NotCharging;

    protected override void OnTick(TimeSpan delta, List<DeviceEvent> events)
    {
        if (State is DeviceState.Busy or DeviceState.Fault)
            return;

        var atStation = _chargingStations.Any(s =>
            s.Layer == CurrentPosition.Layer && s.Column == CurrentPosition.Column);

        if (!atStation)
        {
            if (ChargingState != ChargingState.NotCharging)
            {
                ChargingState = ChargingState.NotCharging;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            if (State != DeviceState.Idle || ChargingState != ChargingState.FullyCharged)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
            }
            return;
        }

        if (State != DeviceState.Charging)
        {
            State = DeviceState.Charging;
            ChargingState = ChargingState.Charging;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }

        BatteryLevel = BatteryModel.Charge(BatteryLevel, Parameters.ChargeRatePerSecond, delta);
        _sinceStatusReport += delta;

        if (BatteryLevel >= Parameters.TargetChargeLevel)
        {
            BatteryLevel = Parameters.TargetChargeLevel;
            State = DeviceState.Idle;
            ChargingState = ChargingState.FullyCharged;
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
        else if (_sinceStatusReport >= TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds))
        {
            _sinceStatusReport = TimeSpan.Zero;
            events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
        }
    }

    protected override DeviceStatus SnapshotCore() =>
        new(DeviceId, DeviceType, State, CurrentPosition, BatteryLevel, ChargingState);
}
```

- [ ] **Step 5: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 全部通过。

- [ ] **Step 6: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 实现穿梭车仿真与电量充电模型"
```

---

### Task 4: 输送线与提升机模拟器

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/ConveyorAndLiftSimulatorTests.cs`

**Interfaces:**
- Consumes: `SimulatedDeviceBase`、`DeviceSpec`、`SimulationParameters`、`FaultInjector`
- Produces:
  - `ConveyorSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)`，命令 `Transfer`，参数 `{ "from": int, "to": int }`
  - `LiftSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)`，命令 `MoveTo`，参数 `{ "layer": int }`

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/ConveyorAndLiftSimulatorTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ConveyorAndLiftSimulatorTests
{
    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    [Fact]
    public void Conveyor_TransferDurationIsSegmentsTimesPerSegment()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters(), NoFaults());

        conveyor.HandleCommand("step-1", "Transfer",
            JsonSerializer.SerializeToElement(new { from = 1, to = 5 }));

        // 4 段 × 1.5s = 6s
        Assert.Empty(conveyor.Tick(TimeSpan.FromSeconds(5.9)));
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Conveyor_UsesCustomSegmentTime()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters { ConveyorSecondsPerSegment = 0.5 }, NoFaults());

        conveyor.HandleCommand("step-1", "Transfer",
            JsonSerializer.SerializeToElement(new { from = 1, to = 3 }));

        // 2 段 × 0.5s = 1s
        Assert.Contains(conveyor.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Conveyor_UnknownCommand_IsRejected()
    {
        var conveyor = new ConveyorSimulator(
            new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201),
            new SimulationParameters(), NoFaults());

        var result = conveyor.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 2 }));

        Assert.False(result.Accepted);
        Assert.Equal("UNKNOWN_COMMAND", result.ErrorCode);
    }

    [Fact]
    public void Lift_MoveToDurationIsFloorsTimesPerFloor()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters(), NoFaults());

        lift.HandleCommand("step-1", "MoveTo", JsonSerializer.SerializeToElement(new { layer = 3 }));

        // 2 层 × 4s = 8s
        Assert.Empty(lift.Tick(TimeSpan.FromSeconds(7.9)));
        Assert.Contains(lift.Tick(TimeSpan.FromSeconds(0.1)), e => e is TaskCompletedEvent);
        Assert.Equal(3, lift.CurrentPosition.Layer);
    }

    [Fact]
    public void Lift_ReportsPositionLayer()
    {
        var lift = new LiftSimulator(
            new DeviceSpec("LIFT-01", DeviceType.Lift, 5301),
            new SimulationParameters(), NoFaults());

        Assert.Equal(1, lift.Snapshot().Position!.Layer);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 编译失败（`ConveyorSimulator`、`LiftSimulator` 不存在）。

- [ ] **Step 3: 实现**

创建 `src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs`：

```csharp
using System.Text.Json;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>输送线：命令 Transfer，耗时按跨过的段数计算。</summary>
public sealed class ConveyorSimulator : SimulatedDeviceBase
{
    public ConveyorSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "Transfer", StringComparison.OrdinalIgnoreCase))
            return null;

        var from = args.GetProperty("from").GetInt32();
        var to = args.GetProperty("to").GetInt32();
        var segments = Math.Abs(to - from);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(segments * Parameters.ConveyorSecondsPerSegment),
            0,
            null);
    }
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>提升机：命令 MoveTo，耗时按层差计算。</summary>
public sealed class LiftSimulator : SimulatedDeviceBase
{
    public LiftSimulator(DeviceSpec spec, SimulationParameters parameters, FaultInjector faultInjector)
        : base(spec, parameters, faultInjector)
    {
    }

    protected override DeviceCommandPlan? TryPlan(string command, JsonElement args)
    {
        if (!string.Equals(command, "MoveTo", StringComparison.OrdinalIgnoreCase))
            return null;

        var layer = args.GetProperty("layer").GetInt32();
        var floors = Math.Abs(layer - CurrentPosition.Layer);
        var target = new Position(CurrentPosition.Row, CurrentPosition.Column, layer);

        return new DeviceCommandPlan(
            command,
            TimeSpan.FromSeconds(floors * Parameters.LiftSecondsPerLayer),
            0,
            target);
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 全部通过。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 实现输送线与提升机仿真"
```

---

### Task 5: 布局模型、仿真参数、文件布局源与设备注册表

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Layout/SimulatorLayout.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/LayoutJson.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/ILayoutSource.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/FileLayoutSource.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceBinding.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/IDeviceRegistry.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceRegistry.cs`
- Create: `src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceTests.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/DeviceRegistryTests.cs`

**Interfaces:**
- Consumes: `DeviceSpec`、`ChargingStationSpec`、`SimulationParameters`、`ShuttleSimulator`、`ConveyorSimulator`、`LiftSimulator`、`FaultInjector`
- Produces:
  - `SimulatorLayout(int Version, WarehouseSpec Warehouse, IReadOnlyList<DeviceSpec> Devices, IReadOnlyList<ChargingStationSpec> ChargingStations)`，另含 `init` 属性 `SimulationParameters Simulation`（JSON 缺失时默认值）
  - `WarehouseSpec(int Rows, int Columns, int Layers)`
  - `ILayoutSource.LoadAsync(CancellationToken)` 返回 `SimulatorLayout?`（文件不存在为 null）
  - `FileLayoutSource(string filePath)`
  - `DeviceBinding(ISimulatedDevice Device, int Port)`
  - `IDeviceRegistry`：`All`、`Ports`、`Find(deviceId)`、`FindBinding(deviceId)`、`Replace(bindings)`
  - `DeviceFactory.Create(SimulatorLayout layout, FaultInjector faultInjector)` 返回 `IReadOnlyDictionary<string, DeviceBinding>`

- [ ] **Step 1: 写失败测试（布局文件源）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class FileLayoutSourceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wcs-layout-{Guid.NewGuid():N}.json");

    private const string ValidLayout = """
        {
          "version": 3,
          "warehouse": { "rows": 2, "columns": 10, "layers": 5 },
          "devices": [
            { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 1, "column": 1, "layer": 1, "initialBattery": 80 },
            { "deviceId": "SHUTTLE-02", "deviceType": "Shuttle", "port": 5102, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
            { "deviceId": "CONVEYOR-01", "deviceType": "Conveyor", "port": 5201 },
            { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 }
          ],
          "chargingStations": [ { "layer": 1, "column": 10 } ],
          "simulation": {
            "travelSecondsPerCell": 0.8,
            "forkSecondsPerOperation": 1.5,
            "targetChargeLevel": 85,
            "faultInjection": { "randomFailureRate": 0.02 }
          }
        }
        """;

    [Fact]
    public async Task LoadAsync_ValidFile_ReturnsLayout()
    {
        await File.WriteAllTextAsync(_path, ValidLayout);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(3, layout!.Version);
        Assert.Equal(4, layout.Devices.Count);
        Assert.Equal(DeviceType.Shuttle, layout.Devices[0].DeviceType);
        Assert.Equal(80, layout.Devices[0].InitialBattery);
        Assert.Single(layout.ChargingStations);
    }

    [Fact]
    public async Task LoadAsync_SimulationSection_OverridesDefaults()
    {
        await File.WriteAllTextAsync(_path, ValidLayout);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(0.8, layout!.Simulation.TravelSecondsPerCell);
        Assert.Equal(1.5, layout.Simulation.ForkSecondsPerOperation);
        Assert.Equal(85, layout.Simulation.TargetChargeLevel);
        Assert.Equal(0.02, layout.Simulation.FaultInjection.RandomFailureRate);
        // 未配置的字段保持默认值
        Assert.Equal(4.0, layout.Simulation.LiftSecondsPerLayer);
    }

    [Fact]
    public async Task LoadAsync_WithoutSimulationSection_UsesDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": []
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(1.0, layout!.Simulation.TravelSecondsPerCell);
    }

    [Fact]
    public async Task LoadAsync_NullChargingStations_NormalizesToEmpty()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": null
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.NotNull(layout!.ChargingStations);
        Assert.Empty(layout.ChargingStations);
    }

    [Fact]
    public async Task LoadAsync_NullSimulation_NormalizesToDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": [],
              "simulation": null
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(1.0, layout!.Simulation.TravelSecondsPerCell);
        Assert.NotNull(layout.Simulation.FaultInjection);
    }

    [Fact]
    public async Task LoadAsync_NullFaultInjection_NormalizesToDefaults()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 } ],
              "chargingStations": [],
              "simulation": { "faultInjection": null }
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        var layout = await source.LoadAsync();

        Assert.Equal(0.01, layout!.Simulation.FaultInjection.RandomFailureRate);
    }

    [Fact]
    public async Task LoadAsync_NullDeviceEntry_Throws()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ null ],
              "chargingStations": []
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsNull()
    {
        var source = new FileLayoutSource(_path);

        Assert.Null(await source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DuplicateDeviceId_Throws()
    {
        await File.WriteAllTextAsync(_path, ValidLayout.Replace("\"CONVEYOR-01\"", "\"SHUTTLE-01\""));
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DuplicatePort_Throws()
    {
        await File.WriteAllTextAsync(_path, ValidLayout.Replace("\"port\": 5201", "\"port\": 5101"));
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_DuplicateChargingLayer_Throws()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 5, "layers": 2 },
              "devices": [ { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101 } ],
              "chargingStations": [ { "layer": 1, "column": 5 }, { "layer": 1, "column": 4 } ]
            }
            """;
        await File.WriteAllTextAsync(_path, json);
        var source = new FileLayoutSource(_path);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.LoadAsync());
    }

    public void Dispose()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }
}
```

- [ ] **Step 2: 写失败测试（注册表与工厂）**

创建 `tests/WcsDemo.DeviceSimulator.Tests/DeviceRegistryTests.cs`：

```csharp
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class DeviceRegistryTests
{
    private static SimulatorLayout Layout => new(
        Version: 1,
        Warehouse: new WarehouseSpec(2, 10, 5),
        Devices:
        [
            new DeviceSpec("SHUTTLE-01", Contracts.Devices.DeviceType.Shuttle, 5101, Row: 1),
            new DeviceSpec("SHUTTLE-02", Contracts.Devices.DeviceType.Shuttle, 5102, Row: 2),
            new DeviceSpec("LIFT-01", Contracts.Devices.DeviceType.Lift, 5301),
        ],
        ChargingStations: [new ChargingStationSpec(1, 10)])
    {
        Simulation = new SimulationParameters { TravelSecondsPerCell = 0.5 },
    };

    private static FaultInjector NoFaults() =>
        new(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 1.0);

    [Fact]
    public void DeviceFactory_CreatesDevicesAndPortBindings()
    {
        var bindings = DeviceFactory.Create(Layout, NoFaults());

        Assert.Equal(3, bindings.Count);
        Assert.Equal(5102, bindings["SHUTTLE-02"].Port);
        Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
    }

    [Fact]
    public void DeviceFactory_PassesSimulationParameters()
    {
        var bindings = DeviceFactory.Create(Layout, NoFaults());
        var shuttle = (ShuttleSimulator)bindings["SHUTTLE-01"].Device;

        shuttle.HandleCommand("step-1", "MoveTo",
            System.Text.Json.JsonSerializer.SerializeToElement(new { column = 3, layer = 1 }));

        // 2 格 × 0.5s = 1s（布局中的自定义参数生效）
        Assert.Contains(shuttle.Tick(TimeSpan.FromSeconds(1)), e => e is TaskCompletedEvent);
    }

    [Fact]
    public void Registry_Replace_UpdatesLookupsAndPorts()
    {
        var registry = new DeviceRegistry();
        registry.Replace(DeviceFactory.Create(Layout, NoFaults()));

        Assert.Equal(3, registry.All.Count);
        Assert.Equal(new[] { 5101, 5102, 5301 }, registry.Ports);
        Assert.NotNull(registry.Find("SHUTTLE-02"));
        Assert.Equal(5101, registry.FindBinding("SHUTTLE-01")!.Port);
        Assert.Null(registry.Find("UNKNOWN"));
    }
}
```

- [ ] **Step 3: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 编译失败（布局与注册表类型不存在）。

- [ ] **Step 4: 实现布局模型**

创建 `src/WcsDemo.DeviceSimulator/Layout/SimulatorLayout.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>模拟器布局：仓库尺寸、设备清单、充电桩位置与仿真参数。</summary>
public sealed record SimulatorLayout(
    int Version,
    WarehouseSpec Warehouse,
    IReadOnlyList<DeviceSpec> Devices,
    IReadOnlyList<ChargingStationSpec> ChargingStations)
{
    /// <summary>仿真参数；JSON 中缺失时使用默认值。</summary>
    public SimulationParameters Simulation { get; init; } = new();
}

/// <summary>仓库尺寸：排数 × 列数 × 层数。</summary>
public sealed record WarehouseSpec(int Rows, int Columns, int Layers);
```

创建 `src/WcsDemo.DeviceSimulator/Layout/LayoutJson.cs`：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局文件 JSON 配置：camelCase、PascalCase 枚举、允许注释与尾逗号。</summary>
public static class LayoutJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
```

创建 `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局结构校验。</summary>
public static class LayoutValidator
{
    public static void Validate(SimulatorLayout layout)
    {
        if (layout.Version <= 0)
            throw new InvalidDataException("布局版本号必须大于 0");

        var warehouse = layout.Warehouse
            ?? throw new InvalidDataException("缺少仓库尺寸");
        if (warehouse.Rows <= 0 || warehouse.Columns <= 0 || warehouse.Layers <= 0)
            throw new InvalidDataException("仓库排/列/层必须大于 0");

        if (layout.Devices is null || layout.Devices.Count == 0)
            throw new InvalidDataException("布局未包含任何设备");

        var deviceIds = new HashSet<string>(StringComparer.Ordinal);
        var usedPorts = new HashSet<int>();
        foreach (var device in layout.Devices)
        {
            if (device is null)
                throw new InvalidDataException("设备清单包含空条目");
            if (string.IsNullOrWhiteSpace(device.DeviceId))
                throw new InvalidDataException("设备编号不能为空");
            if (!deviceIds.Add(device.DeviceId))
                throw new InvalidDataException($"设备编号重复：{device.DeviceId}");
            if (device.Port is < 1 or > 65535)
                throw new InvalidDataException($"设备 {device.DeviceId} 的端口非法：{device.Port}");
            if (!usedPorts.Add(device.Port))
                throw new InvalidDataException($"端口 {device.Port} 被多台设备占用（要求每台设备独立端口）");
            if (device.DeviceType == DeviceType.Shuttle && (device.InitialBattery is < 0 or > 100))
                throw new InvalidDataException($"穿梭车 {device.DeviceId} 的初始电量必须在 0–100 之间");
        }

        var stationLayers = new HashSet<int>();
        foreach (var station in layout.ChargingStations ?? Array.Empty<ChargingStationSpec>())
        {
            if (station is null)
                throw new InvalidDataException("充电桩清单包含空条目");
            if (station.Layer < 1 || station.Layer > warehouse.Layers)
                throw new InvalidDataException($"充电桩层号越界：{station.Layer}");
            if (station.Column < 1 || station.Column > warehouse.Columns)
                throw new InvalidDataException($"充电桩列号越界：{station.Column}");
            if (!stationLayers.Add(station.Layer))
                throw new InvalidDataException($"每层只能有一个充电桩，重复层：{station.Layer}");
        }

        ValidateParameters(layout.Simulation ?? new SimulationParameters());
    }

    private static void ValidateParameters(SimulationParameters parameters)
    {
        if (parameters.FaultInjection is null)
            throw new InvalidDataException("faultInjection 不能为 null");

        if (parameters.TravelSecondsPerCell <= 0)
            throw new InvalidDataException("TravelSecondsPerCell 必须大于 0");
        if (parameters.ForkSecondsPerOperation < 0)
            throw new InvalidDataException("ForkSecondsPerOperation 不能为负");
        if (parameters.ConveyorSecondsPerSegment <= 0)
            throw new InvalidDataException("ConveyorSecondsPerSegment 必须大于 0");
        if (parameters.LiftSecondsPerLayer <= 0)
            throw new InvalidDataException("LiftSecondsPerLayer 必须大于 0");
        if (parameters.BatteryDrainPerCell < 0 || parameters.ForkBatteryDrain < 0)
            throw new InvalidDataException("耗电参数不能为负");
        if (parameters.ChargeRatePerSecond <= 0)
            throw new InvalidDataException("ChargeRatePerSecond 必须大于 0");
        if (parameters.TargetChargeLevel is < 0 or > 100)
            throw new InvalidDataException("TargetChargeLevel 必须在 0–100 之间");
        if (parameters.StatusReportIntervalSeconds <= 0)
            throw new InvalidDataException("StatusReportIntervalSeconds 必须大于 0");
        if (parameters.FaultInjection.RandomFailureRate is < 0 or > 1)
            throw new InvalidDataException("RandomFailureRate 必须在 0–1 之间");
        if (parameters.FaultInjection.FailOnTaskNumber < 0)
            throw new InvalidDataException("FailOnTaskNumber 不能为负");
    }
}
```

创建 `src/WcsDemo.DeviceSimulator/Layout/ILayoutSource.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局来源抽象；阶段 4 接入 API 时新增 ApiLayoutSource 实现。</summary>
public interface ILayoutSource
{
    /// <summary>读取当前布局（含仿真参数）；来源不存在时返回 null。</summary>
    Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default);
}
```

创建 `src/WcsDemo.DeviceSimulator/Layout/FileLayoutSource.cs`：

```csharp
using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从本地 JSON 文件读取布局与仿真参数。null 视为缺失：充电桩缺省为空列表，仿真参数缺省为默认值。</summary>
public sealed class FileLayoutSource(string filePath) : ILayoutSource
{
    public async Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
            return null;

        await using var stream = File.OpenRead(filePath);
        var layout = await JsonSerializer.DeserializeAsync<SimulatorLayout>(stream, LayoutJson.Options, cancellationToken);
        if (layout is null)
            throw new InvalidDataException("布局文件内容为空");

        layout = layout with
        {
            ChargingStations = layout.ChargingStations ?? Array.Empty<ChargingStationSpec>(),
            Simulation = layout.Simulation ?? new SimulationParameters(),
        };
        if (layout.Simulation.FaultInjection is null)
        {
            layout = layout with
            {
                Simulation = layout.Simulation with { FaultInjection = new FaultInjectionOptions() },
            };
        }

        LayoutValidator.Validate(layout);
        return layout;
    }
}
```

- [ ] **Step 5: 实现注册表与设备工厂**

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceBinding.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>设备实例与其 TCP 端口的绑定。</summary>
public sealed record DeviceBinding(ISimulatedDevice Device, int Port);
```

创建 `src/WcsDemo.DeviceSimulator/Devices/IDeviceRegistry.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>当前生效的设备集合，支持布局热重载时整体替换。</summary>
public interface IDeviceRegistry
{
    IReadOnlyCollection<ISimulatedDevice> All { get; }

    IReadOnlyCollection<int> Ports { get; }

    ISimulatedDevice? Find(string deviceId);

    DeviceBinding? FindBinding(string deviceId);

    void Replace(IReadOnlyDictionary<string, DeviceBinding> bindings);
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceRegistry.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Devices;

/// <inheritdoc />
public sealed class DeviceRegistry : IDeviceRegistry
{
    private readonly object _gate = new();
    private IReadOnlyDictionary<string, DeviceBinding> _bindings =
        new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);

    public IReadOnlyCollection<ISimulatedDevice> All
    {
        get
        {
            lock (_gate)
                return _bindings.Values.Select(b => b.Device).ToArray();
        }
    }

    public IReadOnlyCollection<int> Ports
    {
        get
        {
            lock (_gate)
                return _bindings.Values.Select(b => b.Port).Distinct().OrderBy(p => p).ToArray();
        }
    }

    public ISimulatedDevice? Find(string deviceId)
    {
        lock (_gate)
            return _bindings.TryGetValue(deviceId, out var binding) ? binding.Device : null;
    }

    public DeviceBinding? FindBinding(string deviceId)
    {
        lock (_gate)
            return _bindings.TryGetValue(deviceId, out var binding) ? binding : null;
    }

    public void Replace(IReadOnlyDictionary<string, DeviceBinding> bindings)
    {
        lock (_gate)
            _bindings = new Dictionary<string, DeviceBinding>(bindings, StringComparer.Ordinal);
    }
}
```

创建 `src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例，仿真参数取自布局。</summary>
public static class DeviceFactory
{
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector)
    {
        var parameters = layout.Simulation ?? new SimulationParameters();
        var bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);
        foreach (var spec in layout.Devices)
        {
            ISimulatedDevice device = spec.DeviceType switch
            {
                DeviceType.Shuttle => new ShuttleSimulator(spec, layout.ChargingStations, parameters, faultInjector),
                DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector),
                DeviceType.Lift => new LiftSimulator(spec, parameters, faultInjector),
                _ => throw new InvalidDataException($"不支持的设备类型：{spec.DeviceType}"),
            };
            bindings[device.DeviceId] = new DeviceBinding(device, spec.Port);
        }
        return bindings;
    }
}
```

- [ ] **Step 6: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 全部通过。

- [ ] **Step 7: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 添加布局与仿真参数文件源、设备注册表"
```

---

### Task 6: TCP 服务端与会话

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/Networking/ClientSession.cs`
- Create: `src/WcsDemo.DeviceSimulator/Networking/DeviceTcpServer.cs`
- Test: `tests/WcsDemo.DeviceSimulator.Tests/TcpServerTests.cs`

**Interfaces:**
- Consumes: `LengthPrefixCodec`、`ProtocolJson`、`Envelope`、`TaskRequestPayload` 等契约；`IDeviceRegistry`
- Produces:
  - `DeviceTcpServer(ILogger<DeviceTcpServer> logger, IDeviceRegistry devices, IOptions<SimulatorOptions> options)`
  - `StartAsync(IReadOnlyList<int> ports)`、`StopAsync()`、`SendToPort(int port, Envelope envelope)`、`BroadcastHeartbeat()`、`BoundPorts`
  - `ClientSession`（内部使用）

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/TcpServerTests.cs`：

```csharp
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

    private static async Task<Envelope> ReadUntilAsync(Stream stream, MessageType type, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var envelope = await ReadAsync(stream, deadline - DateTime.UtcNow);
            if (envelope.MessageType == type)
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

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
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

        var status = await ReadUntilAsync(stream, MessageType.StatusReport, TimeSpan.FromSeconds(5));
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

        await stream.WriteAsync(new byte[] { 0, 0, 0, 0 });
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer, cts.Token);
        Assert.Equal(0, read);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 编译失败（`DeviceTcpServer`、`ClientSession` 不存在）。

- [ ] **Step 3: 实现 `ClientSession`**

创建 `src/WcsDemo.DeviceSimulator/Networking/ClientSession.cs`：

```csharp
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;

namespace WcsDemo.DeviceSimulator.Networking;

/// <summary>一条 TCP 连接：异步读循环解析入站消息，写队列发送出站消息。</summary>
public sealed class ClientSession : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly IDeviceRegistry _devices;
    private readonly ILogger _logger;
    private readonly Action<ClientSession> _onClosed;
    private readonly Channel<Envelope> _outbox;

    public ClientSession(
        TcpClient client,
        int port,
        IDeviceRegistry devices,
        ILogger logger,
        Action<ClientSession> onClosed)
    {
        _client = client;
        _stream = client.GetStream();
        Port = port;
        _devices = devices;
        _logger = logger;
        _onClosed = onClosed;
        _outbox = Channel.CreateUnbounded<Envelope>(new UnboundedChannelOptions { SingleReader = true });
    }

    public int Port { get; }

    public string RemoteEndPoint => _client.Client.RemoteEndPoint?.ToString() ?? "unknown";

    public void Enqueue(Envelope envelope) => _outbox.Writer.TryWrite(envelope);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var readTask = ReadLoopAsync(cts.Token);
            var writeTask = WriteLoopAsync(cts.Token);
            await Task.WhenAny(readTask, writeTask);
            cts.Cancel();
            await Task.WhenAll(readTask, writeTask);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException
            or EndOfStreamException or InvalidDataException or JsonException or ObjectDisposedException)
        {
            _logger.LogInformation("会话 {Remote} 结束：{Reason}", RemoteEndPoint, ex.Message);
        }
        finally
        {
            _outbox.Writer.TryComplete();
            _client.Dispose();
            _onClosed(this);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _outbox.Writer.TryComplete();
        _client.Dispose();
        await Task.CompletedTask;
    }

    private async Task WriteLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (var envelope in _outbox.Reader.ReadAllAsync(cancellationToken))
        {
            var frame = LengthPrefixCodec.Encode(envelope);
            await _stream.WriteAsync(frame, cancellationToken);
            _logger.LogInformation(
                "→ {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var envelope = await LengthPrefixCodec.ReadAsync(_stream, cancellationToken);
            if (envelope is null)
                return;

            _logger.LogInformation(
                "← {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);

            HandleIncoming(envelope);
        }
    }

    private void HandleIncoming(Envelope envelope)
    {
        switch (envelope.MessageType)
        {
            case MessageType.TaskRequest:
                HandleTaskRequest(envelope);
                break;
            case MessageType.ClearFault:
                HandleClearFault(envelope);
                break;
            case MessageType.Heartbeat:
                break;
            default:
                _logger.LogWarning("收到不支持的消息类型：{MessageType}", envelope.MessageType);
                break;
        }
    }

    private void HandleTaskRequest(Envelope envelope)
    {
        TaskRequestPayload? request;
        try
        {
            request = envelope.Payload.Deserialize<TaskRequestPayload>(ProtocolJson.Options);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "TaskRequest 载荷无法解析：{DeviceId}", envelope.DeviceId);
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "TaskRequest 载荷无法解析");
            return;
        }

        if (request is null)
        {
            EnqueueFailure(envelope, "INVALID_PAYLOAD", "TaskRequest 载荷无法解析");
            return;
        }

        var device = _devices.Find(envelope.DeviceId);
        if (device is null)
        {
            EnqueueFailure(envelope, "UNKNOWN_DEVICE", $"未知设备：{envelope.DeviceId}");
            return;
        }

        var stepId = envelope.CorrelationId ?? envelope.MessageId;
        var result = device.HandleCommand(stepId, request.Command, request.Args);

        if (result.Accepted)
        {
            Enqueue(Envelope.Create(MessageType.TaskAccepted, device.DeviceId,
                new TaskAcceptedPayload(stepId), stepId));
            // 状态由 Idle 变为 Busy，按设计 5.2 主动上报一次
            Enqueue(Envelope.Create(MessageType.StatusReport, device.DeviceId,
                new StatusReportPayload(device.Snapshot())));
        }
        else
        {
            Enqueue(Envelope.Create(MessageType.TaskFailed, device.DeviceId,
                new TaskFailedPayload(stepId, result.ErrorCode!, result.Message!), stepId));
        }
    }

    private void HandleClearFault(Envelope envelope)
    {
        var device = _devices.Find(envelope.DeviceId);
        if (device is null)
        {
            EnqueueFailure(envelope, "UNKNOWN_DEVICE", $"未知设备：{envelope.DeviceId}");
            return;
        }

        if (device.ClearFault())
            Enqueue(Envelope.Create(MessageType.StatusReport, device.DeviceId,
                new StatusReportPayload(device.Snapshot()), envelope.CorrelationId));
    }

    private void EnqueueFailure(Envelope source, string errorCode, string message)
    {
        var stepId = source.CorrelationId ?? source.MessageId;
        Enqueue(Envelope.Create(MessageType.TaskFailed, source.DeviceId,
            new TaskFailedPayload(stepId, errorCode, message), stepId));
    }
}
```

- [ ] **Step 4: 实现 `DeviceTcpServer`**

创建 `src/WcsDemo.DeviceSimulator/Networking/DeviceTcpServer.cs`：

```csharp
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;

namespace WcsDemo.DeviceSimulator.Networking;

/// <summary>按端口监听设备连接；入站消息按 DeviceId 路由到设备，出站消息按端口广播。</summary>
public sealed class DeviceTcpServer : IAsyncDisposable
{
    private readonly ILogger<DeviceTcpServer> _logger;
    private readonly IDeviceRegistry _devices;
    private readonly SimulatorOptions _options;
    private readonly object _gate = new();
    private readonly List<TcpListener> _listeners = new();
    private readonly List<ClientSession> _sessions = new();
    private readonly List<Task> _acceptTasks = new();
    private CancellationTokenSource? _cts;

    public DeviceTcpServer(
        ILogger<DeviceTcpServer> logger,
        IDeviceRegistry devices,
        IOptions<SimulatorOptions> options)
    {
        _logger = logger;
        _devices = devices;
        _options = options.Value;
    }

    public IReadOnlyList<int> BoundPorts { get; private set; } = Array.Empty<int>();

    public Task StartAsync(IReadOnlyList<int> ports)
    {
        lock (_gate)
        {
            _cts = new CancellationTokenSource();
            var address = IPAddress.Parse(_options.ListenAddress);
            try
            {
                foreach (var port in ports.Distinct())
                {
                    var listener = new TcpListener(address, port);
                    listener.Start();
                    _listeners.Add(listener);
                    var actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                    _acceptTasks.Add(AcceptLoopAsync(listener, actualPort, _cts.Token));
                    _logger.LogInformation("端口 {Port} 开始监听", actualPort);
                }
                BoundPorts = _listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToArray();
            }
            catch
            {
                // 启动失败时清理已绑定的监听器，保证可以重试或回滚
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
                foreach (var listener in _listeners)
                    listener.Stop();
                _listeners.Clear();
                _acceptTasks.Clear();
                BoundPorts = Array.Empty<int>();
                throw;
            }
        }
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        List<Task> acceptTasks;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = null;
            foreach (var listener in _listeners)
                listener.Stop();
            _listeners.Clear();
            acceptTasks = _acceptTasks.ToList();
            _acceptTasks.Clear();
            _sessions.Clear();
            BoundPorts = Array.Empty<int>();
        }
        return Task.WhenAll(acceptTasks);
    }

    /// <summary>向指定端口上的所有会话发送消息。</summary>
    public void SendToPort(int port, Envelope envelope)
    {
        ClientSession[] targets;
        lock (_gate)
            targets = _sessions.Where(s => s.Port == port).ToArray();

        foreach (var session in targets)
            session.Enqueue(envelope);
    }

    /// <summary>向所有会话发送心跳。</summary>
    public void BroadcastHeartbeat()
    {
        ClientSession[] targets;
        lock (_gate)
            targets = _sessions.ToArray();

        var heartbeat = Envelope.Create(MessageType.Heartbeat, "SIMULATOR", new HeartbeatPayload());
        foreach (var session in targets)
            session.Enqueue(heartbeat);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts?.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener, int port, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                _logger.LogWarning(ex, "端口 {Port} 接受连接失败", port);
                continue;
            }

            _logger.LogInformation("端口 {Port} 接受连接：{Remote}", port, client.Client.RemoteEndPoint);
            client.NoDelay = true;

            var session = new ClientSession(client, port, _devices, _logger, RemoveSession);
            lock (_gate)
                _sessions.Add(session);

            _ = session.RunAsync(cancellationToken);
        }
    }

    private void RemoveSession(ClientSession session)
    {
        lock (_gate)
            _sessions.Remove(session);
    }
}
```

- [ ] **Step 5: 运行测试确认通过**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 全部通过（含 6 个 TCP 用例）。

- [ ] **Step 6: 提交**

```bash
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 添加设备 TCP 服务端与会话管理"
```

---

### Task 7: 宿主组装（主循环、心跳、热重载、配置）

**Files:**
- Create: `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`
- Create: `src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Program.cs`
- Create: `src/WcsDemo.DeviceSimulator/appsettings.json`
- Create: `src/WcsDemo.DeviceSimulator/layout.json`

**Interfaces:**
- Consumes: 前面全部类型
- Produces:
  - `AddDeviceSimulator(this IServiceCollection services, IConfiguration configuration)`
  - `SimulatorHostedService : BackgroundService`
  - 默认可运行的配置与演示布局（含仿真参数）

- [ ] **Step 1: 创建配置文件**

将 `src/WcsDemo.DeviceSimulator/appsettings.json` 写为（**只含进程级配置**，仿真参数在布局文件中）：

```json
{
  "Simulator": {
    "TickIntervalMilliseconds": 100,
    "HeartbeatIntervalSeconds": 3,
    "LayoutPollIntervalSeconds": 5,
    "ListenAddress": "127.0.0.1",
    "Layout": {
      "Type": "File",
      "FilePath": "layout.json"
    }
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft": "Warning",
      "Microsoft.Hosting.Lifetime": "Information"
    }
  }
}
```

将 `src/WcsDemo.DeviceSimulator/layout.json` 写为（2 排 × 10 列 × 5 层；端口按类型分段、每台独立；仿真参数随布局热重载）：

```json
{
  "version": 1,
  "warehouse": { "rows": 2, "columns": 10, "layers": 5 },
  "devices": [
    { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 1, "column": 1, "layer": 1, "initialBattery": 80 },
    { "deviceId": "SHUTTLE-02", "deviceType": "Shuttle", "port": 5102, "row": 2, "column": 1, "layer": 1, "initialBattery": 80 },
    { "deviceId": "CONVEYOR-01", "deviceType": "Conveyor", "port": 5201 },
    { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301 }
  ],
  "chargingStations": [
    { "layer": 1, "column": 10 },
    { "layer": 2, "column": 10 },
    { "layer": 3, "column": 10 },
    { "layer": 4, "column": 10 },
    { "layer": 5, "column": 10 }
  ],
  "simulation": {
    "travelSecondsPerCell": 1.0,
    "forkSecondsPerOperation": 2.0,
    "conveyorSecondsPerSegment": 1.5,
    "liftSecondsPerLayer": 4.0,
    "batteryDrainPerCell": 0.2,
    "forkBatteryDrain": 0.5,
    "chargeRatePerSecond": 0.5,
    "targetChargeLevel": 90,
    "statusReportIntervalSeconds": 5,
    "faultInjection": {
      "randomFailureRate": 0.01,
      "failOnTaskNumber": 0
    }
  }
}
```

- [ ] **Step 2: 实现宿主服务**

创建 `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`：

```csharp
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;

namespace WcsDemo.DeviceSimulator;

/// <summary>
/// 模拟器主循环：推进设备仿真、发送周期心跳、轮询布局并热重载（含仿真参数）。
/// </summary>
public sealed class SimulatorHostedService : BackgroundService
{
    private readonly SimulatorOptions _options;
    private readonly ILayoutSource _layoutSource;
    private readonly DeviceRegistry _registry;
    private readonly DeviceTcpServer _server;
    private readonly FaultInjector _faultInjector;
    private readonly ILogger<SimulatorHostedService> _logger;
    private int _layoutVersion;
    private SimulatorLayout? _currentLayout;
    private int[] _currentPorts = Array.Empty<int>();

    public SimulatorHostedService(
        IOptions<SimulatorOptions> options,
        ILayoutSource layoutSource,
        DeviceRegistry registry,
        DeviceTcpServer server,
        FaultInjector faultInjector,
        ILogger<SimulatorHostedService> logger)
    {
        _options = options.Value;
        _layoutSource = layoutSource;
        _registry = registry;
        _server = server;
        _faultInjector = faultInjector;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var layout = await _layoutSource.LoadAsync(stoppingToken)
            ?? throw new InvalidOperationException($"未找到布局文件：{_options.Layout.FilePath}");

        ApplyLayout(layout);
        await _server.StartAsync(_registry.Ports.ToList());
        _logger.LogInformation(
            "模拟器已启动：{DeviceCount} 台设备，监听端口 {Ports}",
            _registry.All.Count, string.Join(", ", _server.BoundPorts));

        var tick = TimeSpan.FromMilliseconds(_options.TickIntervalMilliseconds);
        var heartbeatEvery = TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds);
        var pollEvery = TimeSpan.FromSeconds(_options.LayoutPollIntervalSeconds);
        var sinceHeartbeat = TimeSpan.Zero;
        var sincePoll = TimeSpan.Zero;

        using var timer = new PeriodicTimer(tick);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var device in _registry.All)
            {
                var events = device.Tick(tick);
                if (events.Count > 0)
                    Dispatch(device.DeviceId, events);
            }

            sinceHeartbeat += tick;
            if (sinceHeartbeat >= heartbeatEvery)
            {
                _server.BroadcastHeartbeat();
                sinceHeartbeat = TimeSpan.Zero;
            }

            sincePoll += tick;
            if (sincePoll >= pollEvery)
            {
                sincePoll = TimeSpan.Zero;
                await TryReloadLayoutAsync(stoppingToken);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _server.StopAsync();
    }

    private void Dispatch(string deviceId, IReadOnlyList<DeviceEvent> events)
    {
        var binding = _registry.FindBinding(deviceId);
        if (binding is null)
            return;

        foreach (var deviceEvent in events)
        {
            var envelope = deviceEvent switch
            {
                TaskCompletedEvent completed => Envelope.Create(
                    MessageType.TaskCompleted, deviceId,
                    new TaskCompletedPayload(completed.StepId), completed.StepId),
                TaskFailedEvent failed => Envelope.Create(
                    MessageType.TaskFailed, deviceId,
                    new TaskFailedPayload(failed.StepId, failed.ErrorCode, failed.Message), failed.StepId),
                DeviceStatusChangedEvent status => Envelope.Create(
                    MessageType.StatusReport, deviceId,
                    new StatusReportPayload(status.Status)),
                _ => null,
            };

            if (envelope is not null)
                _server.SendToPort(binding.Port, envelope);
        }
    }

    private async Task TryReloadLayoutAsync(CancellationToken cancellationToken)
    {
        SimulatorLayout? layout;
        try
        {
            layout = await _layoutSource.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            _logger.LogWarning(ex, "读取布局失败，保留当前布局");
            return;
        }

        if (layout is null || layout.Version == _layoutVersion)
            return;

        if (_registry.All.Any(d => d.IsBusy))
        {
            _logger.LogInformation("布局版本 {Version} 待设备空闲后热重载", layout.Version);
            return;
        }

        var previousLayout = _currentLayout;
        var oldPorts = _currentPorts;
        var newPorts = layout.Devices.Select(d => d.Port).Distinct().OrderBy(p => p).ToArray();

        if (oldPorts.SequenceEqual(newPorts))
        {
            ApplyLayout(layout);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
            return;
        }

        _logger.LogInformation("端口集合变化，重启监听器");
        await _server.StopAsync();
        ApplyLayout(layout);

        try
        {
            await _server.StartAsync(newPorts);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            _logger.LogError(ex, "新端口 {Ports} 启动失败，回滚到版本 {Version}",
                string.Join(", ", newPorts), previousLayout?.Version);

            if (previousLayout is null)
                throw;

            ApplyLayout(previousLayout);
            try
            {
                await _server.StartAsync(oldPorts);
            }
            catch (Exception rollbackEx) when (rollbackEx is SocketException or IOException)
            {
                _logger.LogCritical(rollbackEx, "回滚监听端口失败，模拟器当前无可用端口");
            }
        }
    }

    private void ApplyLayout(SimulatorLayout layout)
    {
        _faultInjector.Update(layout.Simulation.FaultInjection);
        _registry.Replace(DeviceFactory.Create(layout, _faultInjector));
        _layoutVersion = layout.Version;
        _currentLayout = layout;
        _currentPorts = _registry.Ports.OrderBy(p => p).ToArray();
    }
}
```

- [ ] **Step 3: 实现 DI 注册与 Program**

创建 `src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`：

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;

namespace WcsDemo.DeviceSimulator;

/// <summary>模拟器服务注册。</summary>
public static class SimulatorServiceCollectionExtensions
{
    public static IServiceCollection AddDeviceSimulator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<SimulatorOptions>(configuration.GetSection(SimulatorOptions.SectionName));

        services.AddSingleton(_ => new FaultInjector());

        services.AddSingleton<ILayoutSource>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SimulatorOptions>>().Value;
            var path = Path.GetFullPath(options.Layout.FilePath, AppContext.BaseDirectory);
            return new FileLayoutSource(path);
        });

        services.AddSingleton<DeviceRegistry>();
        services.AddSingleton<IDeviceRegistry>(sp => sp.GetRequiredService<DeviceRegistry>());
        services.AddSingleton<DeviceTcpServer>();
        services.AddHostedService<SimulatorHostedService>();

        return services;
    }
}
```

将 `src/WcsDemo.DeviceSimulator/Program.cs` 替换为：

```csharp
using Microsoft.Extensions.Hosting;
using WcsDemo.DeviceSimulator;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDeviceSimulator(builder.Configuration);

var host = builder.Build();
await host.RunAsync();
```

- [ ] **Step 4: 编译并运行全部测试**

```bash
dotnet build WcsDemoSolution.slnx
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 0 error；全部测试通过。

- [ ] **Step 5: 手动冒烟（可选但推荐）**

```bash
cd src/WcsDemo.DeviceSimulator
dotnet run
```

Expected: 控制台输出「模拟器已启动：4 台设备，监听端口 5101, 5102, 5201, 5301」，无异常；Ctrl+C 可退出。若这些端口被占用，先关闭占用进程再试。

- [ ] **Step 6: 提交**

```bash
git add src/WcsDemo.DeviceSimulator
git commit -m "feat: 组装模拟器宿主与主循环"
```

---

### Task 8: 端到端验证、文档收尾

**Files:**
- Test: `tests/WcsDemo.DeviceSimulator.Tests/SimulatorEndToEndTests.cs`
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（文档漂移与新增配置说明）
- Modify: `CLAUDE.md`（当前阶段段落）

**Interfaces:**
- Consumes: `AddDeviceSimulator`、`DeviceTcpServer.BoundPorts`、布局中的 `simulation` 节
- Produces: 可重复的端到端验证用例与最新交接文档

- [ ] **Step 1: 写端到端测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/SimulatorEndToEndTests.cs`：

```csharp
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

        Envelope? lastStatus = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using var cts = new CancellationTokenSource(deadline - DateTime.UtcNow);
            var envelope = await LengthPrefixCodec.ReadAsync(stream, cts.Token);
            Assert.NotNull(envelope);
            if (envelope!.MessageType == MessageType.StatusReport)
                lastStatus = envelope;
            if (envelope.MessageType == MessageType.TaskCompleted)
                break;
        }

        var battery = lastStatus!.Payload.GetProperty("status").GetProperty("batteryLevel").GetDouble();
        Assert.True(battery < 80, $"电量应低于初始值，实际 {battery}");
        Assert.True(battery > 70, $"电量不应骤降，实际 {battery}");
    }
}
```

- [ ] **Step 2: 运行端到端测试**

```bash
dotnet test tests/WcsDemo.DeviceSimulator.Tests -v minimal
```

Expected: 全部通过（端到端用例约 1–3 秒完成）。

- [ ] **Step 3: 运行整套解决方案测试**

```bash
dotnet test WcsDemoSolution.slnx -v minimal
```

Expected: 全部项目通过（Contracts 16+、DeviceSimulator 全部）。

- [ ] **Step 4: 手动验证布局与仿真参数热重载**

1. 在 `src/WcsDemo.DeviceSimulator` 运行 `dotnet run`；
2. 编辑 `layout.json`：`version` 改为 `2`、`simulation.travelSecondsPerCell` 改为 `0.2`；
3. 观察 5 秒内控制台出现「布局与仿真参数已热重载，版本 2」；
4. Ctrl+C 退出后将 `version` 恢复为 `1`、`travelSecondsPerCell` 恢复为 `1.0`（避免把演示改动提交）。

Expected: 无需重启进程即可应用新布局与仿真参数。

- [ ] **Step 5: 更新 `docs/progress.md`**

- 阶段总览表：阶段 2 改为 `✅ 完成（2026年11月24日，<提交号>）`，阶段 3 标记为下一步；
- 「当前状态」段落改为阶段 2 交付内容：契约加固、模拟器 4 台设备、TCP 服务、布局+仿真参数文件热重载、测试数量；
- 「待办 / 已延后的技术债」删除已完成项 1–5 与 6（文档漂移，本任务一并修正），保留 7（改为「阶段 5 执行前确认：驱动的关联键统一使用 `CorrelationId`、每台设备独立连接」）；
- 新增「关键裁决记录（阶段 2）」，抄录本计划开头的 10 条裁决；
- 新增待办：「阶段 4：仿真参数改为 API 下发并由设备管理页编辑；新增 `SimulationSettings` 表」；
- 「新会话启动清单」第 4 条改为当前阶段计划文件。

- [ ] **Step 6: 修正设计文档漂移并补充仿真参数配置**

- 5.1 示例中 `"timestamp": "2026-11-23T10:00:00Z"` 改为 `"2026-11-23T10:00:00+00:00"`（与 `DateTimeOffset` 序列化一致）；
- 5.3 端口规划表改为按类型分段、每台设备独立端口：穿梭车 5101+、输送线 5201+、提升机 5301+，并注明「一台设备一个连接，与真实设备一机一端口一致」；
- 5.6「配置来源」改为：「启动时拉取布局与仿真参数（`simulation` 节）；之后每 5 秒轮询版本号，发布新布局后自动热重载；阶段 2 由本地 JSON 文件提供（`FileLayoutSource`），阶段 4 改为 API 拉取，接口 `ILayoutSource` 不变」；
- 5.7 契约结构改为实际文件：`Devices/Enums.cs`（含 `DeviceType`/`DeviceState`/`ChargingState`）、`Devices/DeviceStatus.cs`、`Devices/Position.cs`，并补充 `Protocol/ProtocolJson.cs`；
- 6.3 数据模型表新增一行：`SimulationSettings` | 耗时（每格/叉取/每段/每层）、耗电（每格/叉取）、充电速率、目标电量、上报间隔、故障注入（全局默认，可随布局版本发布）；
- 8.4 设备管理页新增：「『仿真参数』配置弹窗：分组展示移动耗时、耗电、充电、故障注入，保存后发布新布局版本，模拟器热重载」。

- [ ] **Step 7: 更新 `CLAUDE.md` 当前阶段段落**

将「当前阶段（2026年11月23日）」改为：

```markdown
## 当前阶段（2026年11月24日）

阶段 1（解决方案骨架 + 协议契约）与阶段 2（设备模拟器）已完成并推送 `main`。
下一步：生成阶段 3（Domain + Infrastructure + 数据库迁移）实施计划。
```

- [ ] **Step 8: 提交**

```bash
git add tests/WcsDemo.DeviceSimulator.Tests WcsDemoSolution/docs CLAUDE.md
git commit -m "test: 添加模拟器端到端用例并更新阶段 2 交接文档"
```

---

## 自检记录

**规格覆盖（设计文档第 5 节 + 本次补充）**

- 5.1 帧格式：阶段 1 已实现，Task 1 加固校验
- 5.2 消息类型与心跳：Task 6（会话收发）、Task 7（心跳广播）、裁决 4/5
- 5.3 端口规划：Task 5（布局端口与唯一校验）、Task 7（按端口监听）、裁决 10
- 5.4 设备任务模型：Task 3（穿梭车）、Task 4（输送线/提升机）、默认耗时与裁决 7
- 5.5 电量与充电：Task 3、裁决 8（充电策略的调度决策属于阶段 5，模拟器只实现目标电量停止充电）
- 5.6 模拟器特性：Task 2/3（故障注入）、Task 7（热重载与控制台日志）、断线模拟由进程重启天然满足
- **仿真参数前端可配置（本次新增需求）**：`SimulationParameters` 独立于进程配置，随布局版本下发与热重载（Task 2/5/7）；设计文档 6.3/8.4 补充 `SimulationSettings` 表与设备页配置弹窗（Task 8）
- 5.7 契约结构：阶段 1 已实现，Task 8 修正设计文档漂移

**类型一致性**

- `SimulationParameters` 在 Task 2 定义，Task 3/4/5 使用同一属性名；`DeviceFactory` 从 `layout.Simulation` 取参数传给设备
- `DeviceCommandPlan` 在 Task 2 定义，Task 3/4 使用同一签名 `(Command, Duration, BatteryCost, TargetPosition)`
- `DeviceEvent` 三个派生类型在 Task 2 定义，Task 7 `Dispatch` 按同一模式匹配
- `ChargingStationSpec` 在 Task 3 定义，Task 5 的 `SimulatorLayout` 与 `DeviceFactory` 使用相同类型
- `ISimulatedDevice` 的 `Tick` 返回 `IReadOnlyList<DeviceEvent>`，Task 7 主循环按此消费
- `DeviceTcpServer` 的 `SendToPort`/`BroadcastHeartbeat`/`BoundPorts` 在 Task 6 定义，Task 7/8 按此调用
- `FaultInjector.Update` 在 Task 2 定义，Task 7 `ApplyLayout` 在每次热重载时调用

**风险提示**

- Task 7 冒烟需本地 5101/5102/5201/5301 空闲；测试统一使用随机端口，不受影响
- 端到端测试通过 `GetFreePort` 取临时端口，存在极小竞态，若偶发失败重跑即可
