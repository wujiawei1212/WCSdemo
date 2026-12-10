# 设备模拟器状态持久化（Docker 重启保态）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让 `WcsDemo.DeviceSimulator` 将全部模拟设备的运行态（位置、电量、载货、充电、故障、轿厢绑定、输送线状态）通过原子 JSON 快照文件持久化到 Docker 命名卷，确保容器重启或整栈重启后设备状态与位置无损恢复，同时在布局换版或清卷重置时安全回到新布局默认值。

**Architecture:** 遵循项目模块隔离原则（`WcsDemo.DeviceSimulator` 仅依赖 `WcsDemo.Contracts`，作为独立 PLC 硬件替身不直连 MySQL）。在模拟器侧新增 `Persistence` 命名空间，通过「布局结构指纹校验 + 两阶段设备安全恢复（先提升机/输送线，后穿梭车及轿厢绑定） + 离散状态变化即时落盘 + 连续电量节流落盘 + 优雅停机静默终刷 + 原子文件替换」实现本地持久化，并在 Docker 中挂载独立命名卷 `simulator_state:/app/state`（匹配 `USER ${APP_UID}` 权限）。WCS 侧无需修改：重连时 `DeviceTcpServer` 立即推送恢复后的 `StatusReport`，`WcsEngine` 自动同步 `_stateStore`、`SpaceReservationManager`、MySQL `DeviceStateSnapshots` 与前端大屏。

**Tech Stack:** .NET 10 / C#、`System.Text.Json`、`SHA256`、`Microsoft.Extensions.Hosting`、Docker / Docker Compose、xUnit。

**Spec:** 本需求为既有系统架构内的增强改造，严格遵守主设计文档 `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 中的依赖方向与设备状态机约束，无新增外部 NuGet 依赖与数据库迁移。

---

## 评估摘要与关键设计决策

### 1. 现状根因分析

1. **模拟器纯内存运行**：`SimulatorHostedService.ApplyLayout` 每次启动均调用 `DeviceFactory.Create` 按布局初始坐标与初始电量新建全部设备实例，无任何状态读写逻辑。
2. **Docker 容器无状态**：`docker-compose.yml` 仅对 `mysql`（`mysql_data`）与 `api`（`api_logs`）挂载命名卷，`simulator` 容器未挂载持久化卷；一旦容器重启，内存态全部归零，重连后 `DeviceTcpServer` 立刻将初始 `StatusReport` 推送给 WCS，覆盖 WCS 内存态与 MySQL `DeviceStateSnapshots`。
3. **同版本仅改仿真参数也会丢位置**：`SimulatorHostedService.TryReloadLayoutAsync` 在 `!versionChanged && simulationChanged` 时直接调用 `DeviceFactory.Create` 重建设备，未继承内存中的当前设备位置与电量。

### 2. 方案选型对比

| 维度 | 方案 A：模拟器本地原子 JSON 快照 + Docker 命名卷（采用） | 方案 B：启动时从 WebApi/MySQL `DeviceStateSnapshots` 回填 |
| :--- | :--- | :--- |
| **架构边界** | 完美符合「模拟器 = 独立掉电保持 PLC 替身」，仅依赖 `Contracts` | 反转依赖（设备反向依赖 WCS 数据库快照），破坏模块边界 |
| **状态完整度** | 完整覆盖内部态（含 `ChargingSuppressedAtStation`、`Lift.HasCargo` 与轿厢绑定） | `DeviceStateSnapshots` 每 5s 异步刷盘且缺少部分模拟内部标志 |
| **部署与模式** | 零新 API、零 DB 迁移；同时兼容 `Api` 与 `File` 两种布局模式 | 仅支持 `Api` 模式，需新增 API 与鉴权 |
| **运维体验** | `restart` / `down && up` 自动保态；`down -v` 与 `mysql_data` 同步清空重置 | 需额外维护数据库快照与模拟器清库同步逻辑 |

### 3. 核心边界条件与安全不变量

1. **`Busy` 态规范化**：重启时所有 TCP 会话已断开，WCS 已将在途步骤判 `DEVICE_OFFLINE`；落盘与恢复时均将 `DeviceState.Busy` 规范化为 `DeviceState.Idle` 且不恢复半截进行中命令，防止设备重启后因无 `_activeStepId` 而永久卡死在 `Busy`。
2. **`Fault` 态保留**：故障属于物理异常状态，重启后保持 `Fault`，等待人工 `ClearFault` 或 `ResetDevice`。
3. **布局版本与结构指纹双校验**：
   - `SchemaVersion != 1`、`LayoutVersion != layout.Version` 或 `LayoutFingerprint != currentFingerprint` 时**拒绝恢复**并回退为布局默认初始化（记录警告日志）。
   - `LayoutFingerprint` 基于「仓库尺寸 + 排序后网格单元类型与四向联通 + 排序后设备清单（ID/类型/端口/初始坐标）」计算 SHA-256，**不包含 `Simulation` 仿真参数**。
   - **布局换版（`versionChanged == true`）**：视为新布局空仓重置，不恢复旧版状态，且仅在端口切换成功后覆写快照文件；端口冲突回滚时同时恢复热重载前的内存设备状态，不污染磁盘快照。
   - **仅修改仿真参数（`!versionChanged && simulationChanged`）**：重建带新参数的设备前先捕获当前内存设备状态并无损迁入新实例，既满足新参数生效（及 `Assert.NotSame` 既有测试），又避免设备瞬移回默认点。
4. **两阶段安全恢复与一致性防线**：
   - **Pass 1**：先恢复所有 `LiftSimulator`（平面 `(Row, Column)` 固定取布局，仅恢复合法 `Layer ∈ [1..Layers]` 与 `State`/`HasCargo`）与 `ConveyorSimulator`（坐标固定取布局，仅恢复 `Idle/Fault` 与 `IsLoaded`）。
   - **Pass 2**：再恢复 `ShuttleSimulator`：
     - 电量过滤 `NaN`/`Infinity` 并钳位至 `[0, 100]`；
     - `InHoist == true` 时校验目标提升机存在、未 `HasCargo`、未被其他穿梭车绑定，通过后强制对齐坐标至提升机当前坐标并在 `SimulationWorld` 执行 `Bind`，失败则降级解除轿厢绑定并安全落至非 `HoistAccess` 邻格或 `InitialPosition`；
     - `!InHoist` 时校验坐标在网格内且不得落在 `HoistAccess` 格（否则退至安全非井道邻格或 `InitialPosition`）；
     - 仅当 `!InHoist && State != Fault && IsAtChargingStation()` 时允许保留 `Charging` / `FullyCharged` / `ChargingSuppressedAtStation`，否则归位为 `Idle` + `NotCharging` + `false`。
5. **写入策略与并发安全**：
   - 原子写入：`state.json.tmp` → `Flush(flushToDisk: true)` → `File.Move(..., overwrite: true)`。
   - 触发时机：离散状态变化（位置、状态、载货、轿厢、充电状态、抑制标志、输送线载货等）在当拍（≤100ms）即时落盘；纯电量连续变化（充电/待机耗电）按 `SaveIntervalSeconds`（默认 2s）节流落盘；状态无变化时零写盘；`StopAsync` 在停完 Tick 循环与全部 TCP 会话后强制执行一次无竞争终刷。
6. **测试隔离默认关闭、Docker 默认开启**：
   - C# `StatePersistenceOptions.Enabled` 与 `appsettings.json` 默认 `false`，避免既有端到端测试（通过 `Host.CreateDefaultBuilder()` 加载 `appsettings.json`）共享同一相对路径文件而互相污染。
   - `simulator.Dockerfile` 与 `docker-compose.yml` 显式开启 `Simulator__StatePersistence__Enabled=true` 并指定 `/app/state/simulator-state.json`，挂载命名卷 `simulator_state:/app/state`。

---

## Global Constraints

- **依赖方向**：`WcsDemo.DeviceSimulator` 仅引用 `WcsDemo.Contracts`，禁止引入数据库、EF Core、WMS、WCS 或第三方新 NuGet 包。
- **兼容性**：保留 `DeviceFactory.Create(layout, faultInjector)`、`DeviceTcpServer`、`ClientSession` 与 `SimulatorHostedService` 的向后兼容签名，确保既有 151 个模拟器测试零破坏。
- **中文规范**：代码注释、日志消息、文档统一使用中文；快照 `SavedAt` 使用中国北京时间固定偏移（`+08:00`）。
- **Windows / PowerShell 5.1 构建测试规范**：沙箱构建附带 `-p:UseSharedCompilation=false -m:1`；串联命令用 `;` 而非 `&&`；`dotnet test` 在 `BypassSandbox: true` 下运行。
- **Docker 非 root 权限**：`simulator.Dockerfile` 使用 `USER ${APP_UID}`，必须在切换用户前 `mkdir -p /app/state && chown -R ${APP_UID}:${APP_UID} /app/state`。

---

## File Structure

| 操作 | 文件路径 | 职责 |
| :--- | :--- | :--- |
| **Create** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/SimulatorStateSnapshot.cs` | 快照 DTO（`SimulatorStateSnapshot`、`DeviceRuntimeSnapshot`）与结构指纹计算器 `LayoutFingerprintCalculator` |
| **Create** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/ISimulatorStateStore.cs` | 状态存储抽象 `ISimulatorStateStore` 与空实现 `NullSimulatorStateStore` |
| **Create** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/JsonFileSimulatorStateStore.cs` | 原子 JSON 文件持久化实现（临时文件刷盘替换 + 坏文件降级告警） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs` | 新增 `CaptureRuntimeState()` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs` | 实现基类状态采集、`Busy -> Idle` 规范化与受保护基类恢复方法 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs` | 采集与恢复 `Layer`、`State`、`HasCargo`（锁定平面坐标） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs` | 采集与恢复 `State`、`IsLoaded`（锁定布局坐标） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs` | 采集与恢复坐标、电量、载货、充电态、抑制标志及轿厢绑定一致性校验 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs` | 支持可选 `restoredDevices` 两阶段安全恢复（先梯/线，后车） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorOptions.cs` | 新增 `StatePersistenceOptions` 配置节 |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/appsettings.json` | 补充 `Simulator:StatePersistence` 默认配置（`Enabled: false`） |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs` | 注册 `ISimulatorStateStore` 与路径解析 `ResolveStateFilePath` |
| **Modify** | `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs` | 集成启动恢复、离散即存、节流落盘、仅参数热重载保态、切版覆写、回滚保态与停机终刷 |
| **Modify** | `WcsDemoSolution/docker/simulator.Dockerfile` | 创建 `/app/state` 并赋权 `${APP_UID}`，配置持久化环境变量 |
| **Modify** | `docker-compose.yml` | 声明 `simulator_state` 卷、挂载 `/app/state` 并显式启用持久化 |
| **Modify** | `.gitignore` | 忽略本地调试目录 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/state/` |
| **Modify** | `README.md` | 补充 Docker 重启保态与 `docker compose down -v` 重置说明 |
| **Create** | `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulatorStateStoreTests.cs` | 指纹与原子文件读写单测 |
| **Create** | `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceStateRestorationTests.cs` | 三类设备恢复与全部异常边界单测 |
| **Create** | `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/StatePersistenceEndToEndTests.cs` | 完整 Host 重启保态、仅参数热重载保态与切版重置端到端测试 |
| **Modify** | `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs` | 补充 `simulator_state` 卷与 `simulator.Dockerfile` 权限/环境变量契约校验 |

