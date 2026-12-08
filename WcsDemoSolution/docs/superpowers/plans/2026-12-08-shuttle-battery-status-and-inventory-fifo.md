# 穿梭车待机耗电、周期上报修复、闲时/可打断充电与库存批次 FIFO 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成四项系统增强与缺陷修复——（1）穿梭车空闲待机耗电（默认 `1%/min`）并根治三类设备空闲时 5s 状态上报时间不刷新的模拟器缺陷；（2）穿梭车闲时补电（默认电量 `< 70%` 且无任务空闲 `>= 10 min` 触发，赴桩途中可被业务任务打断，已乘提升机跨层时等待出梯后再打断）；（3）穿梭车充电中可打断电量阈值（默认 `50%`，充电中超过阈值可停止充电转做业务任务，且业务选车严格遵循「纯空闲车 > 闲时补电途中车 > 充电中可打断车」三级优先级）；（4）库存容器新增入库批次（入库年月日 `yyyyMMdd`）与精确入库时间、在库容器页支持按批次筛选，并新增出库 FIFO（先进先出）分配策略。

**Architecture:** 变更按模块隔离分层推进并严守 Domain/Contracts 零外部依赖原则：数据库层面将 `SimulationSettings`、`ChargingPolicies`、`Containers` 的新增字段合并为单次原子 EF Core 迁移（含 MySQL 旧容器回填 SQL），任务类型 `IdleCharge` 与状态 `Cancelled` 复用既有 `varchar(32)` 枚举列零表结构改造；模拟器层面将周期性状态上报统一上提至 `SimulatedDeviceBase.Tick` 并新增 `MessageType.StopCharging` 控制帧；WCS 层面扩展 `BatteryChargeScheduler`、`TransferTaskOrchestrator` 与 `WcsEngine` 的空闲时长追踪、三级选车与跨层安全抢占状态机；WMS 层面抽离 `IOutboundAllocationStrategy` / `FifoOutboundAllocationStrategy` 与 `batchNo` 查询过滤；前端同步扩展设置弹窗、在库容器筛选与实时告警防刷。

**Tech Stack:** .NET 10 / C# / ASP.NET Core / EF Core 9.0.23 + Pomelo 9.0.0（MySQL 8）/ SignalR / xUnit / Vue 3 + TypeScript + Element Plus + Pinia + Vitest

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 及用户需求评估（2026年12月08日）

## Global Constraints

- 文档与代码注释使用中文，日期格式 `YYYY年MM月DD日`。
- 严守依赖方向：`WcsDemo.Domain` 与 `WcsDemo.Contracts` 零外部依赖，依赖只指向内侧。
- 充电阈值严格约束：`0 <= CriticalBatteryThreshold <= LowBatteryThreshold < ChargeInterruptibleThreshold < IdleChargeTriggerThreshold <= TargetChargeLevel <= 100`，默认值为 `10 <= 20 < 50 < 70 <= 90`；闲时等待时长 `IdleChargeDelayMinutes >= 0`，默认 `10` 分钟。
- 待机耗电参数 `StandbyBatteryDrainPerMinute`（单位 `%/min`）默认 `1.0`（允许 `0` 表示关闭），仅在穿梭车 `Idle` 且未停在充电桩且未在提升机轿厢内时按 Tick 持续扣减。
- 周期性状态上报在 `SimulatedDeviceBase` 层统一覆盖三类设备与全部状态；前端对 `Fault` 与低电量告警做状态跃迁去重，严禁每 5s 刷屏。
- 业务任务选车严格执行三级优先级：Tier 0（纯空闲且未触发闲时补电的可用车）> Tier 1（闲时补电排队或赴桩途中且电量 `>= LowBatteryThreshold` 的车）> Tier 2（充电桩上充电中且电量严格 `> ChargeInterruptibleThreshold` 的车）。
- 打断闲时补电时，若穿梭车已进入提升机跨层提交阶段（`EnteringHoist` / `WaitingLiftAcquire` / `MovingLift` / `ExitingHoist` / `ShuttleExitHoistStage`），必须等待穿梭车完成出梯后再取消闲时补电并唤醒业务派单，严禁在井道/轿厢内强行中断。
- 被打断的 `IdleCharge` 任务状态置为 `TransferTaskStatus.Cancelled`（原因码 `PREEMPTED_BY_TASK`），不走 `Failed`，不抑制后续自动充电，不触发前端故障告警。
- 库存容器 `InboundAt` 统一以 UTC `DateTime` 存储（与 `InventoryTransaction.OccurredAt`、`InboundOrder.CreatedAt` 一致），默认 `BatchNo` 按**北京时间（UTC+8，固定 `+08:00` 偏移，跨 Windows/Linux/Docker 确定一致）**切日生成入库年月日 `yyyyMMdd`（如 `20261208`）；查询筛选兼容 `20261208` 与 `2026-12-08`；移库、清障暂存与恢复不改变原始 `InboundAt` 与 `BatchNo`。
- Windows PowerShell 5.1 下串行命令不使用 `&&`；沙箱内 `dotnet build` 附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 与 `dotnet ef` 按规范使用 `BypassSandbox: true`（EF 命令前先全量 build 再 `--no-build`）。

## 根因评估摘要（修改点 1 状态上报周期缺陷）

经端到端代码排查，`StatusReportIntervalSeconds`（默认 5s）在「前端弹窗 → `SettingsController` → `SettingsService` → `SimulationSettings` → `/api/v1/layouts/simulator` → `SimulatorHostedService`」与「`TcpDeviceConnection` → `WcsEngine.HandleStatusReportedAsync` → `DeviceStateStore.ApplyStatusReport`（每次刷新 `UpdatedAt`）→ SignalR `DeviceStatusChanged` → `useDeviceStore` → `DevicesView`」两端链路均完好；**真正根因位于 `WcsDemo.DeviceSimulator`**：
- `SimulationParameters.StatusReportIntervalSeconds` 目前**仅在 `ShuttleSimulator.TickCharging()`（第 262–276 行）且仅当穿梭车处于 `DeviceState.Charging` 时使用**；
- `SimulatedDeviceBase`、`ConveyorSimulator`、`LiftSimulator` 及非充电态的 `ShuttleSimulator` 均无周期性状态上报计时器；空闲时模拟器每 3s 仅发送 `Heartbeat` 帧（只刷新 TCP 存活，不触发 `StatusReport` 与 `UpdatedAt` 刷新）；
- 做任务时之所以每步刷新，是因为每步命令受理与完成会事件驱动发送 `StatusReport`，而空闲时无事件即永不刷新。

## File Structure