---

### Task 1: 快照契约、布局结构指纹与原子 JSON 文件存储

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/SimulatorStateSnapshot.cs`
- Create: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/ISimulatorStateStore.cs`
- Create: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/JsonFileSimulatorStateStore.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulatorStateStoreTests.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts.Devices` (`DeviceType`, `DeviceState`, `Position`, `ChargingState`), `WcsDemo.DeviceSimulator.Layout` (`SimulatorLayout`, `LayoutValidator`, `LayoutJson`, `GridMap`)
- Produces:
  - `WcsDemo.DeviceSimulator.Persistence.SimulatorStateSnapshot`（`const int CurrentSchemaVersion = 1`）
  - `WcsDemo.DeviceSimulator.Persistence.DeviceRuntimeSnapshot`
  - `WcsDemo.DeviceSimulator.Persistence.LayoutFingerprintCalculator.Compute(SimulatorLayout layout) : string`
  - `WcsDemo.DeviceSimulator.Persistence.ISimulatorStateStore`（`bool IsEnabled`, `SimulatorStateSnapshot? Load()`, `void Save(SimulatorStateSnapshot snapshot)`）
  - `WcsDemo.DeviceSimulator.Persistence.NullSimulatorStateStore`（`public static readonly NullSimulatorStateStore Instance`）
  - `WcsDemo.DeviceSimulator.Persistence.JsonFileSimulatorStateStore(string filePath, ILogger<JsonFileSimulatorStateStore> logger)`

- [ ] **Step 1: 编写失败测试 `SimulatorStateStoreTests.cs`**

创建 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulatorStateStoreTests.cs`：

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class SimulatorStateStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"wcs-state-store-{Guid.NewGuid():N}");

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
    public void LayoutFingerprint_IgnoresSimulationParametersAndDetectsTopologyChanges()
    {
        var baseLayout = CreateLayout(travelSeconds: 1.0, standbyDrain: 1.0, shuttleColumn: 1);
        var differentSim = CreateLayout(travelSeconds: 0.25, standbyDrain: 5.0, shuttleColumn: 1);
        var differentDevicePos = CreateLayout(travelSeconds: 1.0, standbyDrain: 1.0, shuttleColumn: 2);

        var fpBase = LayoutFingerprintCalculator.Compute(baseLayout);
        var fpSim = LayoutFingerprintCalculator.Compute(differentSim);
        var fpPos = LayoutFingerprintCalculator.Compute(differentDevicePos);

        Assert.False(string.IsNullOrWhiteSpace(fpBase));
        Assert.Equal(64, fpBase.Length);
        Assert.Equal(fpBase, fpSim);
        Assert.NotEqual(fpBase, fpPos);
    }

    [Fact]
    public void JsonFileStore_RoundTripsSnapshotAtomicallyAndCreatesDirectory()
    {
        var statePath = Path.Combine(_tempDir, "nested", "simulator-state.json");
        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);

        Assert.True(store.IsEnabled);
        Assert.Null(store.Load());

        var expected = new SimulatorStateSnapshot(
            SchemaVersion: SimulatorStateSnapshot.CurrentSchemaVersion,
            LayoutVersion: 3,
            LayoutFingerprint: "abcdef0123456789",
            SavedAt: new DateTimeOffset(2026, 12, 10, 16, 30, 0, TimeSpan.FromHours(8)),
            Devices:
            [
                new DeviceRuntimeSnapshot(
                    DeviceId: "SHUTTLE-01",
                    DeviceType: DeviceType.Shuttle,
                    State: DeviceState.Charging,
                    Position: new Position(1, 4, 2),
                    BatteryLevel: 63.5,
                    ChargingState: ChargingState.Charging,
                    IsLoaded: true,
                    InHoist: false,
                    HoistId: null,
                    ChargingSuppressedAtStation: false,
                    HasCargo: false),
                new DeviceRuntimeSnapshot(
                    DeviceId: "LIFT-01",
                    DeviceType: DeviceType.Lift,
                    State: DeviceState.Idle,
                    Position: new Position(1, 2, 2),
                    HasCargo: true),
                new DeviceRuntimeSnapshot(
                    DeviceId: "CONVEYOR-01",
                    DeviceType: DeviceType.Conveyor,
                    State: DeviceState.Fault,
                    Position: new Position(1, 1, 1),
                    IsLoaded: true),
            ]);

        store.Save(expected);

        Assert.True(File.Exists(statePath));
        Assert.False(File.Exists(statePath + ".tmp"));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(expected.SchemaVersion, loaded!.SchemaVersion);
        Assert.Equal(expected.LayoutVersion, loaded.LayoutVersion);
        Assert.Equal(expected.LayoutFingerprint, loaded.LayoutFingerprint);
        Assert.Equal(expected.SavedAt, loaded.SavedAt);
        Assert.Equal(expected.Devices, loaded.Devices);
    }

    [Fact]
    public void JsonFileStore_ReturnsNullWhenFileIsCorrupted()
    {
        Directory.CreateDirectory(_tempDir);
        var statePath = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(statePath, "{ broken json");

        var store = new JsonFileSimulatorStateStore(statePath, NullLogger<JsonFileSimulatorStateStore>.Instance);

        Assert.Null(store.Load());
    }

    [Fact]
    public void NullStore_IsDisabledAndNoOp()
    {
        var store = NullSimulatorStateStore.Instance;

        Assert.False(store.IsEnabled);
        Assert.Null(store.Load());
        store.Save(new SimulatorStateSnapshot(1, 1, "fp", DateTimeOffset.UtcNow, []));
    }

    private static SimulatorLayout CreateLayout(double travelSeconds, double standbyDrain, int shuttleColumn) =>
        new SimulatorLayout(
            Version: 1,
            Warehouse: new WarehouseSpec(Rows: 1, Columns: 6, Layers: 2),
            Devices:
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: shuttleColumn, Layer: 1, InitialBattery: 80),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 6, Layer: 1),
            ],
            ChargingStations:
            [
                new ChargingStationSpec(Layer: 1, Column: 5, Row: 1),
                new ChargingStationSpec(Layer: 2, Column: 5, Row: 1),
            ])
        {
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = travelSeconds,
                StandbyBatteryDrainPerMinute = standbyDrain,
            },
        };
}
```

- [ ] **Step 2: 运行测试确认编译/测试失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~SimulatorStateStoreTests"
```
Expected: 编译失败，提示找不到 `WcsDemo.DeviceSimulator.Persistence` 命名空间及相关类型。

- [ ] **Step 3: 实现 `SimulatorStateSnapshot.cs`、`ISimulatorStateStore.cs` 与 `JsonFileSimulatorStateStore.cs`**

创建 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/SimulatorStateSnapshot.cs`：

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;

namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>模拟器完整持久化快照（JSON Schema v1）。</summary>
public sealed record SimulatorStateSnapshot(
    int SchemaVersion,
    int LayoutVersion,
    string LayoutFingerprint,
    DateTimeOffset SavedAt,
    IReadOnlyList<DeviceRuntimeSnapshot> Devices)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>单台设备的可持久化运行态快照。</summary>
public sealed record DeviceRuntimeSnapshot(
    string DeviceId,
    DeviceType DeviceType,
    DeviceState State,
    Position Position,
    double? BatteryLevel = null,
    ChargingState ChargingState = ChargingState.NotCharging,
    bool IsLoaded = false,
    bool InHoist = false,
    string? HoistId = null,
    bool ChargingSuppressedAtStation = false,
    bool HasCargo = false);

/// <summary>
/// 计算布局拓扑结构指纹（SHA-256）：纳入仓库尺寸、网格单元与设备初始拓扑，
/// 排除 Simulation 仿真参数，确保仅调整速度/耗电参数不会令持久化快照失效。
/// </summary>
public static class LayoutFingerprintCalculator
{
    public static string Compute(SimulatorLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var normalized = layout.GridMap is not null
            ? layout
            : LayoutValidator.NormalizeAndValidate(layout);

        var sb = new StringBuilder(1024);
        sb.Append("W:")
            .Append(normalized.Warehouse.Rows.ToString(CultureInfo.InvariantCulture)).Append('x')
            .Append(normalized.Warehouse.Columns.ToString(CultureInfo.InvariantCulture)).Append('x')
            .Append(normalized.Warehouse.Layers.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var cell in normalized.GridMap!.EnumerateCells()
            .OrderBy(c => c.Position.Layer)
            .ThenBy(c => c.Position.Row)
            .ThenBy(c => c.Position.Column))
        {
            sb.Append("C:")
                .Append(cell.Position.Layer.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(cell.Position.Row.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(cell.Position.Column.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append((int)cell.Type).Append(',')
                .Append((int)cell.Connections).Append('\n');
        }

        foreach (var device in normalized.Devices
            .OrderBy(d => d.DeviceId, StringComparer.Ordinal))
        {
            sb.Append("D:")
                .Append(device.DeviceId).Append(',')
                .Append((int)device.DeviceType).Append(',')
                .Append(device.Port.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Layer.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Row.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(device.Column.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }
}
```

创建 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/ISimulatorStateStore.cs`：

```csharp
namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>模拟器运行态快照存储抽象。</summary>
public interface ISimulatorStateStore
{
    /// <summary>是否启用持久化。</summary>
    bool IsEnabled { get; }

    /// <summary>加载最近一次持久化的快照；不存在、未启用或损坏时返回 null。</summary>
    SimulatorStateSnapshot? Load();

    /// <summary>原子保存最新快照。</summary>
    void Save(SimulatorStateSnapshot snapshot);
}

/// <summary>未启用持久化时的空实现。</summary>
public sealed class NullSimulatorStateStore : ISimulatorStateStore
{
    public static readonly NullSimulatorStateStore Instance = new();

    private NullSimulatorStateStore()
    {
    }

    public bool IsEnabled => false;

    public SimulatorStateSnapshot? Load() => null;

    public void Save(SimulatorStateSnapshot snapshot)
    {
    }
}
```

创建 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence/JsonFileSimulatorStateStore.cs`：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace WcsDemo.DeviceSimulator.Persistence;

/// <summary>基于本地 JSON 文件的原子快照存储：先写 .tmp 并刷盘，再原子替换目标文件。</summary>
public sealed class JsonFileSimulatorStateStore : ISimulatorStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();
    private readonly string _filePath;
    private readonly ILogger<JsonFileSimulatorStateStore> _logger;
    private readonly object _ioGate = new();

    public JsonFileSimulatorStateStore(string filePath, ILogger<JsonFileSimulatorStateStore> logger)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("持久化状态文件路径不能为空", nameof(filePath));

        _filePath = Path.GetFullPath(filePath);
        _logger = logger;
    }

    public bool IsEnabled => true;

    public SimulatorStateSnapshot? Load()
    {
        lock (_ioGate)
        {
            if (!File.Exists(_filePath))
                return null;

            try
            {
                using var stream = File.OpenRead(_filePath);
                var snapshot = JsonSerializer.Deserialize<SimulatorStateSnapshot>(stream, SerializerOptions);
                if (snapshot is null)
                {
                    _logger.LogWarning("设备状态快照文件 {Path} 内容为空，将使用布局默认状态", _filePath);
                    return null;
                }

                return snapshot;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(ex, "读取设备状态快照文件 {Path} 失败，将回退为布局默认状态", _filePath);
                return null;
            }
        }
    }

    public void Save(SimulatorStateSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_ioGate)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var tempPath = _filePath + ".tmp";
            using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, snapshot, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
        return options;
    }
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~SimulatorStateStoreTests"
```
Expected: 4/4 通过，0 失败。

- [ ] **Step 5: 提交 Task 1**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/Persistence WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulatorStateStoreTests.cs
git commit -m "feat(simulator): add state snapshot contracts, layout fingerprint, and atomic JSON store"
```

---

### Task 2: 三类设备运行态采集与两阶段安全恢复

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs:1-28`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs:160-243`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs:1-91`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs:75-137`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs:325-408`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs:1-32`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceStateRestorationTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `DeviceRuntimeSnapshot`
- Produces:
  - `ISimulatedDevice.CaptureRuntimeState() : DeviceRuntimeSnapshot`
  - `DeviceFactory.Create(SimulatorLayout layout, FaultInjector faultInjector, IReadOnlyList<DeviceRuntimeSnapshot>? restoredDevices = null, ILogger? logger = null) : IReadOnlyDictionary<string, DeviceBinding>`