- **Domain & EF Core 迁移（Task 1）**
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/SimulationSetting.cs` — 新增 `StandbyBatteryDrainPerMinute`（默认 `1.0`）。
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/ChargingPolicy.cs` — 新增 `ChargeInterruptibleThreshold`（`50`）、`IdleChargeTriggerThreshold`（`70`）、`IdleChargeDelayMinutes`（`10`）及严格阈值顺序校验。
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs` — 新增 `IdleCharge`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs` — 新增 `Cancelled`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTask.cs` — 新增 `Cancel(string? reason = null)`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/Container.cs` — 新增 `InboundAt` 与 `BatchNo`、`FormatBatchNo`、`NormalizeBatchNo`，扩展构造与 `UpdateInfoManually`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs` — 配置新字段默认值与 `ValueGeneratedNever()`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs` — 配置 `Container.BatchNo` 与 `Container.InboundAt` 列与索引。
  - Create: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Migrations/*_AddStandbyDrainIdleChargingAndContainerBatch.cs`（及 `.Designer.cs` / 更新 `WcsDbContextModelSnapshot.cs`）— 单次原子迁移（含旧容器数据回填 SQL）。
- **协议与设备模拟器（Task 2）**
  - Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/MessageType.cs` — 新增 `StopCharging`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/Payloads.cs` — 新增 `StopChargingPayload`。
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulationParameters.cs` & `layout.json` & `Layout/LayoutValidator.cs` & `SimulatorHostedService.cs` — 接入 `StandbyBatteryDrainPerMinute` 与热重载值比较。
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/BatteryModel.cs` — 新增 `DrainStandby`。
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs` — 统一实现所有设备全状态周期 `StatusReport` 计时器。
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs` — 移除重复上报计时器，接入空闲待机耗电与 `StopCharging()` 抑制机制。
  - Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Networking/ClientSession.cs` — 接入 `MessageType.StopCharging` 帧处理。
- **WMS 服务、FIFO 策略与 WebApi（Task 3）**
  - Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/IOutboundAllocationStrategy.cs` — 出库库存分配策略接口。
  - Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/FifoOutboundAllocationStrategy.cs` — FIFO 先进先出分配实现。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs` — 注册 `IOutboundAllocationStrategy`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/OutboundService.cs` — 接入 `IOutboundAllocationStrategy`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs` — 忽略 `IdleCharge` 完成回调；入库回调共享同一时间戳创建 `Container` 与 `InventoryTransaction`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs` — `ContainerView` 增 `BatchNo`/`InboundAt`，`ListContainersAsync` 支持 `batchNo` 筛选。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs` — `UpdateLocationManualRequest` 支持可选 `BatchNo`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/SettingsService.cs`、`LayoutModels.cs`、`LayoutService.cs` — 贯通待机耗电与新充电策略字段。
  - Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/InventoryController.cs`、`SettingsController.cs` — 暴露 `batchNo` 查询参数与新配置字段。
- **WCS 调度策略与引擎抢占闭环（Task 4 & Task 5）**
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs` & `DeviceClientManager.cs` — 新增 `SendStopChargingAsync`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs` — 新增 `ShuttleWorkEligibility`、`EvaluateWorkEligibility`、`CreateIdleChargeTaskAction` 及闲时补电判定。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs` — 新增 `ShuttleSelectionTier` / `ShuttleSelectionResult`、三级选车与 `IdleCharge` 阶段构建/恢复。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` — `TaskExecutionContext` 新增 `PreemptRequested` / `PreemptReason`。
  - Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` — 空闲计时器 `_shuttleIdleSince`、闲时补电生成、三级选车与安全抢占状态机（同层/跨层等出梯/停止充电）、`CancelIdleChargeTaskAsync` 与 `ProcessHoistTransferStageAsync` 兼容 `Charging` 态。
- **前端 UI 与告警防刷（Task 6）**
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts`、`wcs.ts`、`wms.ts`、`utils/formatters.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/inventory.ts`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue`、`ChargingPolicyDialog.vue`
  - Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue`、`LiveMonitorView.vue`
- **收尾同步（Task 7）**
  - Modify: `WcsDemoSolution/docs/progress.md`、`CLAUDE.md`

---

### Task 1: Domain 模型扩展、EF Core 配置与单次原子迁移

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/SimulationSetting.cs:12-142`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/ChargingPolicy.cs:15-80`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs:4-13`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs:4-11`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTask.cs:73-162`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wms/Container.cs:12-134`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs:7-29`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs:34-52`
- Create: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Migrations/<timestamp>_AddStandbyDrainIdleChargingAndContainerBatch.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Domain.Tests/LayoutModelTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Domain.Tests/ContainerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Domain.Tests/TaskModelTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/DbContextModelTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`

**Interfaces:**
- Produces in `SimulationSetting`:
  - `public double StandbyBatteryDrainPerMinute { get; private set; }`（默认 `1.0`）
  - `SimulationSetting(..., bool autoConfirmOutboundPickup = true, double standbyBatteryDrainPerMinute = 1.0)`
  - `Update(..., bool autoConfirmOutboundPickup = true, double standbyBatteryDrainPerMinute = 1.0)`
- Produces in `ChargingPolicy`:
  - `public double ChargeInterruptibleThreshold { get; private set; }`（默认 `50`）
  - `public double IdleChargeTriggerThreshold { get; private set; }`（默认 `70`）
  - `public int IdleChargeDelayMinutes { get; private set; }`（默认 `10`）
  - `ChargingPolicy(double lowBatteryThreshold = 20, double criticalBatteryThreshold = 10, double targetChargeLevel = 90, bool allowChargeDuringTask = false, ChargingPriority chargeTaskPriority = ChargingPriority.High, string? deviceId = null, double chargeInterruptibleThreshold = 50, double idleChargeTriggerThreshold = 70, int idleChargeDelayMinutes = 10)`
  - `Update(double lowBatteryThreshold, double criticalBatteryThreshold, double targetChargeLevel, bool allowChargeDuringTask, ChargingPriority chargeTaskPriority, double chargeInterruptibleThreshold = 50, double idleChargeTriggerThreshold = 70, int idleChargeDelayMinutes = 10)`
- Produces in `TransferTask` / enums:
  - `TransferTaskType.IdleCharge`
  - `TransferTaskStatus.Cancelled`
  - `public void Cancel(string? reason = null)`
- Produces in `Container`:
  - `public string BatchNo { get; private set; }`
  - `public DateTime InboundAt { get; private set; }`
  - `public Container(string barcode, long itemId, int quantity, long locationId, DateTime? inboundAt = null, string? batchNo = null)`
  - `public void UpdateInfoManually(string barcode, long itemId, int quantity, string? batchNo = null)`
  - `public static string FormatBatchNo(DateTime inboundAt)`
  - `public static string NormalizeBatchNo(string batchNo)`

- [ ] **Step 1: 编写失败的 Domain 单元测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Domain.Tests/LayoutModelTests.cs` 末尾新增测试，验证待机耗电默认值/负数校验，以及充电策略新增阈值与严格顺序约束 `Critical <= Low < Interruptible < IdleTrigger <= Target`：

```csharp
    [Fact]
    public void SimulationSetting_StandbyDrain_DefaultsToOne_AndRejectsNegativeOrNonFinite()
    {
        var setting = new SimulationSetting();
        Assert.Equal(1.0, setting.StandbyBatteryDrainPerMinute);

        var zero = new SimulationSetting(standbyBatteryDrainPerMinute: 0);
        Assert.Equal(0, zero.StandbyBatteryDrainPerMinute);

        Assert.Throws<DomainException>(() => new SimulationSetting(standbyBatteryDrainPerMinute: -0.1));
        Assert.Throws<DomainException>(() => new SimulationSetting(standbyBatteryDrainPerMinute: double.NaN));
    }

    [Fact]
    public void ChargingPolicy_IdleAndInterruptibleThresholds_DefaultValuesAndStrictOrdering()
    {
        var policy = new ChargingPolicy();
        Assert.Equal(50, policy.ChargeInterruptibleThreshold);
        Assert.Equal(70, policy.IdleChargeTriggerThreshold);
        Assert.Equal(10, policy.IdleChargeDelayMinutes);

        // Interruptible 必须严格高于 Low
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 50, criticalBatteryThreshold: 10, targetChargeLevel: 90,
                chargeInterruptibleThreshold: 50, idleChargeTriggerThreshold: 70));
        // IdleTrigger 必须严格高于 Interruptible
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90,
                chargeInterruptibleThreshold: 70, idleChargeTriggerThreshold: 70));
        // IdleTrigger 不得超过 TargetChargeLevel
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 65,
                chargeInterruptibleThreshold: 50, idleChargeTriggerThreshold: 70));
        // IdleChargeDelayMinutes 不能为负
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(idleChargeDelayMinutes: -1));

        policy.Update(25, 15, 95, false, ChargingPriority.Normal,
            chargeInterruptibleThreshold: 45, idleChargeTriggerThreshold: 75, idleChargeDelayMinutes: 5);
        Assert.Equal(45, policy.ChargeInterruptibleThreshold);
        Assert.Equal(75, policy.IdleChargeTriggerThreshold);
        Assert.Equal(5, policy.IdleChargeDelayMinutes);
    }
```

2. 在 `WcsDemoSolution/tests/WcsDemo.Domain.Tests/ContainerTests.cs` 新增测试，验证 `InboundAt` / `BatchNo` 自动按入库年月日生成、移库/清障/恢复保留原批次与入库时间、`UpdateInfoManually` 可选修改批次：

```csharp
    [Fact]
    public void Container_SetsInboundAtAndBatchNo_AndPreservesAcrossMoveStageRestore()
    {
        // UTC 2026-12-07 18:30:00 = 北京时间 2026-12-08 02:30:00 -> 批次号应按北京时间切日为 20261208
        var inboundAt = new DateTime(2026, 12, 7, 18, 30, 0, DateTimeKind.Utc);
        var container = new Container("PAL-001", itemId: 1, quantity: 10, locationId: 100, inboundAt: inboundAt);

        Assert.Equal(inboundAt, container.InboundAt);
        Assert.Equal("20261208", container.BatchNo);

        container.MoveTo(101);
        container.StageTo(bufferPositionId: 5, originalLocationId: 101, parentTaskId: 10);
        container.RestoreTo(101);

        Assert.Equal(inboundAt, container.InboundAt);
        Assert.Equal("20261208", container.BatchNo);

        container.UpdateInfoManually("PAL-001", 1, 12, batchNo: "2026-12-07");
        Assert.Equal("20261207", container.BatchNo);
        Assert.Equal(inboundAt, container.InboundAt);
    }
```

3. 在 `WcsDemoSolution/tests/WcsDemo.Domain.Tests/TaskModelTests.cs` 新增测试，验证 `TransferTaskType.IdleCharge` 与 `TransferTask.Cancel(...)`：

```csharp
    [Fact]
    public void TransferTask_IdleCharge_CanBeCancelledFromQueuedOrExecuting_NotFromCompleted()
    {
        var queuedTask = new TransferTask("ICH-001", TransferTaskType.IdleCharge, 10, "R1-C01-L01", "CHG-L01", "SHUTTLE-01");
        queuedTask.Cancel("PREEMPTED_BY_TASK");
        Assert.Equal(TransferTaskStatus.Cancelled, queuedTask.Status);
        Assert.Equal("PREEMPTED_BY_TASK", queuedTask.ErrorCode);
        Assert.NotNull(queuedTask.FinishedAt);

        var execTask = new TransferTask("ICH-002", TransferTaskType.IdleCharge, 10, "R1-C01-L01", "CHG-L01", "SHUTTLE-01");
        execTask.Start();
        execTask.Cancel("PREEMPTED_BY_TASK");
        Assert.Equal(TransferTaskStatus.Cancelled, execTask.Status);
        Assert.Throws<DomainException>(() => execTask.Cancel("AGAIN"));
    }
```

- [ ] **Step 2: 运行 Domain 定向测试确认编译失败**

Run: `dotnet test WcsDemoSolution\tests\WcsDemo.Domain.Tests\WcsDemo.Domain.Tests.csproj`（`BypassSandbox: true`）
Expected: FAIL（新增属性、枚举值与方法尚未定义）。

- [ ] **Step 3: 实现 Domain 实体与枚举扩展**

1. 修改 `WcsDemoSolution/src/WcsDemo.Domain/Layout/SimulationSetting.cs`：
   - 构造与 `Update` / `SetValues` 末尾追加 `double standbyBatteryDrainPerMinute = 1.0`；
   - 新增属性 `public double StandbyBatteryDrainPerMinute { get; private set; } = 1.0;`；
   - 在 `SetValues` 校验 `double.IsFinite(standbyBatteryDrainPerMinute)` 且 `standbyBatteryDrainPerMinute >= 0`，并赋值 `StandbyBatteryDrainPerMinute = standbyBatteryDrainPerMinute;`。

2. 修改 `WcsDemoSolution/src/WcsDemo.Domain/Layout/ChargingPolicy.cs`：
   - 新增属性：
     ```csharp
     /// <summary>充电中允许被业务任务打断的电量阈值（%）；必须满足 低电量 &lt; 可打断 &lt; 闲时补电。</summary>
     public double ChargeInterruptibleThreshold { get; private set; } = 50;

     /// <summary>闲时补电触发电量阈值（%）；必须满足 可打断 &lt; 闲时补电 &lt;= 目标电量。</summary>
     public double IdleChargeTriggerThreshold { get; private set; } = 70;

     /// <summary>无任务空闲多久后触发闲时补电（分钟）；0 表示空闲立即可触发。</summary>
     public int IdleChargeDelayMinutes { get; private set; } = 10;
     ```
   - 在构造与 `Update` 末尾追加可选参数 `double chargeInterruptibleThreshold = 50, double idleChargeTriggerThreshold = 70, int idleChargeDelayMinutes = 10`；
   - 在 `SetValues` 校验：
     ```csharp
     if (!double.IsFinite(lowBatteryThreshold)
         || !double.IsFinite(criticalBatteryThreshold)
         || !double.IsFinite(targetChargeLevel)
         || !double.IsFinite(chargeInterruptibleThreshold)
         || !double.IsFinite(idleChargeTriggerThreshold))
         throw new DomainException("充电阈值必须为有效数值");
     if (lowBatteryThreshold is < 0 or > 100
         || criticalBatteryThreshold is < 0 or > 100
         || targetChargeLevel is < 0 or > 100
         || chargeInterruptibleThreshold is < 0 or > 100
         || idleChargeTriggerThreshold is < 0 or > 100)
         throw new DomainException("充电阈值必须在 0–100 之间");
     if (idleChargeDelayMinutes < 0)
         throw new DomainException("闲时补电空闲等待时长不能为负");
     if (criticalBatteryThreshold > lowBatteryThreshold
         || lowBatteryThreshold >= chargeInterruptibleThreshold
         || chargeInterruptibleThreshold >= idleChargeTriggerThreshold
         || idleChargeTriggerThreshold > targetChargeLevel)
         throw new DomainException("充电阈值必须满足 紧急 ≤ 低电量 < 充电可打断 < 闲时补电 ≤ 目标电量");
     ```

3. 修改 `WcsDemoSolution/src/WcsDemo.Domain/Wcs/TransferTaskType.cs` 新增 `IdleCharge`；修改 `TransferTaskStatus.cs` 新增 `Cancelled`；修改 `TransferTask.cs` 新增 `Cancel(string? reason = null)`：

```csharp
    /// <summary>取消排队或执行中的任务（如闲时补电被业务任务抢占打断）。</summary>
    public void Cancel(string? reason = null)
    {
        if (Status is not (TransferTaskStatus.Queued or TransferTaskStatus.Executing))
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能取消");

        Status = TransferTaskStatus.Cancelled;
        ErrorCode = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        FinishedAt = DateTime.UtcNow;
    }
```

4. 修改 `WcsDemoSolution/src/WcsDemo.Domain/Wms/Container.cs`：
   - 新增属性 `public string BatchNo { get; private set; } = null!;` 与 `public DateTime InboundAt { get; private set; }`；
   - 构造新增可选参数 `DateTime? inboundAt = null, string? batchNo = null`：
     ```csharp
     var normalizedInboundAt = NormalizeUtc(inboundAt ?? DateTime.UtcNow);
     InboundAt = normalizedInboundAt;
     BatchNo = string.IsNullOrWhiteSpace(batchNo)
         ? FormatBatchNo(normalizedInboundAt)
         : NormalizeBatchNo(batchNo);
     ```
   - 新增静态辅助方法：
     ```csharp
     private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

     public static string FormatBatchNo(DateTime inboundAt) =>
         NormalizeUtc(inboundAt).Add(BeijingOffset).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

     public static string NormalizeBatchNo(string batchNo)
     {
         if (string.IsNullOrWhiteSpace(batchNo))
             throw new DomainException("批次号不能为空");
         var compact = batchNo.Trim().Replace("-", string.Empty, StringComparison.Ordinal)
             .Replace("/", string.Empty, StringComparison.Ordinal);
         if (compact.Length == 0 || compact.Length > 32)
             throw new DomainException("批次号长度必须在 1–32 之间");
         return compact;
     }

     private static DateTime NormalizeUtc(DateTime value) =>
         value.Kind switch
         {
             DateTimeKind.Utc => value,
             DateTimeKind.Local => value.ToUniversalTime(),
             _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
         };
     ```
   - 在 `UpdateInfoManually(string barcode, long itemId, int quantity, string? batchNo = null)` 中，若 `!string.IsNullOrWhiteSpace(batchNo)` 则更新 `BatchNo = NormalizeBatchNo(batchNo);`。

- [ ] **Step 4: 更新 EF Core 配置并生成单次原子迁移（含历史数据回填 SQL）**

1. 修改 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs`：
   - `ChargingPolicyConfiguration` 增加：
     ```csharp
     builder.Property(x => x.ChargeInterruptibleThreshold).HasDefaultValue(50.0).ValueGeneratedNever();
     builder.Property(x => x.IdleChargeTriggerThreshold).HasDefaultValue(70.0).ValueGeneratedNever();
     builder.Property(x => x.IdleChargeDelayMinutes).HasDefaultValue(10).ValueGeneratedNever();
     ```
   - `SimulationSettingConfiguration` 增加：
     ```csharp
     builder.Property(x => x.StandbyBatteryDrainPerMinute).HasDefaultValue(1.0).ValueGeneratedNever();
     ```

2. 修改 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs` 的 `ContainerConfiguration`：
   ```csharp
   builder.Property(x => x.BatchNo).HasMaxLength(32).IsRequired();
   builder.HasIndex(x => x.BatchNo);
   builder.Property(x => x.InboundAt).HasColumnType(DbTypes.Timestamp).IsRequired();
   builder.HasIndex(x => x.InboundAt);
   ```

3. 先全量编译再生成迁移（严守 Windows PowerShell 与 EF Core 规范）：
   ```powershell
   dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
   ```
   ```powershell
   dotnet ef migrations add AddStandbyDrainIdleChargingAndContainerBatch --project WcsDemoSolution\src\WcsDemo.Infrastructure\WcsDemo.Infrastructure.csproj --startup-project WcsDemoSolution\src\WcsDemoWebApi\WcsDemoWebApi.csproj --output-dir Persistence\Migrations --no-build
   ```
   （`BypassSandbox: true`）

4. 在生成的 `*_AddStandbyDrainIdleChargingAndContainerBatch.cs` 的 `Up(MigrationBuilder migrationBuilder)` 中，添加 `Containers.BatchNo` 与 `Containers.InboundAt` 后追加幂等 MySQL 历史容器回填 SQL（将默认 `'0001-01-01 00:00:00'` 与空 `BatchNo` 回填为最早 `Inbound` 流水时间或当前 UTC 时间及对应 `yyyyMMdd`）：
   ```csharp
   migrationBuilder.Sql(
       """
       UPDATE `Containers` c
       LEFT JOIN (
           SELECT `ContainerId`, MIN(`OccurredAt`) AS `FirstInboundAt`
           FROM `InventoryTransactions`
           WHERE `Type` = 'Inbound' AND `ContainerId` IS NOT NULL
           GROUP BY `ContainerId`
       ) t ON t.`ContainerId` = c.`Id`
       SET c.`InboundAt` = COALESCE(t.`FirstInboundAt`, UTC_TIMESTAMP(6))
       WHERE c.`InboundAt` <= '1970-01-01 00:00:00';
       """);

   migrationBuilder.Sql(
       """
       UPDATE `Containers`
       SET `BatchNo` = DATE_FORMAT(DATE_ADD(`InboundAt`, INTERVAL 8 HOUR), '%Y%m%d')
       WHERE `BatchNo` = '' OR `BatchNo` IS NULL;
       """);
   ```

5. 重新编译并更新 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`（断言 4 个迁移、第 4 个迁移的 Up/Down 列与索引、以及 `ModelSnapshot_HasNoPendingModelChanges`）与 `DbContextModelTests.cs`（断言新列/索引元数据）。

- [ ] **Step 5: 运行 Domain 与 Infrastructure 测试验证全部通过**

Run:
```powershell
dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Domain.Tests\WcsDemo.Domain.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemo.Infrastructure.Tests\WcsDemo.Infrastructure.Tests.csproj }
```
Expected: 全部 PASS（含 `ModelSnapshot_HasNoPendingModelChanges`）。

- [ ] **Step 6: 提交 Task 1 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Domain WcsDemoSolution/src/WcsDemo.Infrastructure WcsDemoSolution/tests/WcsDemo.Domain.Tests WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests
git commit -m "feat(domain,infra): add standby drain, idle/interruptible charging thresholds, container batch and migration"
```

---

### Task 2: TCP 协议 `StopCharging` 与设备模拟器改造（待机耗电 + 5s 周期上报修复）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/MessageType.cs:4-35`
- Modify: `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/Payloads.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulationParameters.cs:7-38`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/layout.json:42-56`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs:83-108`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs:233-250`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/BatteryModel.cs:1-15`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/SimulatedDeviceBase.cs:11-217`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Devices/ShuttleSimulator.cs:8-296`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/Networking/ClientSession.cs:102-243`
- Test: `WcsDemoSolution/tests/WcsDemo.Contracts.Tests/ProtocolCodecTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorAndLiftSimulatorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/SimulatedDeviceBaseTests.cs`

**Interfaces:**
- Produces in `WcsDemo.Contracts`:
  - `MessageType.StopCharging`
  - `public sealed record StopChargingPayload;`
- Produces in `WcsDemo.DeviceSimulator`:
  - `SimulationParameters.StandbyBatteryDrainPerMinute`（默认 `1.0`）
  - `BatteryModel.DrainStandby(double batteryLevel, double ratePerMinute, TimeSpan delta) : double`
  - `ShuttleSimulator.StopCharging() : bool`（若正在充电或在桩上待充，抑制在当前桩位继续充电并切回 `Idle` + `NotCharging`）

- [ ] **Step 1: 编写失败的协议与模拟器单元测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Contracts.Tests/ProtocolCodecTests.cs` 补充 `MessageType.StopCharging` 与 `StopChargingPayload` 编解码往返测试。
2. 在 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ShuttleSimulatorTests.cs` 新增 4 个测试：
   - `IdleOffStation_DrainsStandbyBattery_AtOnePercentPerMinute`：穿梭车空闲停在非充电桩格，推进 60s（按 1s 或 100ms 步进），电量准确下降 `1.0%`；停在充电桩且 `FullyCharged` 时不发生待机耗电；在轿厢内（`InHoist`）或 `Busy`/`Fault` 时不发生待机耗电。
   - `IdleShuttle_EmitsPeriodicStatusReport_EveryStatusReportIntervalSeconds`：穿梭车空闲时按 `StatusReportIntervalSeconds = 5` 每 5s 产出一次 `DeviceStatusChangedEvent`（4.9s 不产出，满 5.0s 产出 1 次，满 10.0s 产出第 2 次）。
   - `ChargingShuttle_StopCharging_TransitionsToIdleAndSuppressesAutoResumeUntilLeavingStation`：穿梭车在充电桩进入 `Charging` 后调用 `StopCharging()`，立即转为 `State = Idle, ChargingState = NotCharging`，继续 Tick 10s 不会自动重新进入 `Charging`；随后下发 `MoveTo` 离开充电桩再返回充电桩，则正常恢复自动充电。
3. 在 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/ConveyorAndLiftSimulatorTests.cs` 新增测试验证输送线与提升机在 `Idle` 状态下每 `StatusReportIntervalSeconds` 产出一次 `DeviceStatusChangedEvent`，并将原 L26（5.9s）与 L67（7.9s）的 `Assert.Empty(...)` 调整为 `Assert.DoesNotContain(events, e => e is TaskCompletedEvent or TaskFailedEvent)`（与 `SimulatedDeviceBaseTests.cs:99` 语义对齐）。

- [ ] **Step 2: 运行 Contracts 与 DeviceSimulator 测试确认失败**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Contracts.Tests\WcsDemo.Contracts.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemo.DeviceSimulator.Tests\WcsDemo.DeviceSimulator.Tests.csproj }
```
Expected: FAIL（`StopCharging`、`StandbyBatteryDrainPerMinute`、`DrainStandby` 与空闲周期上报尚未实现）。

- [ ] **Step 3: 实现协议与模拟器修改**

1. `WcsDemo.Contracts`:
   - `MessageType.cs` 新增 `StopCharging`；
   - `Payloads.cs` 新增 `public sealed record StopChargingPayload;`。

2. `SimulationParameters.cs` / `layout.json` / `LayoutValidator.cs` / `SimulatorHostedService.cs`:
   - `SimulationParameters` 新增：
     ```csharp
     /// <summary>空闲待机耗电速率（%/min），仅空闲且不在充电桩与轿厢内时生效。</summary>
     public double StandbyBatteryDrainPerMinute { get; init; } = 1.0;
     ```
     并将 `StatusReportIntervalSeconds` 注释更新为 `/// <summary>设备状态周期上报间隔（秒）。</summary>`。
   - `layout.json` 的 `simulation` 节追加 `"standbyBatteryDrainPerMinute": 1.0`。
   - `LayoutValidator.cs` 校验 `double.IsFinite(sim.StandbyBatteryDrainPerMinute) && sim.StandbyBatteryDrainPerMinute >= 0`。
   - `SimulatorHostedService.SimulationEquals` 补齐 `&& a.StandbyBatteryDrainPerMinute == b.StandbyBatteryDrainPerMinute`（确保参数热重载生效）。

3. `BatteryModel.cs` 新增：
   ```csharp
   public static double DrainStandby(double batteryLevel, double ratePerMinute, TimeSpan delta) =>
       ratePerMinute <= 0 || delta <= TimeSpan.Zero
           ? Math.Clamp(batteryLevel, 0, 100)
           : Math.Clamp(batteryLevel - ratePerMinute * delta.TotalMinutes, 0, 100);
   ```

4. `SimulatedDeviceBase.cs` 统一周期上报计时器：
   - 新增字段 `private TimeSpan _sinceStatusReport;` 与 `protected void ResetStatusReportTimerCore() => _sinceStatusReport = TimeSpan.Zero;`。
   - 在 `HandleCommand` 成功受理后、`ClearFault` 成功后、`ResetToDefault` 中调用 `ResetStatusReportTimerCore()`。
   - 改造 `Tick(TimeSpan delta)`：
     ```csharp
     public IReadOnlyList<DeviceEvent> Tick(TimeSpan delta)
     {
         lock (_gate)
         {
             var events = new List<DeviceEvent>();
             OnTick(delta, events);

             if (_activeStepId is not null)
             {
                 _remaining -= delta;
                 if (_remaining <= TimeSpan.Zero)
                 {
                     var stepId = _activeStepId;
                     _activeStepId = null;
                     ApplyBatteryCost(_pendingBatteryCost);
                     if (!_willFail && _pendingTarget is not null)
                         CurrentPosition = _pendingTarget;
                     OnCommandFinished(events, !_willFail);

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
                 }
             }

             var emittedStatus = events.Any(e => e is DeviceStatusChangedEvent);
             if (emittedStatus)
             {
                 _sinceStatusReport = TimeSpan.Zero;
             }
             else if (Parameters.StatusReportIntervalSeconds > 0 && delta > TimeSpan.Zero)
             {
                 _sinceStatusReport += delta;
                 var interval = TimeSpan.FromSeconds(Parameters.StatusReportIntervalSeconds);
                 if (_sinceStatusReport >= interval)
                 {
                     _sinceStatusReport = TimeSpan.Zero;
                     events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
                 }
             }

             return events;
         }
     }
     ```

5. `ShuttleSimulator.cs` 待机耗电 + `StopCharging` + 移除重复上报计时器：
   - 移除 `private TimeSpan _sinceStatusReport;`；新增 `private bool _chargingSuppressedAtStation;`。
   - 新增公开方法：
     ```csharp
     /// <summary>停止当前桩位充电并置为 Idle/NotCharging，在离开充电桩或复位前不再自动续充。</summary>
     public bool StopCharging()
     {
         var stopped = false;
         ExecuteLocked(() =>
         {
             if (State is DeviceState.Busy or DeviceState.Fault)
                 return;

             var atStation = IsAtChargingStationCore();
             if (!atStation && State != DeviceState.Charging && ChargingState == ChargingState.NotCharging)
                 return;

             if (atStation)
                 _chargingSuppressedAtStation = true;

             if (State == DeviceState.Charging)
                 State = DeviceState.Idle;
             ChargingState = ChargingState.NotCharging;
             ResetStatusReportTimerCore();
             stopped = true;
         });
         return stopped;
     }
     ```
   - 在 `OnCommandStarted()` 中保持 `ChargingState = ChargingState.NotCharging;`；在 `OnResetToDefault()` 中重置 `_chargingSuppressedAtStation = false;`。
   - 重写 `TickCharging(TimeSpan delta, List<DeviceEvent> events)`：
     ```csharp
     private bool IsAtChargingStationCore() =>
         _grid.ChargingStations.Any(s =>
             s.Layer == CurrentPosition.Layer
             && s.Row == CurrentPosition.Row
             && s.Column == CurrentPosition.Column);

     private void TickCharging(TimeSpan delta, List<DeviceEvent> events)
     {
         var atStation = IsAtChargingStationCore();

         if (!atStation)
         {
             _chargingSuppressedAtStation = false;
             if (ChargingState != ChargingState.NotCharging)
             {
                 ChargingState = ChargingState.NotCharging;
                 events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
             }

             // 空闲待机耗电：仅在 Idle 且非充电桩、非轿厢内时按每分钟速率扣减
             if (State == DeviceState.Idle && Parameters.StandbyBatteryDrainPerMinute > 0)
             {
                 BatteryLevel = BatteryModel.DrainStandby(
                     BatteryLevel, Parameters.StandbyBatteryDrainPerMinute, delta);
             }
             return;
         }

         if (_chargingSuppressedAtStation)
         {
             if (State == DeviceState.Charging || ChargingState != ChargingState.NotCharging)
             {
                 State = DeviceState.Idle;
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
         if (BatteryLevel >= Parameters.TargetChargeLevel)
         {
             BatteryLevel = Parameters.TargetChargeLevel;
             State = DeviceState.Idle;
             ChargingState = ChargingState.FullyCharged;
             events.Add(new DeviceStatusChangedEvent(SnapshotCore()));
         }
     }
     ```
     （注意：充电中每隔 `StatusReportIntervalSeconds` 的上报现在由基类 `SimulatedDeviceBase.Tick` 统一负责，既无重复上报，又能与空闲/作业/故障态保持完全一致的节拍！）

6. `ClientSession.cs` 的 `HandleIncoming` 新增 `case MessageType.StopCharging: HandleStopCharging(envelope); break;`：
   ```csharp
   private void HandleStopCharging(Envelope envelope)
   {
       if (!TryResolvePortDevice(envelope, out var device))
           return;

       if (device is not ShuttleSimulator shuttle)
       {
           EnqueueFailure(envelope, "UNSUPPORTED_DEVICE", $"设备 {device!.DeviceId} 不是穿梭车，不支持停止充电");
           return;
       }

       shuttle.StopCharging();
       Enqueue(Envelope.Create(MessageType.StatusReport, shuttle.DeviceId,
           new StatusReportPayload(shuttle.Snapshot()), envelope.CorrelationId));
   }
   ```

- [ ] **Step 4: 运行 Contracts 与 DeviceSimulator 全部测试验证通过**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Contracts.Tests\WcsDemo.Contracts.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemo.DeviceSimulator.Tests\WcsDemo.DeviceSimulator.Tests.csproj }
```
Expected: 全部 PASS（含 `HotReloadEndToEndTests`）。

- [ ] **Step 5: 提交 Task 2 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Contracts WcsDemoSolution/src/WcsDemo.DeviceSimulator WcsDemoSolution/tests/WcsDemo.Contracts.Tests WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat(simulator): add shuttle standby battery drain, StopCharging and unified periodic status reporting"
```

---

### Task 3: WMS 出库 FIFO 策略、库存批次查询与配置 API 贯通

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/IOutboundAllocationStrategy.cs`
- Create: `WcsDemoSolution/src/WcsDemo.Wms/Services/FifoOutboundAllocationStrategy.cs`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs:11-27`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/OutboundService.cs:44-163`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs:25-35,146-170`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs:8-107,211-228`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs:13-20,195-281`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/SettingsService.cs:10-33,88-288`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutModels.cs:103-113`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/LayoutService.cs:251-263`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/InventoryController.cs:18-27`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/SettingsController.cs:16-67,130-190`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/InboundOutboundServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/LayoutsAndSettingsApiTests.cs`

**Interfaces:**
- Consumes from Task 1:
  - `Container.BatchNo`、`Container.InboundAt`、`Container.NormalizeBatchNo`、`Container.UpdateInfoManually(..., string? batchNo = null)`
  - `SimulationSetting.StandbyBatteryDrainPerMinute`
  - `ChargingPolicy.ChargeInterruptibleThreshold`、`IdleChargeTriggerThreshold`、`IdleChargeDelayMinutes`
  - `TransferTaskType.IdleCharge`
- Produces:
  - `public sealed record OutboundAllocationCandidate(Container Container, Location Location);`
  - `public interface IOutboundAllocationStrategy { OutboundAllocationCandidate? SelectForLine(OutboundOrderLine line, IReadOnlyList<OutboundAllocationCandidate> candidates, IReadOnlySet<long> usedContainerIds, IReadOnlySet<long> usedLocationIds); }`
  - `ContainerView(..., string BatchNo, DateTime InboundAt)`
  - `IInventoryService.ListContainersAsync(string? sku = null, long? itemId = null, ContainerStatus? status = null, string? batchNo = null, CancellationToken ct = default)`
  - `UpdateLocationManualRequest(..., string? BatchNo = null)`
  - `ChargingPolicyUpdate(..., double ChargeInterruptibleThreshold = 50, double IdleChargeTriggerThreshold = 70, int IdleChargeDelayMinutes = 10)`
  - `SimulationSettingUpdate(..., double StandbyBatteryDrainPerMinute = 1.0)`
  - `SimulatorSimulationDto(..., double StandbyBatteryDrainPerMinute = 1.0)`

- [ ] **Step 1: 编写失败的 WMS 与 WebApi 单元测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/InboundOutboundServiceTests.cs` 中：
   - 更新 `BuildServices` 传入 `new FifoOutboundAllocationStrategy()`；
   - 更新 `Outbound_AllocateAsync_OrdersDeterministicallyByLayerRowColumn_AndRejectsPartialAllocation` 给 `cLayer2` 与 `cLayer1` 传入相同的 `inboundAt`（验证同入库时间下回退按层/排/列确定性排序）；
   - 新增 FIFO 专项测试：
     ```csharp
     [Fact]
     public async Task Outbound_AllocateAsync_UsesFifoEarliestInboundAtEvenAcrossHigherLayer()
     {
         await using var ctx = new InMemoryWmsTestContext();
         var (itemSvc, locSvc, _, outSvc) = BuildServices(ctx);
         var item = await itemSvc.CreateAsync("SKU-FIFO", "先进先出物料", null);

         var locL1 = new Location("R1-C01-L01", 1, 1, 1);
         var locL2 = new Location("R1-C01-L02", 1, 1, 2);
         locL1.Lock(); locL1.Occupy();
         locL2.Lock(); locL2.Occupy();
         await ctx.Locations.AddRangeAsync([locL1, locL2]);
         await ctx.SaveChangesAsync();

         // 第 2 层先入库（昨天），第 1 层后入库（今天）-> FIFO 必须优先出库第 2 层
         var older = new Container("PAL-OLD", item.Id, 10, locL2.Id,
             inboundAt: new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc));
         var newer = new Container("PAL-NEW", item.Id, 10, locL1.Id,
             inboundAt: new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc));
         await ctx.Containers.AddRangeAsync([newer, older]);
         await ctx.SaveChangesAsync();

         var order = await outSvc.CreateAsync("OUT-FIFO-01", [new OrderLineInput(item.Id, 10)]);
         var allocated = await outSvc.AllocateAsync(order.OrderNo);

         var line = Assert.Single(allocated.Lines);
         Assert.Equal(older.Id, line.ContainerId);
         Assert.Equal(locL2.Id, line.SourceLocationId);
     }
     ```
2. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs` 新增测试：
   - `InventoryService_ListContainersAsync_FiltersByBatchNoAndAcceptsHyphenFormat`：写入 `20261207` 与 `20261208` 两个批次容器，分别以 `"20261208"` 与 `"2026-12-08"` 筛选，验证只返回对应批次且 `ContainerView.BatchNo`/`InboundAt` 正确；
   - `LocationService_UpdateManuallyAsync_CreatesAndUpdatesBatchNo`：验证人工补录/修改库位容器批次生效。
3. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs` 新增测试：
   - 验证 `StandbyBatteryDrainPerMinute`（含修改充电策略时不被重置、导出至 `ExportForSimulatorAsync`）及 `ChargeInterruptibleThreshold` / `IdleChargeTriggerThreshold` / `IdleChargeDelayMinutes` 持久化与修改仿真参数 `TargetChargeLevel` 时保留原阈值并触发严格约束校验。
4. 在 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs` 与 `LayoutsAndSettingsApiTests.cs` 补充 `GET /api/v1/inventory/containers?batchNo=20261208`、`PUT /api/v1/settings/charging-policy` 与 `PUT /api/v1/settings/simulation` 的接口端到端断言。

- [ ] **Step 2: 运行 WMS 与 WebApi 定向测试确认失败**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemoWebApi.Tests\WcsDemoWebApi.Tests.csproj }
```
Expected: FAIL（`IOutboundAllocationStrategy`、`batchNo` 参数与新设置 DTO 字段尚未实现）。

- [ ] **Step 3: 实现 FIFO 策略、批次查询、设置贯通与 WebApi 扩展**

1. 新建 `WcsDemoSolution/src/WcsDemo.Wms/Services/IOutboundAllocationStrategy.cs`：
   ```csharp
   using WcsDemo.Domain.Wms;

   namespace WcsDemo.Wms.Services;

   /// <summary>出库整托分配候选（容器与其所在占用库位）。</summary>
   public sealed record OutboundAllocationCandidate(Container Container, Location Location);

   /// <summary>出库库存分配策略。</summary>
   public interface IOutboundAllocationStrategy
   {
       OutboundAllocationCandidate? SelectForLine(
           OutboundOrderLine line,
           IReadOnlyList<OutboundAllocationCandidate> candidates,
           IReadOnlySet<long> usedContainerIds,
           IReadOnlySet<long> usedLocationIds);
   }
   ```

2. 新建 `WcsDemoSolution/src/WcsDemo.Wms/Services/FifoOutboundAllocationStrategy.cs`：
   ```csharp
   using WcsDemo.Domain.Wms;

   namespace WcsDemo.Wms.Services;

   /// <summary>出库先进先出（FIFO）分配策略：优先选择入库时间最早的满足 SKU 与数量要求的在库容器。</summary>
   public sealed class FifoOutboundAllocationStrategy : IOutboundAllocationStrategy
   {
       public OutboundAllocationCandidate? SelectForLine(
           OutboundOrderLine line,
           IReadOnlyList<OutboundAllocationCandidate> candidates,
           IReadOnlySet<long> usedContainerIds,
           IReadOnlySet<long> usedLocationIds)
       {
           ArgumentNullException.ThrowIfNull(line);
           ArgumentNullException.ThrowIfNull(candidates);
           ArgumentNullException.ThrowIfNull(usedContainerIds);
           ArgumentNullException.ThrowIfNull(usedLocationIds);

           return candidates
               .Where(c => c.Container.Status == ContainerStatus.InStock
                   && c.Container.ItemId == line.ItemId
                   && c.Container.Quantity == line.Quantity
                   && !usedContainerIds.Contains(c.Container.Id)
                   && !usedLocationIds.Contains(c.Location.Id))
               .OrderBy(c => c.Container.InboundAt)
               .ThenBy(c => c.Container.BatchNo, StringComparer.Ordinal)
               .ThenBy(c => c.Location.Layer)
               .ThenBy(c => c.Location.Row)
               .ThenBy(c => c.Location.Column)
               .ThenBy(c => c.Container.Id)
               .FirstOrDefault();
       }
   }
   ```

3. 在 `WcsDemoSolution/src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs` 注册 `services.AddScoped<IOutboundAllocationStrategy, FifoOutboundAllocationStrategy>();`。

4. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/OutboundService.cs`：
   - 主构造函数注入 `IOutboundAllocationStrategy outboundAllocationStrategy`；
   - `AllocateAsync` 构造 `List<OutboundAllocationCandidate>`，并在逐行分配循环中调用 `outboundAllocationStrategy.SelectForLine(line, candidates, usedContainerIds, usedLocationIds)`。

5. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs`：
   - 第 30 行改为 `if (task.Type is TransferTaskType.Charge or TransferTaskType.IdleCharge or TransferTaskType.LeaveCharger) return;`；
   - `HandleInboundCompletedAsync`（第 154–167 行）共享同一时间戳 `var inboundAt = DateTime.UtcNow;` 传入 `new Container(barcode, line.ItemId, line.Quantity, targetLoc.Id, inboundAt)` 与 `new InventoryTransaction(..., occurredAt: inboundAt)`。

6. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs` 与 `WcsDemoWebApi/Controllers/InventoryController.cs`：
   - `ContainerView` 末尾新增 `string BatchNo, DateTime InboundAt`；
   - `ListContainersAsync` 新增 `string? batchNo = null`：
     ```csharp
     if (!string.IsNullOrWhiteSpace(batchNo))
     {
         var normalizedBatch = Container.NormalizeBatchNo(batchNo);
         filtered = filtered
             .Where(c => string.Equals(c.BatchNo, normalizedBatch, StringComparison.OrdinalIgnoreCase))
             .ToList();
     }
     ```
   - `InventoryController.ListContainers` 增加 `[FromQuery] string? batchNo = null` 并透传。

7. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/LocationService.cs`：
   - `UpdateLocationManualRequest` 末尾新增 `string? BatchNo = null`；
   - `existing.UpdateInfoManually(barcode, item.Id, request.Quantity.Value, request.BatchNo)`；
   - `new Container(barcode, item.Id, request.Quantity.Value, location.Id, inboundAt: DateTime.UtcNow, batchNo: request.BatchNo)`。

8. 修改 `WcsDemoSolution/src/WcsDemo.Wms/Services/SettingsService.cs`、`LayoutModels.cs`、`LayoutService.cs` 与 `WcsDemoWebApi/Controllers/SettingsController.cs`：
   - `ChargingPolicyUpdate`、`UpdateChargingPolicyRequest`、`ChargingPolicyResponse` 补齐 `ChargeInterruptibleThreshold = 50`、`IdleChargeTriggerThreshold = 70`、`IdleChargeDelayMinutes = 10`；
   - `SimulationSettingUpdate`、`UpdateSimulationSettingRequest`、`SimulationSettingResponse`、`SimulatorSimulationDto` 补齐 `StandbyBatteryDrainPerMinute = 1.0`；
   - `SettingsService.UpdateGlobalChargingPolicyAsync` 同步 `sim.Update(...)` 时保留 `sim.StandbyBatteryDrainPerMinute`；
   - `SettingsService.UpdateSimulationSettingAsync` 同步 `globalPolicy.Update(...)` 时保留 `globalPolicy.ChargeInterruptibleThreshold`、`globalPolicy.IdleChargeTriggerThreshold`、`globalPolicy.IdleChargeDelayMinutes`；
   - `LayoutService.ExportForSimulatorAsync` 导出 `simSetting.StandbyBatteryDrainPerMinute`。

- [ ] **Step 4: 运行 WMS 与 WebApi 全部测试验证通过**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wms.Tests\WcsDemo.Wms.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution\tests\WcsDemoWebApi.Tests\WcsDemoWebApi.Tests.csproj }
```
Expected: 全部 PASS。

- [ ] **Step 5: 提交 Task 3 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms WcsDemoSolution/src/WcsDemoWebApi WcsDemoSolution/tests/WcsDemo.Wms.Tests WcsDemoSolution/tests/WcsDemoWebApi.Tests
git commit -m "feat(wms,api): add FIFO outbound allocation strategy, container batch filter and battery settings endpoints"
```

---

### Task 4: WCS 驱动 `StopCharging`、`BatteryChargeScheduler` 闲时补电与 `TransferTaskOrchestrator` 三级选车

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs:36-49`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Drivers/DeviceClientManager.cs:133-155`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs:9-151`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs:34-164,299-313`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`（同步适配调用签名以保证本 Task 独立编译通过，具体抢占引擎状态机在 Task 5 落地）
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`（仅补齐 `FakeDeviceClientManager.SendStopChargingAsync` 实现）

**Interfaces:**
- Consumes from Task 1 & Task 2:
  - `ChargingPolicy.ChargeInterruptibleThreshold`、`IdleChargeTriggerThreshold`、`IdleChargeDelayMinutes`
  - `TransferTaskType.IdleCharge`
  - `MessageType.StopCharging`、`StopChargingPayload`
- Produces:
  - `IDeviceClientManager.SendStopChargingAsync(string deviceId, CancellationToken cancellationToken = default) : Task<bool>`
  - `public enum ShuttleWorkEligibility { Unavailable, IdleReady, InterruptibleCharging }`
  - `public sealed record CreateIdleChargeTaskAction(string DeviceId, int Priority, string SourceCode, string TargetStationCode) : BatteryAction(DeviceId);`
  - `BatteryChargeScheduler.EvaluateWorkEligibility(DeviceRuntimeState shuttleState, ChargingPolicy policy) : ShuttleWorkEligibility`
  - `BatteryChargeScheduler.EvaluateShuttles(..., IReadOnlyDictionary<string, DateTimeOffset>? shuttleIdleSince = null, DateTimeOffset? now = null, bool hasQueuedBusinessTasks = false)`
  - `public enum ShuttleSelectionTier { Idle = 0, IdleChargeEnRoute = 1, InterruptibleCharging = 2 }`
  - `public sealed record ShuttleSelectionResult(string ShuttleId, ShuttleSelectionTier Tier, long? PreemptTaskId = null);`
  - `TransferTaskOrchestrator.SelectShuttleCandidateForTask(WcsGridTopology topology, TransferTask task, IReadOnlySet<string> busyShuttleIds, IReadOnlySet<GridCoord> blockedCargoCells, ChargingPolicy globalPolicy, IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies, Func<DeviceRuntimeState, ChargingPolicy, ShuttleWorkEligibility> evaluateWorkEligibility, IReadOnlyDictionary<string, long>? preemptableIdleChargeTasksByShuttle = null, IReadOnlySet<string>? preferredDeferredIdleChargeShuttles = null) : ShuttleSelectionResult?`

- [ ] **Step 1: 编写失败的调度与选车单元测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/BatteryChargeSchedulerTests.cs` 新增测试：
   - `EvaluateWorkEligibility_DistinguishesIdleReadyInterruptibleChargingAndUnavailable`：
     - 空闲电量 60% → `IdleReady`；
     - 充电中电量 50.0%（等于阈值）→ `Unavailable`（必须严格超过）；
     - 充电中电量 50.1%（超过阈值）→ `InterruptibleCharging`；
     - 空闲电量 19%（低于低电量阈值 20%）→ `Unavailable`。
   - `EvaluateShuttles_IdleBelowIdleThresholdForDelayMinutes_CreatesIdleChargeTask`：
     - 电量 65%（`< 70%` 且 `>= 20%`），空闲 9 分 59 秒不触发；满 10 分钟且无排队业务任务时生成 `CreateIdleChargeTaskAction`（`Priority == 10`）；
     - 当 `hasQueuedBusinessTasks == true` 时不触发闲时补电（仍正常触发 `< 20%` 低电量强制充电）；
     - 当电量 `>= 70%` 时即使空闲 20 分钟也不触发闲时补电。
2. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/TransferTaskOrchestratorTests.cs` 新增测试：
   - `SelectShuttleCandidateForTask_PrefersIdleOverIdleChargeEnRouteOverInterruptibleCharging`：
     - 场景 A：SHUTTLE-01 纯空闲（距离远）、SHUTTLE-02 闲时补电途中（距离近）、SHUTTLE-03 充电中 60%（距离最近）→ 必须选中 SHUTTLE-01（`Tier == Idle`）；
     - 场景 B：SHUTTLE-01 忙、SHUTTLE-02 闲时补电途中（电量 60%，任务 ID 101）、SHUTTLE-03 充电中 60% → 必须选中 SHUTTLE-02（`Tier == IdleChargeEnRoute, PreemptTaskId == 101`）；
     - 场景 C：SHUTTLE-01 忙、SHUTTLE-02 低电量充电中 45%（`<= 50%`）、SHUTTLE-03 充电中 55%（`> 50%`）→ 必须选中 SHUTTLE-03（`Tier == InterruptibleCharging`）；
     - 场景 D：仅剩充电中 50% 的车 → 返回 `null`。
   - `SelectShuttleCandidateForTask_IdleChargeEnRouteShuttleDroppedBelowLowBattery_NotSelected`：
     - 闲时补电途中的车若电量跌破 `LowBatteryThreshold`，不可被打断，返回 `null`。
   - `BuildStagesForNewTask_AndRecovery_SupportsIdleCharge`：验证 `TransferTaskType.IdleCharge` 同层/跨层阶段拆解与重启恢复与 `Charge` 一致。

- [ ] **Step 2: 运行 WCS 定向测试确认编译失败**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~BatteryChargeSchedulerTests|FullyQualifiedName~TransferTaskOrchestratorTests|FullyQualifiedName~OrchestratorAndBatteryTests"
```
Expected: FAIL（新枚举与方法尚未定义）。

- [ ] **Step 3: 实现驱动接口、`BatteryChargeScheduler` 与 `TransferTaskOrchestrator`**

1. `IDeviceClientManager.cs` 新增 `Task<bool> SendStopChargingAsync(string deviceId, CancellationToken cancellationToken = default);`；`DeviceClientManager.cs` 发送 `Envelope.Create(MessageType.StopCharging, deviceId, new StopChargingPayload(), $"stopchg-{Guid.NewGuid():N}")`；`WcsEngineTests.cs` 的 `FakeDeviceClientManager` 记录发送的 `StopCharging` 设备列表并返回 `true`。

2. `BatteryChargeScheduler.cs`：
   - 定义 `public const int IdleChargeTaskPriority = 10;`、`ShuttleWorkEligibility`、`CreateIdleChargeTaskAction`。
   - 新增 `EvaluateWorkEligibility(DeviceRuntimeState shuttleState, ChargingPolicy policy)`：
     ```csharp
     public ShuttleWorkEligibility EvaluateWorkEligibility(DeviceRuntimeState shuttleState, ChargingPolicy policy)
     {
         if (shuttleState.State == DeviceRunState.Charging)
         {
             return shuttleState.BatteryLevel is double chargingBattery
                 && chargingBattery > policy.ChargeInterruptibleThreshold
                 && chargingBattery >= policy.LowBatteryThreshold
                 && chargingBattery >= policy.CriticalBatteryThreshold
                 ? ShuttleWorkEligibility.InterruptibleCharging
                 : ShuttleWorkEligibility.Unavailable;
         }

         if (shuttleState.State != DeviceRunState.Idle)
             return ShuttleWorkEligibility.Unavailable;

         if (shuttleState.BatteryLevel is not double battery)
             return ShuttleWorkEligibility.IdleReady;

         return battery >= policy.LowBatteryThreshold && battery >= policy.CriticalBatteryThreshold
             ? ShuttleWorkEligibility.IdleReady
             : ShuttleWorkEligibility.Unavailable;
     }
     ```
   - 保留 `CanAcceptNewWork(DeviceRuntimeState shuttleState, ChargingPolicy policy)` 返回 `EvaluateWorkEligibility(shuttleState, policy) == ShuttleWorkEligibility.IdleReady`（向后兼容全部既有调用方）。
   - 扩展 `EvaluateShuttles`（所有新增参数均设默认值向后兼容）：
     - 先处理第 1 类（充满离桩）与第 2 类（低电量强制充电 `level < policy.LowBatteryThreshold`）；
     - 新增第 3 类（闲时补电）：当 `!atStation && state.State == DeviceRunState.Idle && !hasQueuedBusinessTasks && state.BatteryLevel is double level && level >= policy.LowBatteryThreshold && level < policy.IdleChargeTriggerThreshold && shuttleIdleSince is not null && now.HasValue && shuttleIdleSince.TryGetValue(shuttle.DeviceId, out var idleSince) && now.Value - idleSince >= TimeSpan.FromMinutes(policy.IdleChargeDelayMinutes)` 时，调用 `SelectAvailableChargingStation(...)` 选空闲桩，找到后追加 `CreateIdleChargeTaskAction(shuttle.DeviceId, IdleChargeTaskPriority, sourceCode, targetStation.Code)` 并记入 `claimedStationsThisTick`！
     - 注意循环顺序：先遍历全部穿梭车处理「充满离桩」与「低电量强制充电」，再进行第二轮遍历处理「闲时补电」，确保低电量车永远比闲时补电车优先获得同层/跨层空闲充电桩！

3. `TransferTaskOrchestrator.cs`：
   - 定义 `ShuttleSelectionTier` 与 `ShuttleSelectionResult`。
   - 新增 `SelectShuttleCandidateForTask(...)`：
     - 当 `task.Type is TransferTaskType.Charge or TransferTaskType.IdleCharge or TransferTaskType.LeaveCharger`：保持绑定 `task.OrderNo`（仅检查在线实报、不在 `busyShuttleIds`、非 `Busy/Fault/Offline`、未载货且不在轿厢内），返回 `new ShuttleSelectionResult(owner.DeviceId, ShuttleSelectionTier.Idle)`。
     - 当为普通业务任务时，遍历 `topology.GetShuttles()`，对每台在线实报、非 `Fault/Offline`、未载货且未在轿厢（除非属于 `preemptableIdleChargeTasksByShuttle` 且已处于跨层中待出梯抢占）的穿梭车分类打分：
       - **Tier 0 (`Idle`)**：不在 `busyShuttleIds`、不在 `preemptableIdleChargeTasksByShuttle`、`State == Idle`、`eligibility == IdleReady`。
       - **Tier 1 (`IdleChargeEnRoute`)**：在 `preemptableIdleChargeTasksByShuttle` 中（含排队或执行中的 `IdleCharge` 任务），且电量未跌破低电量门禁（`state.BatteryLevel is not double b || (b >= policy.LowBatteryThreshold && b >= policy.CriticalBatteryThreshold)`）；注意若该车当前正处于提升机跨层不可立即打断子状态（`preferredDeferredIdleChargeShuttles` 包含它，可能 `state.InHoist == true` 且唯一提升机正忙于本次跨层），在同一 Tier 1 内赋予延后惩罚分（如 `+10_000`，且在 `state.InHoist` 时即使 `FindPath`/`SelectBestHoist` 暂不可用也回退为 `10_000 + batteryBonus`，确保单提升机场景下仍能命中并下发 `PreemptRequested = true`），从而优先打断无需等提升机的同层闲时补电车，且不遗漏跨层中的闲时补电车！
       - **Tier 2 (`InterruptibleCharging`)**：不在 `busyShuttleIds`、不在 `preemptableIdleChargeTasksByShuttle`、`eligibility == InterruptibleCharging`（充电中且电量严格 `> ChargeInterruptibleThreshold`）。
       - 路由可达性计算时按 `_reservations.GetOccupiedChargingStationCoords(shuttle.DeviceId)` 排除自身所占桩；跨层/同层距离与电量加权沿用原公式；比较时**先比 `Tier` 升序，再比 `totalScore` 升序**！
   - 保留原 `SelectShuttleForTask` 作为包装方法调用 `SelectShuttleCandidateForTask`（向后兼容既有单测）。
   - `BuildStagesForNewTask` 与 `BuildStagesForRecovery` 的 `case TransferTaskType.Charge:` 分支补充 `case TransferTaskType.IdleCharge:`。

- [ ] **Step 4: 运行 WCS 全部测试验证通过**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj
```
Expected: 全部 PASS。

- [ ] **Step 5: 提交 Task 4 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs WcsDemoSolution/tests/WcsDemo.Wcs.Tests
git commit -m "feat(wcs): add idle-charge scheduling, StopCharging driver and three-tier shuttle selection"
```

---

### Task 5: `WcsEngine` 空闲计时、闲时补电安全打断（含跨层等出梯）与充电中停止充电闭环

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs:180-198`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:427-500,832-896,1082-1281,2093-2656`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes from Task 1, Task 2 & Task 4:
  - `TransferTaskType.IdleCharge`、`TransferTaskStatus.Cancelled`、`TransferTask.Cancel(string? reason = null)`
  - `IDeviceClientManager.SendStopChargingAsync`
  - `BatteryChargeScheduler.EvaluateWorkEligibility`、`CreateIdleChargeTaskAction`、`EvaluateShuttles(..., shuttleIdleSince, now, hasQueuedBusinessTasks)`
  - `TransferTaskOrchestrator.SelectShuttleCandidateForTask`、`ShuttleSelectionTier`、`ShuttleSelectionResult`
- Produces:
  - `TaskExecutionContext.PreemptRequested`（`bool`）与 `TaskExecutionContext.PreemptReason`（`string?`）
  - `WcsEngine` 内存空闲计时字典 `_shuttleIdleSince`
  - `WcsEngine.CancelIdleChargeTaskAsync(TaskExecutionContext ctx, string reason, CancellationToken ct)`
  - 完整安全抢占闭环与真实 TCP E2E 覆盖

- [ ] **Step 1: 编写失败的 `WcsEngine` 与真实 TCP E2E 测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 新增 6 个核心测试：
   - `IdleCharge_TriggersAfterIdleDelay_AndPreemptsImmediatelyMidRouteOnSameLayer`：
     - 单车 SHUTTLE-01 电量 60%（`< 70%`），推进 `TestTimeProvider` 9 分钟不生成任务，推进至 10 分钟生成 `ICH-*`（`TransferTaskType.IdleCharge`）并进入 `ShuttleMoveStage` 赴桩；
     - 途中插入一条 `Move`/`Outbound` 业务任务，当前 1 格 `MoveTo` 完成后立即取消 `IdleCharge`（`Status == Cancelled`, `ErrorCode == "PREEMPTED_BY_TASK"`，不触发 `NotifyTaskFailedAsync`，不写入 `_suppressedAutoBatteryTasks`），同一轮唤醒后立即由 SHUTTLE-01 接单执行业务任务。
   - `IdleCharge_CrossLayerRidingHoist_WaitsUntilExitHoistBeforePreempting`：
     - SHUTTLE-01 在 1 层跨层执行 `IdleCharge` 前往 2 层充电桩，进入 `EnteringHoist` → `MovingLift` → `ExitingHoist` 期间插入新业务任务；
     - 断言：`IdleCharge` 标记抢占但在 `EnteringHoist`/`WaitingLiftAcquire`/`MovingLift`/`ExitingHoist` 期间**不被中止**，正常执行完 `MoveTo(layer=2)` 与 `ExitHoist` 至 2 层外侧格释放提升机后，立刻取消 `IdleCharge`（绝不进入后续 `ShuttleMoveStage` 去 2 层充电桩），并立刻由 SHUTTLE-01 承接该业务任务！
   - `IdleCharge_PrefersTrulyIdleShuttle_OverIdleChargeEnRouteShuttle`：
     - SHUTTLE-01 正在 `IdleCharge` 赴桩途中（离任务点更近），SHUTTLE-02 纯空闲（离任务点更远）；插入业务任务时必须选中 SHUTTLE-02，SHUTTLE-01 继续正常完成闲时补电到达充电桩。
   - `ChargingShuttle_AboveInterruptibleThreshold_StopsChargingAndExecutesTask_IncludingCrossLayer`：
     - 仅有一台车 SHUTTLE-01 在 2 层充电桩 `State == Charging`、电量 `55%`（`> 50%`）；插入起点在 1 层的业务任务；
     - 断言：`FakeDeviceClientManager` 收到 `StopCharging("SHUTTLE-01")`、释放充电桩预约、`HoistTransferStage` 即使在 `StopCharging` 状态回包尚未到达前也允许推进不卡死，成功派单执行。
   - `ChargingShuttle_AtOrBelowInterruptibleThreshold_DoesNotInterrupt`：
     - 仅有一台车 SHUTTLE-01 在充电桩 `State == Charging`、电量 `50%`（`<= 50%`）；插入业务任务后保持 `Queued`，不发 `StopCharging`；当电量上报升至 `51%` 后立即打断充电并开始执行。
   - `ChargingShuttle_PrefersIdleShuttle_OverInterruptibleChargingShuttle`：
     - SHUTTLE-01 在充电中 `65%`（离任务点更近），SHUTTLE-02 纯空闲 `80%`（离任务点更远）；插入业务任务必须选中 SHUTTLE-02，不得打断 SHUTTLE-01 充电。
2. 在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` 新增真实 TCP 集成测试：
   - `RealTcp_ChargingShuttleExceedsInterruptibleThreshold_StopsChargingAndCompletesOutboundTask`：真实启动 `ShuttleSimulator` + `DeviceTcpServer` + `WcsEngine`，穿梭车在充电桩充至 `> 50%` 后收到新出库任务，经真实 TCP `StopCharging` 停止充电、离桩取货并完成出库，同时验证空闲期间按 `StatusReportIntervalSeconds` 持续刷新 `DeviceStateStore.UpdatedAt` 与待机耗电。

- [ ] **Step 2: 运行新增测试确认失败**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~IdleCharge_|FullyQualifiedName~ChargingShuttle_|FullyQualifiedName~RealTcp_ChargingShuttleExceedsInterruptibleThreshold"
```
Expected: FAIL（`PreemptRequested`、空闲计时与安全抢占闭环尚未实现）。

- [ ] **Step 3: 实现 `TaskExecutionContext` 与 `WcsEngine` 完整闭环**

1. 在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs` 的 `TaskExecutionContext` 新增：
   ```csharp
   /// <summary>标记闲时补电任务已收到业务任务抢占请求，到达安全打断点后立即取消并释放穿梭车。</summary>
   public bool PreemptRequested { get; set; }

   /// <summary>抢占取消原因码（如 PREEMPTED_BY_TASK）。</summary>
   public string? PreemptReason { get; set; }
   ```

2. 在 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` 中：
   - 新增字段 `private readonly Dictionary<string, DateTimeOffset> _shuttleIdleSince = new(StringComparer.OrdinalIgnoreCase);`（在布局重载、设备复位与停机时清理对应记录）。
   - 新增辅助判定方法：
     ```csharp
     private static bool IsShuttleReadyForStageDispatch(DeviceRuntimeState state) =>
         state.State is DeviceRunState.Idle or DeviceRunState.Charging;

     /// <summary>判断闲时补电任务是否已进入提升机跨层提交阶段（必须等穿梭车完成出梯后才允许打断）。</summary>
     private static bool IsCommittedToHoistRide(TaskExecutionContext ctx) =>
         ctx.CurrentStage is ShuttleExitHoistStage
         || (ctx.CurrentStage is HoistTransferStage
             && ctx.HoistSubState is HoistTransferSubState.EnteringHoist
                 or HoistTransferSubState.WaitingLiftAcquire
                 or HoistTransferSubState.MovingLift
                 or HoistTransferSubState.ExitingHoist);

     /// <summary>判断是否处于可立即取消闲时补电的安全打断点（无在途步骤且未处于提升机跨层提交阶段）。</summary>
     private static bool CanCancelIdleChargeNow(TaskExecutionContext ctx) =>
         ctx.TaskType == TransferTaskType.IdleCharge
         && !ctx.HasAnyInFlight
         && !IsCommittedToHoistRide(ctx);
     ```
   - 新增 `UpdateShuttleIdleTimers(WcsGridTopology topology, IReadOnlySet<string> busyShuttles, IReadOnlySet<string> activeChargeShuttles, DateTimeOffset now)`（在每轮 `EvaluateBatteryPoliciesAsync` 开始时刷新）：
     - 对 `topology.GetShuttles()` 每台车：若 `IsConnected && HasReported && Position is GridCoord pos && State == DeviceRunState.Idle && !InHoist && !IsLoaded && !topology.IsChargingStation(pos) && !busyShuttles.Contains(id) && !activeChargeShuttles.Contains(id)`，则 `_shuttleIdleSince.TryAdd(id, now)`；否则 `_shuttleIdleSince.Remove(id)`。
   - **重要**：在 `HandleStatusReportedAsync`（第 457 行）中将 `c.TaskType != TransferTaskType.Charge` 更新为 `c.TaskType is not (TransferTaskType.Charge or TransferTaskType.IdleCharge)`；在 `CompleteActiveTaskAsync`（第 2444 行）同样支持 `TransferTaskType.Charge or TransferTaskType.IdleCharge` 抵达充电桩后申请 `ChargingStation` 锁；在 `SuppressAutoBatteryTask` 与 `ClearResolvedBatterySuppressions`（第 2610–2653 行）兼容 `IdleCharge`（`IdleCharge` 失败抑制在电量 `>= IdleChargeTriggerThreshold` 或抵达桩位时解除）。
   - **核心抢占取消方法 `CancelIdleChargeTaskAsync(TaskExecutionContext ctx, string reason, CancellationToken ct)`**：
     ```csharp
     private async Task CancelIdleChargeTaskAsync(TaskExecutionContext ctx, string reason, CancellationToken ct)
     {
         _activeTasks.Remove(ctx.TaskId);
         Volatile.Write(ref _activeTaskCount, _activeTasks.Count);
         _notifiedLowBatteryTasks.Remove(ctx.TaskNo);
         _shuttleIdleSince.Remove(ctx.AssignedShuttleId);

         var st = _stateStore.TryGet(ctx.AssignedShuttleId);
         var keepCoord = st is { InHoist: false, State: not (DeviceRunState.Fault or DeviceRunState.Offline) }
             ? st.Position
             : null;

         if (keepCoord.HasValue)
             _reservations.ReleaseUnusedWindow(ctx.AssignedShuttleId, keepCoord.Value);

         if (ctx.CurrentStage is HoistTransferStage hoist)
         {
             _reservations.ReleaseHoistShaft(hoist.HoistId, expectedTaskId: ctx.TaskId);
             _reservations.ReleaseHoistTransfer(
                 hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, keepCoord);
         }

         _reservations.ReleaseChargingStationsForDevice(ctx.AssignedShuttleId);

         using (var scope = _scopeFactory.CreateScope())
         {
             var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
             var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
             var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
             if (task is not null && task.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing)
             {
                 task.Cancel(reason);
                 await uow.SaveChangesAsync(ct);
             }
         }

         await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
             ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Cancelled,
             reason, _timeProvider.GetUtcNow().UtcDateTime), ct);
         _logger.LogInformation("穿梭车 {DeviceId} 的闲时补电任务 {TaskNo} 已被业务任务打断取消（{Reason}）",
             ctx.AssignedShuttleId, ctx.TaskNo, reason);
     }
     ```
   - **改造 `AdvanceTaskAsync`（第 843–896 行）**：
     - 循环顶部检查：若 `ctx.TaskType == TransferTaskType.IdleCharge && ctx.PreemptRequested`：
       - 若 `CanCancelIdleChargeNow(ctx)`：直接 `await CancelIdleChargeTaskAsync(ctx, ctx.PreemptReason ?? "PREEMPTED_BY_TASK", ct); _clientManager.PostWakeup("IdleChargePreempted"); return;`；
       - 若 `!IsCommittedToHoistRide(ctx)`（说明处于 `ShuttleMoveStage` 或 `HoistTransferStage.ApproachingAndCallingLift` 且仍有在途步）：**直接 `return;`**（不再下发新格移动、不再呼梯、严禁进入 `EnteringHoist`，静待当前在途步完成回调后再立即触发上述取消逻辑！）；
       - 若 `IsCommittedToHoistRide(ctx)`：继续正常推进 `HoistTransferStage` / `ShuttleExitHoistStage` 直至出梯完成（`ctx.CurrentStage` 置空、`HasAnyInFlight == false`），下一轮循环顶部立即命中 `CanCancelIdleChargeNow(ctx)` 取消并唤醒派单！
   - **改造 `ProcessHoistTransferStageAsync`（第 1103、1173、1177 行）**：
     - 将 `WaitingHoistAcquire` 中的 `shuttleState.State != DeviceRunState.Idle` 改为 `!IsShuttleReadyForStageDispatch(shuttleState)`；
     - 将 `ApproachingAndCallingLift` 中的 `shuttleState.State == DeviceRunState.Idle` 两处改为 `IsShuttleReadyForStageDispatch(shuttleState)`，防止充电中穿梭车被跨层任务选中后因 `StopCharging` 回报尚未抵达而卡死。
   - **改造 `DispatchQueuedTasksAsync`（第 2093–2279 行）**：
     - 构造 `queuedIdleChargeTasksByShuttle`（从 `queued` 中筛选 `Type == TransferTaskType.IdleCharge` 的排队任务）与 `activeIdleChargeByShuttle`（从 `_activeTasks.Values` 中筛选 `TaskType == TransferTaskType.IdleCharge` 的执行中任务），合并生成 `preemptableIdleChargeTasksByShuttle` 与 `deferredIdleChargeShuttles`（`!CanCancelIdleChargeNow(ctx)` 的车）。
     - 更新 `hasAnyHealthyShuttle`：包含 `EvaluateWorkEligibility(st, policy) != ShuttleWorkEligibility.Unavailable` 或位于 `preemptableIdleChargeTasksByShuttle` 的健康车。
     - 当选中业务任务 `task`（非 `Charge`/`IdleCharge`/`LeaveCharger`）调用 `_orchestrator.SelectShuttleCandidateForTask(...)` 返回 `selection` 后：
       - **Case `ShuttleSelectionTier.IdleChargeEnRoute`**：
         - 若命中的是**排队中** `IdleCharge` 任务：直接从 DB `idleTask.Cancel("PREEMPTED_BY_TASK")`、`SaveChangesAsync`、通知 `TaskTerminalEvent(Cancelled)`，并继续在同一轮把当前业务任务派给 `selection.ShuttleId`！
         - 若命中的是**执行中** `IdleCharge` 上下文 `idleCtx`：
           - 设置 `idleCtx.PreemptRequested = true; idleCtx.PreemptReason = "PREEMPTED_BY_TASK";`
           - 若 `CanCancelIdleChargeNow(idleCtx)`：立即调用 `await CancelIdleChargeTaskAsync(idleCtx, "PREEMPTED_BY_TASK", ct)` 并从 `busyShuttles` 移除 `selection.ShuttleId`，随后直接在同一轮把当前业务任务派给 `selection.ShuttleId`！
           - 若 `!CanCancelIdleChargeNow(idleCtx)`（正在 1 格移动在途或正在乘提升机跨层）：保持当前业务任务为 `Queued` 并 `continue`（等待 `idleCtx` 到达安全打断点自动取消并 `PostWakeup("IdleChargePreempted")` 触发派单）；同时将该车标记为已被本轮预定抢占，避免同轮重复抢占。
       - **Case `ShuttleSelectionTier.InterruptibleCharging`**：
         - 构建 `stages` 成功后，调用 `await _clientManager.SendStopChargingAsync(shuttleId, ct)`（先停止模拟器充电），释放 `_reservations.ReleaseChargingStationsForDevice(shuttleId)`，清除 `_shuttleIdleSince.Remove(shuttleId)`，`task.Start()` 并立即推进 `AdvanceTaskAsync`！
     - 任何任务启动时，统一清除 `_shuttleIdleSince.Remove(shuttleId)`。
   - **改造 `EvaluateBatteryPoliciesAsync`（第 2281–2378 行）**：
     - `activeChargeShuttles` 与 `reservedChargeTargetCoords` 同步涵盖 `TransferTaskType.IdleCharge`；
     - 计算 `hasQueuedBusinessTasks = queuedTasks.Any(t => !t.WaitingForClearance && t.Type is not (TransferTaskType.Charge or TransferTaskType.IdleCharge or TransferTaskType.LeaveCharger))`；
     - 调用 `UpdateShuttleIdleTimers(topology, busyShuttles, activeChargeShuttles, _timeProvider.GetUtcNow())`；
     - 将 `_shuttleIdleSince`、`_timeProvider.GetUtcNow()` 与 `hasQueuedBusinessTasks` 传入 `_batteryScheduler.EvaluateShuttles(...)`；
     - 新增处理 `case CreateIdleChargeTaskAction idleCharge:`：生成 `ICH-{utcNow:HHmmss}-{guid6}`（`TransferTaskType.IdleCharge`、`Priority = idleCharge.Priority`、`orderNo: idleCharge.DeviceId`）持久化并唤醒。

- [ ] **Step 4: 运行全部 WCS 单元测试与真实 TCP E2E 测试验证通过**

Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\tests\WcsDemo.Wcs.Tests\WcsDemo.Wcs.Tests.csproj
```
Expected: 全部 PASS（0 失败，0 跳过）。

- [ ] **Step 5: 提交 Task 5 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs WcsDemoSolution/tests/WcsDemo.Wcs.Tests
git commit -m "feat(wcs): implement idle-charge preemption with hoist-exit wait and interruptible charging takeover"
```

---

### Task 6: 前端配置弹窗、在库容器批次筛选、大屏展示与周期上报防刷

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts:7-16`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts:105-156`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts:40-65`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/utils/formatters.ts:199-216`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts:95-171`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/api/inventory.ts:5-23`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue:21-63,131-172`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/ChargingPolicyDialog.vue:29-170`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue:31-85,254-303`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue:59-65,430-487,719-825,933-969`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/businessApis.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts`（若路径不同以现有 store 测试文件为准，或新建）
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/__tests__/SettingsDialogs.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LiveMonitorView.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts`

**Interfaces:**
- Consumes from Task 3:
  - `GET /api/v1/inventory/containers?sku=&status=&batchNo=` 返回含 `batchNo` 与 `inboundAt` 的 `ContainerViewDto`
  - `PUT /api/v1/locations/{id}` 支持可选 `batchNo`
  - `GET/PUT /api/v1/settings/charging-policies` 含 `chargeInterruptibleThreshold`、`idleChargeTriggerThreshold`、`idleChargeDelayMinutes`
  - `GET/PUT /api/v1/settings/simulation` 含 `standbyBatteryDrainPerMinute`
  - SignalR `TransferTaskType` 新增 `'IdleCharge'`，`TransferTaskStatus` 新增 `'Cancelled'`

- [ ] **Step 1: 编写/更新失败的前端 Vitest 单测**

1. 在 `src/api/__tests__/businessApis.spec.ts` 断言 `listContainersApi({ sku: 'SKU-1', batchNo: '20261208' })` 正确传递 `batchNo` 查询参数；更新所有 `ContainerViewDto` mock 补齐 `batchNo` 与 `inboundAt`。
2. 在 `src/components/devices/__tests__/SettingsDialogs.spec.ts` 新增断言：
   - `SimulationSettingsDialog` 加载并提交 `standbyBatteryDrainPerMinute`（默认 `1`）；
   - `ChargingPolicyDialog` 加载并提交 `chargeInterruptibleThreshold`（`50`）、`idleChargeTriggerThreshold`（`70`）、`idleChargeDelayMinutes`（`10`），当不满足 `紧急 ≤ 低电量 < 可打断 < 闲时补电 ≤ 目标电量` 时阻断提交并提示警告。
3. 在 `src/views/__tests__/InventoryView.spec.ts` 新增测试：
   - 表格展示「批次」与「入库时间」列；
   - 输入/选择批次后点击「查询」调用 `listContainersApi` 携带 `batchNo`。
4. 新增/更新 `deviceStore` 测试：
   - 同一故障设备连续收到 3 次 5s 周期 `DeviceStatusChanged(state='Fault')` 时，`updatedAt` 每次都刷新，但 `alerts` 只记录 1 条故障告警；
   - 同一空闲低电量车连续收到 3 次周期 `DeviceStatusChanged` 时，`updatedAt` 每次刷新，但 `alerts` 只记录 1 条低电量预警；从低电量充电恢复再跌破时才再次记录。
5. 更新 `LiveMonitorView.spec.ts` 与 `OrdersViews.spec.ts` 中的 `ContainerViewDto` 测试夹具补齐 `batchNo` / `inboundAt`，并验证 `LiveMonitorView` 展示选中设备的「最近上报」时间与选中库位的「批次」「入库时间」。

- [ ] **Step 2: 运行前端 Vitest 与 TypeCheck 确认失败**

Run:
```powershell
Set-Location WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run test }
```
Expected: FAIL（新增字段、校验逻辑与去重逻辑尚未实现）。

- [ ] **Step 3: 实现前端类型、Store、API 与页面改造**

1. 类型与格式化：
   - `src/types/realtime.ts`：`TransferTaskType` 新增 `'IdleCharge'`；`TransferTaskStatus` 新增 `'Cancelled'`。
   - `src/utils/formatters.ts`：`TASK_TYPE_META` 新增 `IdleCharge: { label: '闲时补电', type: 'info' }`；`TASK_STATUS_META` 新增 `Cancelled: { label: '已取消', type: 'info' }`。
   - `src/types/wcs.ts`：`ChargingPolicyDto` & `UpdateChargingPolicyRequest` 新增 `chargeInterruptibleThreshold: number`、`idleChargeTriggerThreshold: number`、`idleChargeDelayMinutes: number`；`SimulationSettingDto` & `UpdateSimulationSettingRequest` 新增 `standbyBatteryDrainPerMinute: number`。
   - `src/types/wms.ts`：`ContainerViewDto` 新增 `batchNo: string`、`inboundAt: string`；`UpdateLocationManualRequest` 新增 `batchNo?: string | null`。
2. `src/stores/devices.ts` 周期上报防告警刷屏：
   - 在 `applyDeviceStatusChanged(ev)` 中先保存 `const prev = idx >= 0 ? devices.value[idx] : undefined`；
   - 故障告警改为仅当 `ev.state === 'Fault' && prev?.state !== 'Fault'` 触发；
   - 低电量预警改为仅当满足低电量条件且先前未处于该预警态（`!prev || prev.chargingState === 'Charging' || prev.batteryLevel === null || prev.batteryLevel > lowBatteryThreshold.value`）时触发。
3. `src/components/devices/SimulationSettingsDialog.vue`：
   - `form` 默认 `statusReportIntervalSeconds: 5`、`standbyBatteryDrainPerMinute: 1`；
   - `loadSetting` 映射 `standbyBatteryDrainPerMinute: data.standbyBatteryDrainPerMinute ?? 1`；
   - 在「耗电与充电模型」区域新增 `<el-form-item label="空闲待机耗电 (%/min)"><el-input-number v-model="form.standbyBatteryDrainPerMinute" :min="0" :max="20" :step="0.1" :precision="2" /></el-form-item>`。
4. `src/components/devices/ChargingPolicyDialog.vue`：
   - `form` 新增 `chargeInterruptibleThreshold: 50`、`idleChargeTriggerThreshold: 70`、`idleChargeDelayMinutes: 10`；
   - `applyPolicyForScope` 与 `handleSave` 映射上述 3 字段；
   - 客户端校验更新为：
     ```ts
     if (
       !(
         form.criticalBatteryThreshold <= form.lowBatteryThreshold &&
         form.lowBatteryThreshold < form.chargeInterruptibleThreshold &&
         form.chargeInterruptibleThreshold < form.idleChargeTriggerThreshold &&
         form.idleChargeTriggerThreshold <= form.targetChargeLevel
       )
     ) {
       ElMessage.warning('阈值必须满足：紧急电量 ≤ 低电量阈值 < 充电可打断电量 < 闲时补电电量 ≤ 目标电量')
       return
     }
     ```
   - 表单新增 3 项输入控件：「充电可打断电量 (%)」、「闲时补电触发电量 (%)」、「闲时补电空闲时长 (min)」（`:min="0" :max="1440" :step="1"`，提示 0 表示空闲后立即触发）。
5. `src/api/inventory.ts` & `src/views/InventoryView.vue`：
   - `ListContainersQuery` 新增 `batchNo?: string | null`，`listContainersApi` 裁剪透传 `params.batchNo`；
   - `InventoryView.vue` 的 `containerFilter` 新增 `batchNo: ''`，工具栏新增批次筛选控件（`<el-date-picker v-model="containerFilter.batchNo" type="date" value-format="YYYYMMDD" format="YYYY-MM-DD" editable clearable placeholder="按入库批次(年月日)" style="width: 185px" />`），表格新增「批次（`prop="batchNo"`）」与「入库时间（`formatDateTime(row.inboundAt)`）」两列。
6. `src/views/LiveMonitorView.vue`：
   - 选中设备详情面板新增「最近上报」展示（`formatDateTime(selectedDevice.updatedAt)`）；
   - 选中库位详情面板补充展示 `selectedContainer.batchNo` 与 `formatDateTime(selectedContainer.inboundAt)`；
   - 人工编辑库位弹窗 `locationForm` 新增可选「批次（YYYYMMDD）」输入框并提交 `batchNo`。

- [ ] **Step 4: 运行前端 TypeCheck、Lint、Vitest 与 Build 全量验证**

Run:
```powershell
Set-Location WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 0 类型错误、0 Lint 错误、全部 Vitest 用例 PASS、生产构建成功。

- [ ] **Step 5: 提交 Task 6 变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web
git commit -m "feat(web): add standby drain, idle/interruptible charging settings, batch filter and alert dedup"
```

---

### Task 7: 全量回归验证与进度文档同步

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`

- [ ] **Step 1: 执行全量后端编译与测试（含 EF 模型一致性与真实 TCP E2E）**

Run:
```powershell
dotnet build WcsDemoSolution\WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Run (`BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution\WcsDemoSolution.slnx --no-build
```
Expected: 0 编译警告、0 错误，全量离线测试 100% PASS（真实 MySQL 集成测试若本机无 Docker 按既有策略跳过）。

- [ ] **Step 2: 校验 EF Core 无未生成模型变更**

Run (`BypassSandbox: true`):
```powershell
dotnet ef migrations has-pending-model-changes --project WcsDemoSolution\src\WcsDemo.Infrastructure\WcsDemo.Infrastructure.csproj --startup-project WcsDemoSolution\src\WcsDemoWebApi\WcsDemoWebApi.csproj --no-build
```
Expected: 退出码 0（No changes have been made to the model since the last migration）。

- [ ] **Step 3: 复核前端全量校验**

Run:
```powershell
Set-Location WcsDemoSolution\src\WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 全部 PASS。

- [ ] **Step 4: 同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`**

记录阶段 11（穿梭车待机耗电、周期上报修复、闲时补电与可打断充电策略、库存批次与出库 FIFO）交付摘要、测试总数与关键裁决（含第 4 个迁移 `AddStandbyDrainIdleChargingAndContainerBatch`）。

- [ ] **Step 5: 提交收尾文档变更**

```powershell
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: update progress and CLAUDE.md after shuttle battery, reporting and inventory FIFO delivery"
```