- [ ] **Step 1: 编写失败测试 `DeviceStateRestorationTests.cs`**

创建 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceStateRestorationTests.cs`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class DeviceStateRestorationTests
{
    [Fact]
    public void CreateWithRestoredDevices_RestoresShuttleLiftConveyorAndHoistBinding()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "LIFT-01",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Busy, // Busy 重启后必须规范化为 Idle
                Position: new Position(99, 99, 2), // Row/Col 锁定布局坐标，仅恢复 Layer=2
                HasCargo: false),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Busy,
                Position: new Position(1, 1, 1), // 在轿厢内时应强制对齐提升机坐标 (1,4,2)
                BatteryLevel: 54.25,
                ChargingState: ChargingState.Charging,
                IsLoaded: true,
                InHoist: true,
                HoistId: "LIFT-01",
                ChargingSuppressedAtStation: true),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Charging,
                Position: new Position(1, 3, 1), // 位于 1 层充电桩
                BatteryLevel: 42.0,
                ChargingState: ChargingState.Charging,
                IsLoaded: false,
                InHoist: false,
                HoistId: null,
                ChargingSuppressedAtStation: false),
            new DeviceRuntimeSnapshot(
                DeviceId: "CONVEYOR-01",
                DeviceType: DeviceType.Conveyor,
                State: DeviceState.Fault,
                Position: new Position(99, 99, 2), // 锁定布局坐标 (1,1,1)
                IsLoaded: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);

        var lift = Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
        var shuttle1 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        var shuttle2 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);
        var conveyor = Assert.IsType<ConveyorSimulator>(bindings["CONVEYOR-01"].Device);

        // 1. 提升机：层位恢复为 2，平面坐标保持布局 (1,4)，Busy -> Idle
        Assert.Equal(DeviceState.Idle, lift.State);
        Assert.Equal(new Position(1, 4, 2), lift.CurrentPosition);
        Assert.False(lift.HasCargo);

        // 2. 轿厢内穿梭车：对齐提升机坐标、保持载货与电量、SimulationWorld 绑定生效
        Assert.Equal(DeviceState.Idle, shuttle1.State);
        Assert.Equal(new Position(1, 4, 2), shuttle1.CurrentPosition);
        Assert.Equal(54.25, shuttle1.BatteryLevel);
        Assert.True(shuttle1.IsLoaded);
        Assert.True(shuttle1.InHoist);
        Assert.Equal("LIFT-01", shuttle1.HoistId);
        Assert.Equal(ChargingState.NotCharging, shuttle1.ChargingState);

        // 验证提升机重新绑定有效：提升机移至 1 层时，轿厢内穿梭车随之同步至 1 层
        var liftCmd = lift.HandleCommand("step-lift-down", "MoveTo", JsonDocument.Parse("""{"layer":1}""").RootElement);
        Assert.True(liftCmd.Accepted);
        lift.Tick(TimeSpan.FromSeconds(10));
        Assert.Equal(new Position(1, 4, 1), lift.CurrentPosition);
        Assert.Equal(new Position(1, 4, 1), shuttle1.CurrentPosition);

        // 3. 充电桩穿梭车：保留 Charging 状态与电量
        Assert.Equal(DeviceState.Charging, shuttle2.State);
        Assert.Equal(ChargingState.Charging, shuttle2.ChargingState);
        Assert.Equal(new Position(1, 3, 1), shuttle2.CurrentPosition);
        Assert.Equal(42.0, shuttle2.BatteryLevel);

        // 4. 输送线：保留 Fault 与 IsLoaded，坐标锁定布局 (1,1,1)
        Assert.Equal(DeviceState.Fault, conveyor.State);
        Assert.True(conveyor.IsLoaded);
        Assert.Equal(new Position(1, 1, 1), conveyor.CurrentPosition);
    }

    [Fact]
    public void CreateWithRestoredDevices_SafelyDowngradesInvalidHoistAndOutOfBoundsSnapshots()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "LIFT-01",
                DeviceType: DeviceType.Lift,
                State: DeviceState.Idle,
                Position: new Position(1, 4, 99), // 层越界 -> 回退初始层 1
                HasCargo: true), // 提升机已载货 -> 禁止同时绑定穿梭车
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-01",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: new Position(1, 4, 1), // 声称在有货的 LIFT-01 轿厢内 -> 应降级退至非井道邻格
                BatteryLevel: double.NaN, // 非法电量 -> 回退初始电量 85
                InHoist: true,
                HoistId: "LIFT-01"),
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Charging, // 非充电桩格不允许保持 Charging
                Position: new Position(1, 4, 1), // 非轿厢却落在 HoistAccess -> 应退至非井道邻格 (1,3,1)
                BatteryLevel: 150.0, // 超界电量 -> 钳位 100
                ChargingState: ChargingState.Charging,
                InHoist: false),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);

        var lift = Assert.IsType<LiftSimulator>(bindings["LIFT-01"].Device);
        var shuttle1 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-01"].Device);
        var shuttle2 = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);

        Assert.Equal(new Position(1, 4, 1), lift.CurrentPosition);
        Assert.True(lift.HasCargo);

        Assert.False(shuttle1.InHoist);
        Assert.Null(shuttle1.HoistId);
        Assert.Equal(85.0, shuttle1.BatteryLevel);
        Assert.False(layout.GridMap!.IsHoistAccess(
            shuttle1.CurrentPosition.Layer, shuttle1.CurrentPosition.Row, shuttle1.CurrentPosition.Column));

        Assert.False(shuttle2.InHoist);
        Assert.Equal(100.0, shuttle2.BatteryLevel);
        Assert.False(layout.GridMap!.IsHoistAccess(
            shuttle2.CurrentPosition.Layer, shuttle2.CurrentPosition.Row, shuttle2.CurrentPosition.Column));
        Assert.Equal(DeviceState.Idle, shuttle2.State);
    }

    [Fact]
    public void CreateWithRestoredDevices_PreservesChargingSuppressedAtStation()
    {
        var layout = CreateMultiLayerLayout();
        var faultInjector = new FaultInjector();

        IReadOnlyList<DeviceRuntimeSnapshot> snapshots =
        [
            new DeviceRuntimeSnapshot(
                DeviceId: "SHUTTLE-02",
                DeviceType: DeviceType.Shuttle,
                State: DeviceState.Idle,
                Position: new Position(1, 3, 1), // 在充电桩格但充电已被抑制
                BatteryLevel: 60.0,
                ChargingState: ChargingState.NotCharging,
                ChargingSuppressedAtStation: true),
        ];

        var bindings = DeviceFactory.Create(layout, faultInjector, snapshots);
        var shuttle = Assert.IsType<ShuttleSimulator>(bindings["SHUTTLE-02"].Device);

        // Tick 推进后应保持 Idle + NotCharging，不会自动重新开始充电
        shuttle.Tick(TimeSpan.FromSeconds(2));
        Assert.Equal(DeviceState.Idle, shuttle.State);
        Assert.Equal(ChargingState.NotCharging, shuttle.ChargingState);
        Assert.Equal(60.0, shuttle.BatteryLevel);

        var captured = shuttle.CaptureRuntimeState();
        Assert.True(captured.ChargingSuppressedAtStation);
    }

    private static SimulatorLayout CreateMultiLayerLayout()
    {
        var cells = new List<GridCellSpec>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCellSpec(layer, 1, 1, layer == 1 ? GridCellType.Conveyor : GridCellType.Location, [GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 2, GridCellType.Aisle, [GridDirection.West, GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 3, GridCellType.ChargingStation, [GridDirection.West, GridDirection.East]));
            cells.Add(new GridCellSpec(layer, 1, 4, GridCellType.HoistAccess, [GridDirection.West]));
        }

        return LayoutValidator.NormalizeAndValidate(new SimulatorLayout(
            Version: 1,
            Warehouse: new WarehouseSpec(Rows: 1, Columns: 4, Layers: 2),
            Devices:
            [
                new DeviceSpec("CONVEYOR-01", DeviceType.Conveyor, 5201, Row: 1, Column: 1, Layer: 1),
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, 5101, Row: 1, Column: 2, Layer: 1, InitialBattery: 85),
                new DeviceSpec("SHUTTLE-02", DeviceType.Shuttle, 5102, Row: 1, Column: 2, Layer: 2, InitialBattery: 90),
                new DeviceSpec("LIFT-01", DeviceType.Lift, 5301, Row: 1, Column: 4, Layer: 1),
            ],
            ChargingStations:
            [
                new ChargingStationSpec(1, 3, 1),
                new ChargingStationSpec(2, 3, 1),
            ])
        {
            Grid = new GridSpec { Cells = cells },
            Simulation = new SimulationParameters
            {
                LiftSecondsPerLayer = 0.5,
                StandbyBatteryDrainPerMinute = 0,
            },
        });
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~DeviceStateRestorationTests"
```
Expected: 编译失败，提示 `DeviceFactory.Create` 无 3 参数重载、`ISimulatedDevice` 缺少 `CaptureRuntimeState`。

- [ ] **Step 3: 实现 `ISimulatedDevice`、`SimulatedDeviceBase` 与三类设备采集/恢复方法及 `DeviceFactory` 两阶段恢复**

1. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ISimulatedDevice.cs`，增加 `CaptureRuntimeState()`：

```csharp
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Persistence;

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

    /// <summary>复位设备至布局初始默认状态。</summary>
    void ResetToDefault();

    DeviceStatus Snapshot();

    /// <summary>采集用于本地持久化的设备运行态快照（Busy 统一规范化为 Idle）。</summary>
    DeviceRuntimeSnapshot CaptureRuntimeState();
}
```

2. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs`：顶部补充 `using WcsDemo.DeviceSimulator.Persistence;`，并在 `Snapshot()` 之后与底部补充采集与基类恢复方法：

```csharp
    public DeviceRuntimeSnapshot CaptureRuntimeState()
    {
        lock (_gate)
            return CaptureRuntimeStateCore();
    }
```

```csharp
    /// <summary>将暂态 Busy 规范化为 Idle，避免进程重启后因无活动步骤而永久卡死。</summary>
    protected static DeviceState NormalizePersistedState(DeviceState state) =>
        state == DeviceState.Busy ? DeviceState.Idle : state;

    /// <summary>在设备锁内恢复基类状态与坐标（调用方须已持有设备锁）。</summary>
    protected void RestoreBaseStateCore(DeviceState state, Position position)
    {
        ClearActiveCommandCore();
        State = NormalizePersistedState(state);
        CurrentPosition = position;
        ResetStatusReportTimerCore();
    }

    protected virtual DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition);
```

3. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/LiftSimulator.cs`：顶部补充 `using Microsoft.Extensions.Logging;` 与 `using WcsDemo.DeviceSimulator.Persistence;`，新增恢复与采集方法：

```csharp
    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, GridMap grid, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            var layer = snapshot.Position.Layer;
            if (layer < 1 || layer > grid.Layers)
            {
                logger?.LogWarning(
                    "提升机 {DeviceId} 持久化层位 {Layer} 越界（有效范围 1..{MaxLayer}），已回退至初始层 {InitialLayer}",
                    DeviceId, layer, grid.Layers, InitialPosition.Layer);
                layer = InitialPosition.Layer;
            }

            var state = snapshot.State == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(state, new Position(InitialPosition.Row, InitialPosition.Column, layer));
            lock (_gate)
                _hasCargo = snapshot.HasCargo;
        });
    }

    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition, HasCargo: HasCargo);
```

4. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ConveyorSimulator.cs`：顶部补充 `using Microsoft.Extensions.Logging;` 与 `using WcsDemo.DeviceSimulator.Persistence;`，新增恢复与采集方法：

```csharp
    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            var state = snapshot.State == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(state, InitialPosition);
            _pendingLoadState = null;
            lock (_cargoGate)
            {
                _isLoaded = snapshot.IsLoaded;
                _dirtyStatus = false;
            }
        });
    }

    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(DeviceId, DeviceType, NormalizePersistedState(State), CurrentPosition, IsLoaded: IsLoaded);
```

5. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs`：顶部补充 `using Microsoft.Extensions.Logging;` 与 `using WcsDemo.DeviceSimulator.Persistence;`，新增恢复与采集方法：

```csharp
    internal void RestoreRuntimeState(DeviceRuntimeSnapshot snapshot, ILogger? logger = null)
    {
        ExecuteLocked(() =>
        {
            var rawState = NormalizePersistedState(snapshot.State);
            var battery = snapshot.BatteryLevel is double level && double.IsFinite(level)
                ? Math.Clamp(level, 0, 100)
                : _initialBattery;

            Position position;
            var inHoist = false;
            string? hoistId = null;

            if (snapshot.InHoist)
            {
                var lift = !string.IsNullOrWhiteSpace(snapshot.HoistId)
                    ? _world?.FindLift(snapshot.HoistId)
                    : null;

                if (lift is not null
                    && !lift.HasCargo
                    && _world!.FindLoadedShuttle(lift.DeviceId) is null)
                {
                    position = lift.CurrentPosition;
                    inHoist = true;
                    hoistId = lift.DeviceId;
                    _world.Bind(hoistId, this);
                }
                else
                {
                    logger?.LogWarning(
                        "穿梭车 {DeviceId} 持久化轿厢绑定 {HoistId} 无效或冲突，已安全降级为厢外状态",
                        DeviceId, snapshot.HoistId);
                    position = ResolveSafeOutsidePosition(snapshot.Position);
                }
            }
            else
            {
                position = ResolveSafeOutsidePosition(snapshot.Position);
                if (position != snapshot.Position)
                {
                    logger?.LogWarning(
                        "穿梭车 {DeviceId} 持久化坐标 {RawPosition} 越界或位于井道格，已安全回退至 {SafePosition}",
                        DeviceId, snapshot.Position, position);
                }
            }

            var targetState = rawState == DeviceState.Fault ? DeviceState.Fault : DeviceState.Idle;
            RestoreBaseStateCore(targetState, position);
            BatteryLevel = battery;
            IsLoaded = snapshot.IsLoaded;
            InHoist = inHoist;
            HoistId = hoistId;
            _pendingLoadState = null;
            _pendingHoistId = null;
            _dirtyStatus = false;

            if (InHoist || State == DeviceState.Fault || !IsAtChargingStation())
            {
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = false;
            }
            else if (snapshot.ChargingSuppressedAtStation)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = true;
            }
            else if (BatteryLevel >= Parameters.TargetChargeLevel)
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.FullyCharged;
                _chargingSuppressedAtStation = false;
            }
            else if (rawState == DeviceState.Charging || snapshot.ChargingState == ChargingState.Charging)
            {
                State = DeviceState.Charging;
                ChargingState = ChargingState.Charging;
                _chargingSuppressedAtStation = false;
            }
            else
            {
                State = DeviceState.Idle;
                ChargingState = ChargingState.NotCharging;
                _chargingSuppressedAtStation = false;
            }
        });
    }

    private Position ResolveSafeOutsidePosition(Position candidate)
    {
        if (!_grid.Contains(candidate.Layer, candidate.Row, candidate.Column))
            return InitialPosition;

        if (_grid.IsHoistAccess(candidate.Layer, candidate.Row, candidate.Column))
            return FindSafeOutsideNeighbor(candidate) ?? InitialPosition;

        return candidate;
    }

    protected override DeviceRuntimeSnapshot CaptureRuntimeStateCore() =>
        new(
            DeviceId,
            DeviceType,
            NormalizePersistedState(State),
            CurrentPosition,
            BatteryLevel,
            ChargingState,
            IsLoaded,
            InHoist,
            HoistId,
            _chargingSuppressedAtStation);
```

6. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs`：

```csharp
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Persistence;

namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>按布局创建设备实例与共享仿真世界，仿真参数取自布局；可选应用已持久化设备运行态。</summary>
public static class DeviceFactory
{
    public static IReadOnlyDictionary<string, DeviceBinding> Create(
        SimulatorLayout layout,
        FaultInjector faultInjector,
        IReadOnlyList<DeviceRuntimeSnapshot>? restoredDevices = null,
        ILogger? logger = null)
    {
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        var parameters = normalized.Simulation;
        var grid = normalized.GridMap!;
        var world = new SimulationWorld(grid);
        var bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);
        foreach (var spec in normalized.Devices)
        {
            ISimulatedDevice device = spec.DeviceType switch
            {
                DeviceType.Shuttle => new ShuttleSimulator(spec, grid, parameters, faultInjector, world),
                DeviceType.Conveyor => new ConveyorSimulator(spec, parameters, faultInjector, world),
                DeviceType.Lift => new LiftSimulator(spec, parameters, faultInjector, world),
                _ => throw new InvalidDataException($"不支持的设备类型：{spec.DeviceType}"),
            };
            world.Register(device);
            bindings[device.DeviceId] = new DeviceBinding(device, spec.Port);
        }

        if (restoredDevices is { Count: > 0 })
            ApplyRestoredStates(bindings, grid, restoredDevices, logger);

        return bindings;
    }

    private static void ApplyRestoredStates(
        IReadOnlyDictionary<string, DeviceBinding> bindings,
        GridMap grid,
        IReadOnlyList<DeviceRuntimeSnapshot> restoredDevices,
        ILogger? logger)
    {
        var snapshotById = new Dictionary<string, DeviceRuntimeSnapshot>(StringComparer.Ordinal);
        foreach (var item in restoredDevices)
            snapshotById[item.DeviceId] = item;

        // Pass 1：先恢复提升机与输送线，确保穿梭车恢复轿厢绑定时提升机层位与载货状态已就绪
        foreach (var binding in bindings.Values)
        {
            if (!snapshotById.TryGetValue(binding.Device.DeviceId, out var snap)
                || snap.DeviceType != binding.Device.DeviceType)
            {
                continue;
            }

            switch (binding.Device)
            {
                case LiftSimulator lift:
                    lift.RestoreRuntimeState(snap, grid, logger);
                    break;
                case ConveyorSimulator conveyor:
                    conveyor.RestoreRuntimeState(snap, logger);
                    break;
            }
        }

        // Pass 2：再恢复穿梭车并按提升机状态重建 SimulationWorld 轿厢绑定
        foreach (var binding in bindings.Values)
        {
            if (binding.Device is ShuttleSimulator shuttle
                && snapshotById.TryGetValue(shuttle.DeviceId, out var snap)
                && snap.DeviceType == DeviceType.Shuttle)
            {
                shuttle.RestoreRuntimeState(snap, logger);
            }
        }
    }
}
```

- [ ] **Step 4: 运行设备模拟器测试集验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: 全部通过（既有 151 + Task 1 4 + Task 2 3 = 158 通过，0 失败）。

- [ ] **Step 5: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/DeviceStateRestorationTests.cs
git commit -m "feat(simulator): add device runtime state capture and two-pass safe restoration"
```

---

### Task 3: 宿主配置、DI 注册与生命周期集成

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorOptions.cs:1-37`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/appsettings.json:1-21`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs:1-65`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs:1-263`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/StatePersistenceEndToEndTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `ISimulatorStateStore`、`JsonFileSimulatorStateStore`、`NullSimulatorStateStore`、`SimulatorStateSnapshot`、`DeviceRuntimeSnapshot`、`LayoutFingerprintCalculator`；Task 2 的 `ISimulatedDevice.CaptureRuntimeState()` 与 `DeviceFactory.Create(..., restoredDevices, logger)`
- Produces:
  - `SimulatorOptions.StatePersistence`（`StatePersistenceOptions`：`Enabled`、`FilePath`、`SaveIntervalSeconds`）
  - `SimulatorServiceCollectionExtensions.ResolveStateFilePath(string filePath, string contentRootPath) : string`
  - `SimulatorHostedService` 完整持久化生命周期（启动恢复 / 离散即存 / 电量节流 / 仅参数热重载保态 / 切版重置 / 回滚保态 / 停机终刷）

- [ ] **Step 1: 编写端到端重启保态测试 `StatePersistenceEndToEndTests.cs`**

创建 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/StatePersistenceEndToEndTests.cs`：

```csharp
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Networking;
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
```

- [ ] **Step 2: 运行测试确认失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter "FullyQualifiedName~StatePersistenceEndToEndTests"
```
Expected: FAIL（状态文件尚未生成、重启后状态回到默认坐标与初始状态）。

- [ ] **Step 3: 更新 `SimulatorOptions.cs`、`appsettings.json`、`SimulatorServiceCollectionExtensions.cs` 与 `SimulatorHostedService.cs`**

1. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorOptions.cs`，新增 `StatePersistence` 属性与 `StatePersistenceOptions` 类：

```csharp
    public LayoutSourceOptions Layout { get; set; } = new();

    /// <summary>设备运行态持久化配置（默认关闭，Docker 部署开启）。</summary>
    public StatePersistenceOptions StatePersistence { get; set; } = new();
}
```

```csharp
/// <summary>设备运行态本地文件持久化配置。</summary>
public sealed class StatePersistenceOptions
{
    /// <summary>是否启用设备运行态持久化（默认 false 以保持本地/测试无副作用，Docker 默认开启）。</summary>
    public bool Enabled { get; set; }

    /// <summary>状态快照 JSON 文件路径（相对路径以内容根为基准）。</summary>
    public string FilePath { get; set; } = "state/simulator-state.json";

    /// <summary>纯电量等连续变化的定时落盘间隔（秒），最小 1 秒。</summary>
    public int SaveIntervalSeconds { get; set; } = 2;
}
```

2. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/appsettings.json`，在 `"Simulator"` 节下新增 `"StatePersistence"`：

```json
    "StatePersistence": {
      "Enabled": false,
      "FilePath": "state/simulator-state.json",
      "SaveIntervalSeconds": 2
    }
```

3. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`：顶部补充 `using Microsoft.Extensions.Logging;` 与 `using WcsDemo.DeviceSimulator.Persistence;`，注册 `ISimulatorStateStore` 并提供 `ResolveStateFilePath`：

```csharp
        services.AddSingleton<ISimulatorStateStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SimulatorOptions>>().Value;
            if (!options.StatePersistence.Enabled)
                return NullSimulatorStateStore.Instance;

            var env = sp.GetRequiredService<IHostEnvironment>();
            var path = ResolveStateFilePath(options.StatePersistence.FilePath, env.ContentRootPath);
            var logger = sp.GetRequiredService<ILogger<JsonFileSimulatorStateStore>>();
            return new JsonFileSimulatorStateStore(path, logger);
        });
```

```csharp
    /// <summary>解析持久化状态文件路径：绝对路径原样使用，相对路径以内容根为基准。</summary>
    public static string ResolveStateFilePath(string filePath, string contentRootPath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("已启用设备状态持久化，但未配置 StatePersistence.FilePath");

        return Path.IsPathRooted(filePath)
            ? Path.GetFullPath(filePath)
            : Path.GetFullPath(filePath, contentRootPath);
    }
```

4. 修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`：
   - 顶部补充 `using WcsDemo.DeviceSimulator.Persistence;`；
   - 构造函数新增可选参数 `ISimulatorStateStore? stateStore = null`（`_stateStore = stateStore ?? NullSimulatorStateStore.Instance;`）；
   - 新增字段 `private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);`、`private readonly object _persistGate = new();`、`private string _layoutFingerprint = string.Empty;`、`private DeviceRuntimeSnapshot[]? _lastSavedDevices;`；
   - `ExecuteAsync` 启动时加载匹配持久化快照、应用布局、启动监听、同步初始落盘状态；主循环中按「离散变化即存 + 连续电量节流」执行落盘；
   - `StopAsync` 在 `base.StopAsync` 与 `_server.StopAsync` 完成后执行 `TryPersistCurrentState(force: false)` 静默终刷；
   - `TryReloadLayoutAsync` 区分 `versionChanged`（重置并在端口生效后覆写快照）与 `!versionChanged && simulationChanged`（保留当前内存设备状态）；端口切换失败回滚时同时还原热重载前的内存设备状态且不污染磁盘快照；
   - 完整核心实现片段：

```csharp
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var layout = await WaitForInitialLayoutAsync(stoppingToken);
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        var restoredDevices = TryLoadMatchingPersistedDevices(normalized);

        ApplyLayout(normalized, restoredDevices);
        await _server.StartAsync(_registry.Ports.ToList());

        if (_stateStore.IsEnabled)
        {
            if (restoredDevices is not null)
            {
                // 若恢复过程中存在 Busy->Idle 规范化或异常降级，立即回写清洗后的快照；否则跳过冗余写盘
                _lastSavedDevices = restoredDevices
                    .OrderBy(d => d.DeviceId, StringComparer.Ordinal)
                    .ToArray();
                TryPersistCurrentState(force: false);
            }
            else
            {
                TryPersistCurrentState(force: true);
            }
        }

        _logger.LogInformation(
            "模拟器已启动：{DeviceCount} 台设备，监听端口 {Ports}（状态持久化：{PersistenceState}）",
            _registry.All.Count,
            string.Join(", ", _server.BoundPorts),
            _stateStore.IsEnabled ? (restoredDevices is not null ? "已恢复历史状态" : "已启用/全新初始化") : "未启用");

        var tick = TimeSpan.FromMilliseconds(_options.TickIntervalMilliseconds);
        var heartbeatEvery = TimeSpan.FromSeconds(_options.HeartbeatIntervalSeconds);
        var pollEvery = TimeSpan.FromSeconds(_options.LayoutPollIntervalSeconds);
        var saveEvery = TimeSpan.FromSeconds(Math.Max(1, _options.StatePersistence.SaveIntervalSeconds));
        var sinceHeartbeat = TimeSpan.Zero;
        var sincePoll = TimeSpan.Zero;
        var sinceSave = TimeSpan.Zero;

        using var timer = new PeriodicTimer(tick);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var device in _registry.All)
            {
                foreach (var deviceEvent in device.Tick(tick))
                    Dispatch(deviceEvent);
            }

            if (_stateStore.IsEnabled)
            {
                sinceSave += tick;
                var allowPeriodic = sinceSave >= saveEvery;
                if (TryPersistIfChanged(allowContinuousBatteryOnly: allowPeriodic) || allowPeriodic)
                    sinceSave = TimeSpan.Zero;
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
        TryPersistCurrentState(force: false);
    }
```

`TryReloadLayoutAsync` 与持久化辅助方法：

```csharp
        var previousLayout = _currentLayout;
        var previousDevices = CaptureSortedSnapshots();
        var devicesToPreserve = versionChanged ? null : previousDevices;
        var oldPorts = _currentPorts;
        var newPorts = layout.Devices.Select(d => d.Port).Distinct().OrderBy(p => p).ToArray();

        if (oldPorts.SequenceEqual(newPorts))
        {
            ApplyLayout(layout, devicesToPreserve);
            TryPersistCurrentState(force: versionChanged);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
            return;
        }

        _logger.LogInformation("端口集合变化，重启监听器");
        await _server.StopAsync();
        ApplyLayout(layout, devicesToPreserve);

        try
        {
            await _server.StartAsync(newPorts);
            TryPersistCurrentState(force: versionChanged);
            _logger.LogInformation("布局与仿真参数已热重载，版本 {Version}", layout.Version);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            _logger.LogError(ex, "新端口 {Ports} 启动失败，回滚到版本 {Version}",
                string.Join(", ", newPorts), previousLayout?.Version);

            if (previousLayout is null)
                throw;

            ApplyLayout(previousLayout, previousDevices);
            try
            {
                await _server.StartAsync(oldPorts);
            }
            catch (Exception rollbackEx) when (rollbackEx is SocketException or IOException)
            {
                _logger.LogCritical(rollbackEx, "回滚监听端口失败，模拟器当前无可用端口");
            }
        }
```

```csharp
    private void ApplyLayout(SimulatorLayout layout, IReadOnlyList<DeviceRuntimeSnapshot>? restoredDevices = null)
    {
        var normalized = LayoutValidator.NormalizeAndValidate(layout);
        _faultInjector.Update(normalized.Simulation.FaultInjection);
        _registry.Replace(DeviceFactory.Create(normalized, _faultInjector, restoredDevices, _logger));
        _layoutVersion = normalized.Version;
        _currentLayout = normalized;
        _layoutFingerprint = LayoutFingerprintCalculator.Compute(normalized);
        _currentPorts = _registry.Ports.OrderBy(p => p).ToArray();
    }

    private IReadOnlyList<DeviceRuntimeSnapshot>? TryLoadMatchingPersistedDevices(SimulatorLayout normalizedLayout)
    {
        if (!_stateStore.IsEnabled)
            return null;

        var persisted = _stateStore.Load();
        if (persisted is null)
            return null;

        if (persisted.SchemaVersion != SimulatorStateSnapshot.CurrentSchemaVersion)
        {
            _logger.LogWarning(
                "忽略不兼容的设备状态快照 Schema 版本 {SchemaVersion}（当前支持 {Expected}）",
                persisted.SchemaVersion, SimulatorStateSnapshot.CurrentSchemaVersion);
            return null;
        }

        if (persisted.LayoutVersion != normalizedLayout.Version)
        {
            _logger.LogInformation(
                "持久化快照布局版本 v{SavedVersion} 与当前布局 v{CurrentVersion} 不一致，按新布局默认初始化",
                persisted.LayoutVersion, normalizedLayout.Version);
            return null;
        }

        var expectedFingerprint = LayoutFingerprintCalculator.Compute(normalizedLayout);
        if (!string.Equals(persisted.LayoutFingerprint, expectedFingerprint, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "持久化快照布局拓扑指纹与当前布局不匹配（版本 v{Version}），已忽略过期快照并按布局默认初始化",
                normalizedLayout.Version);
            return null;
        }

        return persisted.Devices;
    }

    private DeviceRuntimeSnapshot[] CaptureSortedSnapshots() =>
        _registry.All
            .Select(d => d.CaptureRuntimeState())
            .OrderBy(d => d.DeviceId, StringComparer.Ordinal)
            .ToArray();

    private bool TryPersistIfChanged(bool allowContinuousBatteryOnly)
    {
        if (!_stateStore.IsEnabled || _currentLayout is null)
            return false;

        var current = CaptureSortedSnapshots();
        lock (_persistGate)
        {
            var shouldSave = _lastSavedDevices is null
                || HasDiscreteStateChange(_lastSavedDevices, current)
                || (allowContinuousBatteryOnly && !_lastSavedDevices.SequenceEqual(current));

            if (!shouldSave)
                return false;

            return SaveSnapshotsLocked(current);
        }
    }

    private void TryPersistCurrentState(bool force)
    {
        if (!_stateStore.IsEnabled || _currentLayout is null)
            return;

        var current = CaptureSortedSnapshots();
        lock (_persistGate)
        {
            if (!force && _lastSavedDevices is not null && _lastSavedDevices.SequenceEqual(current))
                return;

            SaveSnapshotsLocked(current);
        }
    }

    private bool SaveSnapshotsLocked(DeviceRuntimeSnapshot[] current)
    {
        try
        {
            var snapshot = new SimulatorStateSnapshot(
                SimulatorStateSnapshot.CurrentSchemaVersion,
                _layoutVersion,
                _layoutFingerprint,
                DateTimeOffset.UtcNow.ToOffset(BeijingOffset),
                current);
            _stateStore.Save(snapshot);
            _lastSavedDevices = current;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "保存设备运行态快照失败，将在下次周期重试");
            return false;
        }
    }

    internal static bool HasDiscreteStateChange(
        IReadOnlyList<DeviceRuntimeSnapshot> previous,
        IReadOnlyList<DeviceRuntimeSnapshot> current)
    {
        if (previous.Count != current.Count)
            return true;

        for (var i = 0; i < previous.Count; i++)
        {
            var a = previous[i];
            var b = current[i];
            if (!string.Equals(a.DeviceId, b.DeviceId, StringComparison.Ordinal)
                || a.DeviceType != b.DeviceType
                || a.State != b.State
                || a.Position != b.Position
                || a.ChargingState != b.ChargingState
                || a.IsLoaded != b.IsLoaded
                || a.InHoist != b.InHoist
                || !string.Equals(a.HoistId, b.HoistId, StringComparison.Ordinal)
                || a.ChargingSuppressedAtStation != b.ChargingSuppressedAtStation
                || a.HasCargo != b.HasCargo)
            {
                return true;
            }
        }

        return false;
    }
```

- [ ] **Step 4: 运行设备模拟器全量测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: 全部通过（160 通过，0 失败，包含既有全部热重载与端到端测试）。

- [ ] **Step 5: 提交 Task 3**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorOptions.cs WcsDemoSolution/src/WcsDemo.DeviceSimulator/appsettings.json WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/StatePersistenceEndToEndTests.cs
git commit -m "feat(simulator): integrate state persistence into host lifecycle and hot reload"
```

---

### Task 4: Docker 卷挂载、非 root 权限配置、文档与契约测试

**Files:**
- Modify: `WcsDemoSolution/docker/simulator.Dockerfile:14-24`
- Modify: `docker-compose.yml:56-91`
- Modify: `.gitignore:360-368`
- Modify: `README.md:178-202`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs:62-113`

**Interfaces:**
- Consumes: Task 3 的配置键 `Simulator:StatePersistence:Enabled` 与 `Simulator:StatePersistence:FilePath`
- Produces: Docker 持久化命名卷 `simulator_state`、`/app/state` 非 root 写权限配置、部署契约回归测试

- [ ] **Step 1: 在 `DockerDeploymentConfigTests.cs` 补充失败的部署契约测试**

修改 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs`，在 `DockerCompose_AlignsServiceNamesEnvKeysAndNonDefaultProductionKey` 中追加校验，并新增 `SimulatorDockerfile_PreparesWritableStateDirectoryForNonRootUser` 测试：

```csharp
        Assert.Contains("Simulator__StatePersistence__Enabled: \"true\"", compose);
        Assert.Contains("Simulator__StatePersistence__FilePath: \"/app/state/simulator-state.json\"", compose);
        Assert.Contains("simulator_state:/app/state", compose);
        Assert.Contains("simulator_state:", compose);
```

```csharp
    [Fact]
    public void SimulatorDockerfile_PreparesWritableStateDirectoryForNonRootUser()
    {
        var dockerfile = File.ReadAllText(Path.Combine(FindRepoRoot(), "WcsDemoSolution/docker/simulator.Dockerfile"));

        Assert.Contains("mkdir -p /app/state && chown -R ${APP_UID}:${APP_UID} /app/state", dockerfile);
        Assert.Contains("ENV Simulator__StatePersistence__Enabled=true", dockerfile);
        Assert.Contains("ENV Simulator__StatePersistence__FilePath=/app/state/simulator-state.json", dockerfile);
    }
```

- [ ] **Step 2: 运行部署契约测试确认失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter "FullyQualifiedName~DockerDeploymentConfigTests"
```
Expected: FAIL（`docker-compose.yml` 与 `simulator.Dockerfile` 尚未配置 `simulator_state` 与 `/app/state`）。

- [ ] **Step 3: 更新 `simulator.Dockerfile`、`docker-compose.yml`、`.gitignore` 与 `README.md`**

1. 修改 `WcsDemoSolution/docker/simulator.Dockerfile` 运行阶段（在 `USER ${APP_UID}` 之前建目录并赋权）：

```dockerfile
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
RUN mkdir -p /app/state && chown -R ${APP_UID}:${APP_UID} /app/state
USER ${APP_UID}

ENV Simulator__ListenAddress=0.0.0.0
ENV Simulator__Layout__Type=Api
ENV Simulator__Layout__EndpointUrl=http://api:8080/api/v1/layouts/simulator
ENV Simulator__StatePersistence__Enabled=true
ENV Simulator__StatePersistence__FilePath=/app/state/simulator-state.json

ENTRYPOINT ["dotnet", "WcsDemo.DeviceSimulator.dll"]
```

2. 修改 `docker-compose.yml` 的 `simulator` 服务与顶部 `volumes` 节：

```yaml
  simulator:
    build:
      context: ./WcsDemoSolution
      dockerfile: docker/simulator.Dockerfile
    restart: unless-stopped
    environment:
      Simulator__ListenAddress: "0.0.0.0"
      Simulator__Layout__Type: "Api"
      Simulator__Layout__EndpointUrl: "http://api:8080/api/v1/layouts/simulator"
      Simulator__Layout__ApiKey: "${SIMULATOR_API_KEY:-wcsdemo-simulator-key-2026}"
      Simulator__StatePersistence__Enabled: "true"
      Simulator__StatePersistence__FilePath: "/app/state/simulator-state.json"
    volumes:
      - simulator_state:/app/state
    depends_on:
      api:
        condition: service_healthy
    networks:
      - wcs_net
```

```yaml
volumes:
  mysql_data:
  api_logs:
  simulator_state:
```

3. 修改 `.gitignore` 末尾，忽略本地调试开启持久化时产生的状态目录：

```gitignore
# 设备模拟器本地调试运行态快照目录
WcsDemoSolution/src/WcsDemo.DeviceSimulator/state/
```

4. 修改 `README.md` 第 5 节（5.1 与 5.2），补充说明：
   - `simulator` 容器默认将设备运行态（位置、电量、载货、轿厢绑定、充电与故障状态）原子持久化到命名卷 `simulator_state`（`/app/state/simulator-state.json`），执行 `docker compose restart simulator` 或 `docker compose down && docker compose up -d` 后自动恢复。
   - 执行 `docker compose down -v` 会同步清理 `mysql_data` 与 `simulator_state` 卷，将数据库与全部设备状态彻底重置为初始默认状态。

- [ ] **Step 4: 运行部署契约测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter "FullyQualifiedName~DockerDeploymentConfigTests"
```
Expected: 5/5 通过，0 失败。

- [ ] **Step 5: 提交 Task 4**

```powershell
git add WcsDemoSolution/docker/simulator.Dockerfile docker-compose.yml .gitignore README.md WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs
git commit -m "chore(docker): persist simulator runtime state in simulator_state volume"
```

---

### Task 5: 全量回归验证与项目文档同步

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`

- [ ] **Step 1: 全量编译后端解决方案**

Run (PowerShell):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Expected: 0 错误，0 新增警告。

- [ ] **Step 2: 运行后端全量自动化测试**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build
```
Expected: 全部 7 个后端测试项目全绿（含新增的 `SimulatorStateStoreTests`、`DeviceStateRestorationTests`、`StatePersistenceEndToEndTests` 与 `DockerDeploymentConfigTests`）。

- [ ] **Step 3: （如本机 Docker Desktop 运行中）执行容器重建与重启保态实测**

Run (PowerShell, `BypassSandbox: true`):
```powershell
docker compose up -d --build simulator; if ($LASTEXITCODE -eq 0) { docker compose ps }
```
人工验证步骤：
1. 在系统前端发起一次搬运/充电或调整设备位置与输送线状态；
2. 执行 `docker compose restart simulator`；
3. 待 WCS 自动重连后刷新监控大屏与设备管理页，确认穿梭车位置/电量/载货、提升机层位、输送线状态与重启前完全一致；
4. 验证 `docker compose exec simulator ls -la /app/state` 可见 `simulator-state.json` 且归属非 root 用户。

- [ ] **Step 4: 同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md` 并提交**

在合并到 `main` 前后，按 `.agents/rules/phase-workflow.md` 同步记录本次设备模拟器状态持久化改造交付摘要与最新测试总数：

```powershell
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: record device simulator state persistence delivery"
```
