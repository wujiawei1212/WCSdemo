# 阶段 5：WCS 引擎 + 路径预约 + 设备驱动 + SignalR 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 实现完整的 `WcsDemo.Wcs` 调度模块（网格拓扑与设备状态存储、空间预约与相向避让、BFS 避障寻路与 60 秒超时改道、多提升机调度、全 7 类任务编排与分段下发、每设备独立 TCP 驱动与 3 秒/9 秒心跳自动重连、低电量自动充电与充满离桩、WCS 重启/布局重载恢复），并通过 `WcsDemoWebApi` 暴露 SignalR `/hubs/monitor` 实时推送、设备控制/清故障/预约视图 API、失败任务重发 API 与 WCS 健康检查，跑通与真实 `WcsDemo.DeviceSimulator` 的端到端闭环。

**Architecture:**
- `WcsDemo.Domain` 保持零依赖，仅新增 `IWcsMonitorNotifier` 及 8 个实时事件通知方法（7 个事件载荷记录，供 WCS/WMS 解耦推送 SignalR 事件）、`MoveOrder.Restart()`（使移库/清障/恢复任务失败重发后能再次完成）与 `ITaskStepRepository.GetByIdAsync`。
- `WcsDemo.Wcs` 仅依赖 `WcsDemo.Domain`、`WcsDemo.Contracts` 与 `Microsoft.Extensions.*` 10.0.1 抽象包（零 EF Core / SignalR / Wms 依赖）；采用 `WcsEngine : BackgroundService` 单调度循环消费统一的 `Channel<DeviceChannelEvent>`，避免多任务并发抢占设备与 `WcsDbContext` 线程冲突；每次数据库持久化通过 `IServiceScopeFactory` 创建独立作用域、仅在内存保存实体 Id 与会话状态；注入 `TimeProvider`（默认 `TimeProvider.System`）使 60 秒改道、30 秒步骤超时与 9 秒心跳断线测试毫秒级确定性运行。
- `WcsDemo.Wms` 仅在 `RelocationService` 构造函数末尾增加可选参数 `IWcsMonitorNotifier? monitorNotifier = null`（保持既有 68 个 WMS 单测零改动编译通过），生成清障/恢复任务时推送 `RelocationCreated`。
- `WcsDemoWebApi` 组装 `AddWcsEngine`、`AddSignalR`、`SignalRMonitorNotifier`、`MonitorHub`（`/hubs/monitor`，支持 JWT `?access_token=`）、`DevicesController`、扩展 `TasksController`（`POST /{id:long}/requeue`）与 `LayoutsController`（发布/回滚触发引擎重载与 `LayoutPublished` 推送）以及 `WcsHealthCheck`。

**Tech Stack:** .NET 10、ASP.NET Core Web API & SignalR（内置）、`Microsoft.Extensions.Hosting.Abstractions` / `Logging.Abstractions` / `Options.ConfigurationExtensions` / `DependencyInjection.Abstractions` 10.0.1、`Microsoft.AspNetCore.SignalR.Client` 10.0.1（仅 WebApi 测试）、xUnit 2.9.3、EF Core InMemory 9.0.23（仅测试）、`WcsDemo.DeviceSimulator`（WCS 与 WebApi 真实 TCP 端到端集成测试）。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 3、4.2–4.3、5.1–5.5、5.8.1–5.8.7、7.4、8.3–8.4、9、11）

## Global Constraints

- 目标框架 `net10.0`；`WcsDemo.Domain` 与 `WcsDemo.Contracts` 零包依赖、零项目依赖；依赖只指向内侧：`Infrastructure → Domain`、`Wms → Domain`、`Wcs → Domain + Contracts`、`WebApi → Wms + Wcs + Infrastructure`、`DeviceSimulator → Contracts`。
- 本阶段**不修改任何数据库表结构与 EF Core 迁移**（保留 EF Core `9.0.23` + Pomelo `9.0.0`、`IdentityTables` 迁移无漂移）。
- 协议信封强制规范：WCS 发送 `TaskRequest` / `ClearFault` / `StatusQuery` 时统一使用 `CorrelationId` 关联；模拟器广播的 `Heartbeat` 报文 `DeviceId` 固定为 `"SIMULATOR"`，WCS 驱动按 TCP 连接保活，不校验心跳 `DeviceId`。
- 端口与连接模型：布局校验确保每台设备独立端口，WCS 为每台设备建立 1 条独立 TCP 长连接（`TcpDeviceConnection`），状态与任务事件按连接隔离。
- 响应与错误规范：所有新增 API 前缀 `/api/v1/...`，正常返回统一使用 `ApiResponse<T>`；异常统一由 `GlobalExceptionHandler` 输出 RFC 7807 `ProblemDetails`（`DomainException` → 400，`KeyNotFoundException` → 404，`InvalidOperationException` → 409，`UnauthorizedAccessException` → 401）。
- 文档、代码注释与 Git 提交信息统一使用中文；日期格式 `YYYY年MM月DD日`。
- Windows / PowerShell 5.1 与沙箱规则：
  - 默认 Shell 为 PowerShell 5.1，**禁止使用 `&&`**，串联命令使用 `; if ($LASTEXITCODE -eq 0) { ... }`。
  - 沙箱内 `dotnet build` 必须附加 `-p:UseSharedCompilation=false -m:1`。
  - `dotnet test`（涉及 `vstest` 与 TCP 回环监听）在沙箱外执行（`BypassSandbox: true`）；`dotnet ef` 校验先全量 build 再加 `--no-build` 执行。

---

## 本阶段范围、技术债消化与关键架构裁决

### 纳入范围
- **Domain 与 WMS 最小扩展**：`IWcsMonitorNotifier` 事件接口（8 个通知方法 / 7 个事件载荷记录）、`MoveOrder.Restart()`、`ITaskStepRepository.GetByIdAsync`、`RelocationService` 清障/恢复推送钩子。
- **WCS 核心引擎（`WcsDemo.Wcs`）**：
  - `WcsOptions`、`WcsGridTopology`（网格单元、联通、井道口、充电桩、缓冲位、库位/缓冲位/充电桩编码解析、离桩待命格选择）、`DeviceStateStore`（线程安全运行时设备状态、枚举映射与脏快照追踪）。
  - `SpaceReservationManager`（`Cell`、`ChargingStation`、`Buffer`、`HoistAccess`、`HoistCabin`、`HoistShaft` 六类资源线程安全预约；`当前格 + 前方 2 格` 滑动窗口；禁止相向方向冲突；提升机换层原子预留）、`RoutePlanner`（同层 BFS 避障寻路：载货避开有货/锁定/预留库位与有货缓冲位、所有车避开充电中桩位、优先无冲突路径）、`HoistScheduler`（多提升机空闲优先 + 车到井道口 BFS 距离 + 层差评分）。
  - `DeviceClientManager` & `TcpDeviceConnection`（每设备独立 TCP 连接、4 字节大端长度前缀帧、3 秒心跳与 9 秒无帧超时重连、`CorrelationId` 关联与全异步发送）。
  - `TransferTaskOrchestrator`（入库、出库、移库、清障、恢复、充电、离桩 7 类任务拆解与重启重规划）与 `BatteryChargeScheduler`（低电量派单门禁、空闲低电量自动生成 `Charge`、充满 `FullyCharged` 自动生成 `LeaveCharger` 与无待命格原地等待重试）。
  - `WcsEngine` & `WcsControlService`（单调度循环消费 `Channel<DeviceChannelEvent>`、分段预约下发、60 秒等待超时释放未用预约并改道/告警、30 秒步骤超时、故障/离线释放预约、调用 `ITaskCompletionCallback`、定期持久化 `DeviceStateSnapshot`、失败任务重发 `RequeueTaskAsync`）。
- **WebApi 与 SignalR**：`/hubs/monitor`（`MonitorHub`、`SignalRMonitorNotifier`、JWT `?access_token=`）、`DevicesController`（设备列表/详情/清故障/主动查询状态/空间预约视图）、`TasksController` 失败重发端点、`LayoutsController` 发布/回滚触发引擎重载与 `LayoutPublished`、`/health` 增加 `WcsHealthCheck`。

### 本阶段消化的 `progress.md` 技术债
1. 驱动关联键统一使用 `CorrelationId`、每台设备独立 TCP 连接（阶段 2/3.5 确认项）。
2. 调度器接入 `ITaskCompletionCallback`（由阶段 4 `WmsTaskCompletionCallback` 实现）。
3. **行版本/乐观锁评估**：`WcsEngine` 采用单调度循环串行读写 `TransferTasks`/`TaskSteps`，`WcsControlService.RequeueTaskAsync` 仅操作已终止的 `Failed` 任务且通过通道触发引擎；因此阶段 5 单体架构下无需在数据库表增加 `RowVersion` 列（留待演进独立多 Worker 进程时再引入）。
4. **`ContainerStatus.InTransit` 启用评估**：阶段 4 已通过 `LocationStatus.Reserved` 阻止出库/移库/清障期间的重复分配，且 `WmsTaskCompletionCallback` 校验容器处于 `InStock` 后再完成 `Ship`/`MoveTo`/`StageTo`；为避免破坏阶段 4 单据回调契约，本阶段保持 `LocationStatus.Reserved` 锁位机制、`InTransit` 继续保留为未来在途精细态。
5. 补齐 `TaskRepositoryTests` 中 `TaskEvents` 排序未断言技术债。

### 明确延后项
- 同层多行订单共享前置阻挡时主任务间显式等待链（当前通过 `SpaceReservationManager` 物理/窗口避让与 `WaitingForClearance` 各自清障完再执行保证不碰撞）。
- 前端监控大屏、设备管理页与任务中心 UI → **阶段 6 / 7**。
- 真实 MySQL Testcontainers 集成测试、启动自动迁移、Docker Compose 与 CI → **阶段 8**。

### 关键防坑设计裁决
1. **`Charge` 任务到达充电桩即完成**：穿梭车停靠充电桩后由模拟器在 0.5%/s 速率下充电（从 20% 到 90% 约 140 秒），若将整个充电等待期作为 `TaskStep` 会触发 30 秒步骤超时；因此 `Charge` 任务只负责「移动到桩位（到达后完成）」，到达后由 `SpaceReservationManager` 保持 `ChargingStation(layer)` 与物理格占用，收到 `FullyCharged` 后再由 `BatteryChargeScheduler` 生成 `LeaveCharger` 离开桩位。
2. **充电/离桩内部任务归属标记**：`TransferTask` 表不增加新列，内部 `Charge` / `LeaveCharger` 任务将所属穿梭车 `DeviceId` 存入 `TransferTask.OrderNo`（`WmsTaskCompletionCallback` 已忽略此两类任务），重启后也能准确识别任务归属车并保持 `ChargingStation` 占用。
3. **`MoveOrder.Restart()` 闭环**：移库/清障/恢复任务失败时 `WmsTaskCompletionCallback.OnTaskFailedAsync` 会把对应 `MoveOrder` 置为 `Failed`；在 `RequeueTaskAsync` 退回任务为 `Queued` 时同步调用 `moveOrder.Restart()` 恢复为 `Executing`；同时禁止对 `ORDER_CANCELLED` 任务重发，对 `RESTORE_BLOCKED` 校验原库位仍为 `Free` 并重新 `Lock()`。
4. **`TaskStep` 状态机与模拟器报文对齐**：`DeviceSimulator` 受理时发送 `TaskAccepted` 后直接发 `StatusReport(Busy)`，无独立 `TaskRunning` 报文；因此 WCS 收到 `TaskAccepted` 时依次调用 `step.Accept()` 与 `step.Start()`，保证步骤处于 `Running` 状态并在完成后正常 `Complete()`。
5. **空闲穿梭车物理占用不释放**：正常空闲或充电中的穿梭车始终保留其当前格的 `ReservationKind.Physical` 占用，避免其他车直接撞上停泊车；仅当设备进入 `Fault` 或 `Offline` 时释放其全部预约并在人工清故障/上线后重新登记物理格。
6. **`ExitHoist` 参数精确语义**：`ShuttleSimulator.PlanExitHoist(args)` 要求 `row` 与 `column` 为目标层网格坐标，WCS 在 `ShuttleExitHoistStage` 中下发目标层井道口 `(hoistRow, hoistCol)`（距离 0 格，即时离轿厢），随后由下一阶段的 `ShuttleMoveStage` 逐格通过 `SpaceReservationManager` 窗口推进，防止离轿厢时越过未预约格。
7. **改道次数超限策略可配**：`WcsOptions.FailTaskWhenRerouteLimitExceeded` 默认 `false`（符合设计 5.8.7：改道失败或超限告警挂起，下个周期重试，默认不自动失败），测试/运维可通过配置开启自动失败。
8. **既有 WebApi 集成测试零干扰**：`WcsOptions.Enabled` 在 `WcsWebApiFactory` 默认为 `false`（通过可选构造参数 `bool enableWcsEngine = false` 按需开启），避免阶段 4 的 20 个 WebApi 测试在未启动模拟器的情况下启动后台 TCP 轮询。
9. **SignalR JWT 认证支持**：WebSocket 握手无法使用自定义请求头，需在 `Program.cs` 的 `JwtBearerEvents.OnMessageReceived` 中针对 `/hubs/monitor` 从 `Request.Query["access_token"]` 提取令牌。
10. **确定性时间抽象**：`WcsEngine`、`TcpDeviceConnection`、`DeviceClientManager`、`SpaceReservationManager` 全部使用 `TimeProvider`（默认 `TimeProvider.System`），使 60 秒改道、30 秒超时与 9 秒心跳单测可在内存中瞬间精准触发。

---

## 文件结构

**修改（现有文件）**
- `src/WcsDemo.Domain/Wms/MoveOrder.cs` — 新增 `Restart()`（`Failed → Executing`）
- `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs` — `ITaskStepRepository` 新增 `GetByIdAsync`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs` — 实现 `TaskStepRepository.GetByIdAsync`
- `src/WcsDemo.Wms/Services/RelocationService.cs` — 构造函数末尾增加可选 `IWcsMonitorNotifier? monitorNotifier = null`，生成清障/恢复任务时发送 `RelocationCreatedEvent`
- `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs` — 使用 `TryAddSingleton<IWcsMonitorNotifier, NullWcsMonitorNotifier>()`
- `src/WcsDemo.Wcs/WcsDemo.Wcs.csproj` — 引入 `Microsoft.Extensions.Hosting.Abstractions`、`Logging.Abstractions`、`Options.ConfigurationExtensions`、`DependencyInjection.Abstractions` `10.0.1`
- `src/WcsDemoWebApi/Program.cs` — 注册 `AddWcsEngine`、SignalR、JWT `/hubs/monitor` 查询参数令牌、`SignalRMonitorNotifier`、`WcsHealthCheck`、`MapHub<MonitorHub>("/hubs/monitor")`
- `src/WcsDemoWebApi/appsettings.json` — 仅追加 `Wcs` 配置节，保留既有连接串与日志配置
- `src/WcsDemoWebApi/Controllers/TasksController.cs` — 新增 `POST /api/v1/tasks/{id:long}/requeue`
- `src/WcsDemoWebApi/Controllers/LayoutsController.cs` — 发布/回滚布局后触发引擎重载并推送 `LayoutPublished`
- `tests/WcsDemo.Domain.Tests/MoveOrderTests.cs` — 补充 `Restart()` 单测
- `tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs` — 补充 `GetByIdAsync` 与 `TaskEvents` 排序断言
- `tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` — 补充 `RelocationCreatedEvent` 通知单测
- `tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj` — 引用 `WcsDemo.DeviceSimulator`、`WcsDemo.Infrastructure` 与 `Microsoft.EntityFrameworkCore.InMemory` `9.0.23`
- `tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj` — 引入 `Microsoft.AspNetCore.SignalR.Client` `10.0.1` 与 `WcsDemo.DeviceSimulator` 项目引用
- `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs` — 构造函数增加 `bool enableWcsEngine = false` 与可选配置覆盖

**新增（Domain）**
- `src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs` — 实时推送接口（8 个方法）、`NullWcsMonitorNotifier` 与 7 个事件载荷记录

**新增（Wcs）**
- `src/WcsDemo.Wcs/WcsOptions.cs` — WCS 配置项（含 `Enabled`、TCP 主机/超时/心跳/调度周期/充电检查参数）
- `src/WcsDemo.Wcs/WcsServiceCollectionExtensions.cs` — `AddWcsEngine(IConfiguration)`
- `src/WcsDemo.Wcs/Topology/WcsGridTopology.cs` — 内存网格拓扑、编码解析、邻接查询、待命格选择
- `src/WcsDemo.Wcs/State/DeviceStateStore.cs` — 线程安全设备运行时状态存储与脏快照管理
- `src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs` — 6 类空间资源键与预约条目
- `src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs` — 滑动窗口预约、禁止相向冲突、提升机原子预留、快照查询
- `src/WcsDemo.Wcs/Routing/RoutePlanner.cs` — 同层 BFS 避障寻路（载货/充电桩/优先无冲突绕行）
- `src/WcsDemo.Wcs/Routing/HoistScheduler.cs` — 多提升机选择策略（空闲优先 + BFS 距离 + 层差）
- `src/WcsDemo.Wcs/Drivers/DeviceChannelEvent.cs` — TCP 通道事件模型
- `src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs` — 设备驱动抽象接口
- `src/WcsDemo.Wcs/Drivers/TcpDeviceConnection.cs` — 单设备 TCP 长连接（读写循环、3s 心跳、9s 超时重连）
- `src/WcsDemo.Wcs/Drivers/DeviceClientManager.cs` — 按布局同步设备连接并路由指令
- `src/WcsDemo.Wcs/Engine/ExecutionStage.cs` — 6 种执行阶段、`MoveSession`、`TaskExecutionContext`
- `src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs` — 7 类任务编排拆解与重启恢复规划
- `src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs` — 低电量门禁、自动充电任务、充满离桩任务
- `src/WcsDemo.Wcs/Engine/IWcsEngineControl.cs` — 引擎内部控制契约（唤醒、重发、布局重载、状态视图）
- `src/WcsDemo.Wcs/Engine/IWcsControlService.cs` & `WcsControlService.cs` — 面向 API 的设备控制、预约视图与失败任务重发服务
- `src/WcsDemo.Wcs/Engine/WcsEngine.cs` — `BackgroundService` 单调度循环

**新增（WebApi）**
- `src/WcsDemoWebApi/Hubs/IMonitorHubClient.cs`、`MonitorHub.cs`、`SignalRMonitorNotifier.cs`
- `src/WcsDemoWebApi/Common/WcsHealthCheck.cs`
- `src/WcsDemoWebApi/Controllers/DevicesController.cs`

**新增（测试）**
- `tests/WcsDemo.Wcs.Tests/TestTimeProvider.cs`
- `tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs`
- `tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`
- `tests/WcsDemo.Wcs.Tests/DeviceClientManagerTests.cs`
- `tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`
- `tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- `tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`
- `tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs`

---

### Task 1: 领域事件契约、仓储补齐、移库重排与 WMS 通知钩子

**Files:**
- Create: `src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs`
- Modify: `src/WcsDemo.Domain/Wms/MoveOrder.cs`
- Modify: `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`
- Modify: `src/WcsDemo.Wms/Services/RelocationService.cs`
- Modify: `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`
- Test: `tests/WcsDemo.Domain.Tests/MoveOrderTests.cs`
- Test: `tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`
- Test: `tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`

**Interfaces:**
- Consumes: 现有 `MoveOrder`、`ITaskStepRepository`、`RelocationService`、`WmsServiceCollectionExtensions`
- Produces:
  - `IWcsMonitorNotifier`（`NotifyDeviceStatusChangedAsync`、`NotifyTaskProgressAsync`、`NotifyTaskCompletedAsync`、`NotifyTaskFailedAsync`、`NotifyLayoutPublishedAsync`、`NotifyTaskWaitingAsync`、`NotifyTaskReroutedAsync`、`NotifyRelocationCreatedAsync`）与 `NullWcsMonitorNotifier`
  - `MoveOrder.Restart()`
  - `ITaskStepRepository.GetByIdAsync(long id, CancellationToken cancellationToken = default)`
  - `RelocationService(..., IWcsMonitorNotifier? monitorNotifier = null)`

- [ ] **Step 1: 编写 Task 1 失败测试（MoveOrder.Restart、TaskStep.GetByIdAsync、TaskEvents 排序断言与 RelocationCreated 通知）**

在 `tests/WcsDemo.Domain.Tests/MoveOrderTests.cs` 末尾新增测试：

```csharp
    [Fact]
    public void Restart_FromFailed_TransitionsToExecuting()
    {
        var order = new MoveOrder("MV-0003");
        order.AddLine(10, 5, 7);
        order.Start();
        order.Fail();

        order.Restart();

        Assert.Equal(MoveOrderStatus.Executing, order.Status);
    }

    [Fact]
    public void Restart_FromNonFailed_Throws()
    {
        var order = new MoveOrder("MV-0004");
        order.AddLine(10, 5, 7);

        Assert.Throws<DomainException>(() => order.Restart());
    }
```

更新 `tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`（补齐 `GetByIdAsync` 测试与 `TaskEvents` 排序断言）：

```csharp
    [Fact]
    public async Task TaskSteps_GetByIdAsync_ReturnsMatchingStep()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TaskStepRepository(db);
        var step = new TaskStep(1, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null);
        await repository.AddAsync(step);
        await db.SaveChangesAsync();

        var loaded = await repository.GetByIdAsync(step.Id);

        Assert.NotNull(loaded);
        Assert.Equal(step.Id, loaded.Id);
        Assert.Equal("SHUTTLE-01", loaded.DeviceId);
    }

    [Fact]
    public async Task TaskEvents_ListByTask_OrdersByOccurredAt()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TaskEventRepository(db);
        var first = new TaskEvent(1, TaskEventType.ReservationWait, "等待预约");
        await repository.AddAsync(first);
        await Task.Delay(15);
        var second = new TaskEvent(1, TaskEventType.Reroute, "改道");
        await repository.AddAsync(second);
        await Task.Delay(15);
        var third = new TaskEvent(1, TaskEventType.Fault, "故障");
        await repository.AddAsync(third);
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(1);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, result.Select(x => x.Id));
        Assert.True(result[0].OccurredAt <= result[1].OccurredAt);
        Assert.True(result[1].OccurredAt <= result[2].OccurredAt);
    }
```

在 `tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` 末尾新增测试与记录器替身：

```csharp
    private sealed class RecordingMonitorNotifier : IWcsMonitorNotifier
    {
        public List<RelocationCreatedEvent> RelocationEvents { get; } = [];

        public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default)
        {
            RelocationEvents.Add(payload);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ScheduleClearanceAndRestore_EmitsRelocationCreatedNotifications()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var loc21 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc22 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var loc23 = (await ctx.Locations.GetByCodeAsync("R2-C03-L01"))!;
        var (item, _) = await SeedOccupiedAsync(ctx, loc21, "CTN-21");
        var (_, c22) = await SeedOccupiedAsync(ctx, loc22, "CTN-22", item);

        var notifier = new RecordingMonitorNotifier();
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var relocation = new RelocationService(
            ctx.MoveOrders, ctx.Containers, ctx.Locations, ctx.Layouts,
            ctx.Tasks, ctx.TaskEvents, ctx.OperationLogs, reachability, ctx.UnitOfWork, notifier);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks, ctx.InboundOrders, ctx.OutboundOrders, ctx.MoveOrders,
            ctx.Containers, ctx.Locations, ctx.Transactions, ctx.TaskEvents,
            ctx.OperationLogs, relocation, ctx.UnitOfWork);

        await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "operator-n");
        Assert.Contains(notifier.RelocationEvents, e => e.TaskType == TransferTaskType.Clearance);

        var parentTask = (await ctx.Tasks.ListAllAsync()).Single(t => t.Type == TransferTaskType.Move);
        var clrTask = Assert.Single(await ctx.Tasks.ListChildrenAsync(parentTask.Id));
        await callback.OnTaskCompletedAsync(clrTask.Id);
        await callback.OnTaskCompletedAsync(parentTask.Id);

        Assert.Contains(notifier.RelocationEvents, e => e.TaskType == TransferTaskType.Restore);
    }
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj --filter "FullyQualifiedName~MoveOrderTests"
```
Expected: FAIL（`MoveOrder` 未定义 `Restart`、`IWcsMonitorNotifier` 不存在）。

- [ ] **Step 3: 实现领域接口、MoveOrder.Restart、TaskStepRepository.GetByIdAsync 与 RelocationService 通知钩子**

创建 `src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs`：

```csharp
using WcsDemo.Domain.Layout;

namespace WcsDemo.Domain.Wcs;

/// <summary>设备状态变更实时事件。</summary>
public sealed record DeviceStatusChangedEvent(
    string DeviceId,
    DeviceKind Kind,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    int? Row,
    int? Column,
    int? Layer,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTime UpdatedAt);

/// <summary>任务步骤推进实时事件。</summary>
public sealed record TaskProgressEvent(
    long TaskId,
    string TaskNo,
    TransferTaskType TaskType,
    TransferTaskStatus TaskStatus,
    long StepId,
    string DeviceId,
    string Command,
    TaskStepStatus StepStatus,
    int SegmentIndex,
    DateTime OccurredAt);

/// <summary>任务终态实时事件（完成或失败）。</summary>
public sealed record TaskTerminalEvent(
    long TaskId,
    string TaskNo,
    TransferTaskType TaskType,
    TransferTaskStatus Status,
    string? ErrorCode,
    DateTime OccurredAt);

/// <summary>布局发布或回滚实时事件。</summary>
public sealed record LayoutPublishedEvent(
    long WarehouseId,
    int VersionNumber,
    DateTime PublishedAt);

/// <summary>任务等待空间预约实时事件。</summary>
public sealed record TaskWaitingEvent(
    long TaskId,
    string TaskNo,
    string DeviceId,
    string ResourceKey,
    int WaitedSeconds,
    DateTime OccurredAt);

/// <summary>任务等待超时改道实时事件。</summary>
public sealed record TaskReroutedEvent(
    long TaskId,
    string TaskNo,
    string DeviceId,
    int RerouteCount,
    bool Succeeded,
    string Detail,
    DateTime OccurredAt);

/// <summary>清障或恢复移库任务生成实时事件。</summary>
public sealed record RelocationCreatedEvent(
    long ParentTaskId,
    long ChildTaskId,
    string ChildTaskNo,
    TransferTaskType TaskType,
    string SourceCode,
    string TargetCode,
    DateTime OccurredAt);

/// <summary>WCS / WMS 进程内实时监控通知抽象（WebApi 层由 SignalR 实现）。</summary>
public interface IWcsMonitorNotifier
{
    Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default);
    Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default);
    Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default);
    Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default);
    Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default);
    Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default);
    Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default);
    Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default);
}

/// <summary>默认空通知实现（无 SignalR 宿主场景如单测使用）。</summary>
public sealed class NullWcsMonitorNotifier : IWcsMonitorNotifier
{
    public static readonly NullWcsMonitorNotifier Instance = new();

    public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
}
```

在 `src/WcsDemo.Domain/Wms/MoveOrder.cs` 的 `Fail()` 之后新增 `Restart()`：

```csharp
    /// <summary>失败重发恢复执行：仅 Failed 状态可退回 Executing。</summary>
    public void Restart()
    {
        if (Status != MoveOrderStatus.Failed)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能恢复执行");
        Status = MoveOrderStatus.Executing;
    }
```

在 `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs` 的 `ITaskStepRepository` 中新增：

```csharp
    Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default);
```

在 `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs` 的 `TaskStepRepository` 中实现：

```csharp
    public Task<TaskStep?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TaskSteps.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
```

修改 `src/WcsDemo.Wms/Services/RelocationService.cs`：
1. 主构造函数末尾追加可选参数 `IWcsMonitorNotifier? monitorNotifier = null`，并添加私有只读字段 `private readonly IWcsMonitorNotifier _monitorNotifier = monitorNotifier ?? NullWcsMonitorNotifier.Instance;`（保持既有位置参数调用全部兼容）。
2. 在 `ScheduleClearanceAsync` 中收集新建的清障 `TransferTask` 列表，调用 `await tasks.AddAsync(clrTask, ct)` 后在返回前逐条触发 `_monitorNotifier.NotifyRelocationCreatedAsync(new RelocationCreatedEvent(parentTask.Id, clrTask.Id, clrTask.TaskNo, TransferTaskType.Clearance, clrTask.SourceCode, clrTask.TargetCode, DateTime.UtcNow), ct)`（注意在 `ScheduleClearanceAsync` 中先不依赖自增 `clrTask.Id`，若刚 `AddAsync` 未 `SaveChangesAsync`，则先记录 `clrTask`，或在 `TryTriggerRestoreAsync` 同理收集并在调用前保留 `clrTask.Id`；更稳妥的做法是构造通知事件并在通知之前在 `OrderServiceHelper.ScheduleClearancesAsync` / `RelocationService.CreateAndStartAsync` / `WmsTaskCompletionCallback` 的 `SaveChangesAsync` 后再通知，或者在 `ScheduleClearanceAsync` / `TryTriggerRestoreAsync` 末尾调用 `await unitOfWork.SaveChangesAsync(ct)` 后发送通知——注意检查调用链：`InboundService.ReceiveAsync` / `OutboundService.StartPickingAsync` / `RelocationService.CreateAndStartAsync` 都在事务内运行，在 `ScheduleClearanceAsync` 和 `TryTriggerRestoreAsync` 末尾确保已写入后调用通知不会破坏事务原子性；为确保 `ChildTaskId` 为数据库真实自增 Id，在 `ScheduleClearanceAsync` 与 `TryTriggerRestoreAsync` 生成子任务后若需要可由 `unitOfWork.SaveChangesAsync(ct)` 刷出主键再通知）。
具体到 `ScheduleClearanceAsync` 末尾追加：

```csharp
        await unitOfWork.SaveChangesAsync(ct);
        foreach (var clrTask in createdTasks)
        {
            await _monitorNotifier.NotifyRelocationCreatedAsync(
                new RelocationCreatedEvent(
                    parentTask.Id,
                    clrTask.Id,
                    clrTask.TaskNo,
                    TransferTaskType.Clearance,
                    clrTask.SourceCode,
                    clrTask.TargetCode,
                    DateTime.UtcNow),
                ct);
        }
```

并在 `TryTriggerRestoreAsync` 中对成功生成的 `restoreTasks` 在循环结束后执行：

```csharp
        if (createdRestoreTasks.Count > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
            foreach (var restoreTask in createdRestoreTasks)
            {
                await _monitorNotifier.NotifyRelocationCreatedAsync(
                    new RelocationCreatedEvent(
                        parentTask.Id,
                        restoreTask.Id,
                        restoreTask.TaskNo,
                        TransferTaskType.Restore,
                        restoreTask.SourceCode,
                        restoreTask.TargetCode,
                        DateTime.UtcNow),
                    ct);
            }
        }
```

修改 `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`（增加 `using Microsoft.Extensions.DependencyInjection.Extensions;` 与 `using WcsDemo.Domain.Wcs;`）：

```csharp
        services.TryAddSingleton<IWcsMonitorNotifier, NullWcsMonitorNotifier>();
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj --filter "FullyQualifiedName~MoveOrderTests"; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --filter "FullyQualifiedName~TaskRepositoryTests" }; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter "FullyQualifiedName~RelocationAndCallbackTests" }
```
Expected: PASS（全部通过）。

- [ ] **Step 5: 提交 Task 1**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Domain WcsDemoSolution/src/WcsDemo.Infrastructure WcsDemoSolution/src/WcsDemo.Wms WcsDemoSolution/tests/WcsDemo.Domain.Tests WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests WcsDemoSolution/tests/WcsDemo.Wms.Tests; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 新增 WCS 监控通知契约、MoveOrder.Restart 与 TaskStep 查询方法" }
```


---

### Task 2: `WcsOptions`、内存网格拓扑 (`WcsGridTopology`) 与运行时设备状态存储 (`DeviceStateStore`)

**Files:**
- Modify: `src/WcsDemo.Wcs/WcsDemo.Wcs.csproj`
- Create: `src/WcsDemo.Wcs/WcsOptions.cs`
- Create: `src/WcsDemo.Wcs/Topology/WcsGridTopology.cs`
- Create: `src/WcsDemo.Wcs/State/DeviceStateStore.cs`
- Modify: `tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj`
- Create: `tests/WcsDemo.Wcs.Tests/TestTimeProvider.cs`
- Create: `tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs`

**Interfaces:**
- Consumes: `WcsDemo.Domain.Layout.*`（`Warehouse`、`LayoutVersion`、`GridCell`、`DeviceInstance`、`ChargingStation`、`BufferPosition`、`GridCellKind`、`GridDirection`、`DeviceKind`）、`WcsDemo.Domain.Wcs.*`（`DeviceRunState`、`DeviceChargingState`、`DeviceStateSnapshot`）、`WcsDemo.Contracts.Devices.*`（`DeviceStatus`、`DeviceType`、`DeviceState`、`ChargingState`）
- Produces:
  - `WcsOptions`（`SectionName = "Wcs"`、`Enabled`、`SimulatorHost`、`HeartbeatIntervalSeconds`、`HeartbeatTimeoutSeconds`、`ReconnectDelaySeconds`、`ConnectTimeoutSeconds`、`StepTimeoutSeconds`、`ScheduleIntervalMs`、`SnapshotFlushIntervalSeconds`、`ReservationWindowAhead`、`FailTaskWhenRerouteLimitExceeded`、`ConveyorInboundFromSegment`、`ConveyorInboundToSegment`、`ConveyorOutboundFromSegment`、`ConveyorOutboundToSegment`）
  - `GridCoord(int Layer, int Row, int Column)`、`StepDirection`（`None`/`North`/`East`/`South`/`West` 与 `Opposite()`）
  - `WcsGridTopology`：`Build(Warehouse, LayoutVersion, IEnumerable<GridCell>, IEnumerable<DeviceInstance>, IEnumerable<ChargingStation>, IEnumerable<BufferPosition>)`、`LayoutVersionId`、`LayoutVersionNumber`、`Rows`/`Columns`/`Layers`、`Contains`、`TryGetCell`、`GetNeighbors`、`GetDirection`、`FormatLocationCode`、`TryResolveCode`、`GetHoistAccess(string hoistId, int layer)`、`TryGetHoistIdAt(GridCoord coord, out string hoistId)`、`GetHoistIds()`、`GetChargingStation(int layer)`、`GetBuffersOnLayer(int layer)`、`GetDevices()`、`GetShuttles()`、`GetLifts()`、`GetConveyors()`、`FindStandbyCells(int layer)`
  - `DeviceRuntimeState`、`DeviceStateStore`（`ResetForLayout`、`MarkConnected`、`MarkDisconnected`、`ApplyStatusReport`、`TryGet`、`ListAll`、`DrainDirtySnapshots`、`AreAllConnectedDevicesReported`、双向枚举映射）
  - `TestTimeProvider : TimeProvider`（支持 `Advance(TimeSpan)` 驱动 `GetUtcNow()` 与 `CreateTimer`）

- [ ] **Step 1: 配置项目文件并编写 Task 2 失败测试（`TestTimeProvider` 与 `TopologyAndStateStoreTests`）**

修改 `src/WcsDemo.Wcs/WcsDemo.Wcs.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="10.0.1" />
    <PackageReference Include="Microsoft.Extensions.Hosting.Abstractions" Version="10.0.1" />
    <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="10.0.1" />
    <PackageReference Include="Microsoft.Extensions.Options.ConfigurationExtensions" Version="10.0.1" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\WcsDemo.Domain\WcsDemo.Domain.csproj" />
    <ProjectReference Include="..\WcsDemo.Contracts\WcsDemo.Contracts.csproj" />
  </ItemGroup>

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

</Project>
```

修改 `tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="coverlet.collector" Version="6.0.4" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" Version="9.0.23" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\WcsDemo.Wcs\WcsDemo.Wcs.csproj" />
    <ProjectReference Include="..\..\src\WcsDemo.Wms\WcsDemo.Wms.csproj" />
    <ProjectReference Include="..\..\src\WcsDemo.Infrastructure\WcsDemo.Infrastructure.csproj" />
    <ProjectReference Include="..\..\src\WcsDemo.DeviceSimulator\WcsDemo.DeviceSimulator.csproj" />
  </ItemGroup>

</Project>
```

创建 `tests/WcsDemo.Wcs.Tests/TestTimeProvider.cs`：

```csharp
namespace WcsDemo.Wcs.Tests;

/// <summary>确定性时间提供者：用于即时推进超时、心跳与改道计时。</summary>
public sealed class TestTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<TestTimer> _timers = [];
    private DateTimeOffset _utcNow;

    public TestTimeProvider(DateTimeOffset? initialUtcNow = null)
    {
        _utcNow = initialUtcNow ?? new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
            return _utcNow;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delta), "时间推进量不能为负");

        List<(TestTimer Timer, TimerCallback Callback, object? State)> due = [];
        lock (_gate)
        {
            _utcNow += delta;
            foreach (var timer in _timers.ToArray())
            {
                if (timer.IsDue(_utcNow))
                {
                    due.Add((timer, timer.Callback, timer.State));
                    timer.AdvanceNext(_utcNow);
                }
            }
        }

        foreach (var item in due)
            item.Callback(item.State);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state, dueTime, period, GetUtcNow());
        lock (_gate)
            _timers.Add(timer);
        return timer;
    }

    private void RemoveTimer(TestTimer timer)
    {
        lock (_gate)
            _timers.Remove(timer);
    }

    internal sealed class TestTimer : ITimer
    {
        private readonly TestTimeProvider _owner;
        private DateTimeOffset? _nextDue;
        private TimeSpan _period;
        private bool _disposed;

        public TestTimer(
            TestTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period,
            DateTimeOffset now)
        {
            _owner = owner;
            Callback = callback;
            State = state;
            Change(dueTime, period, now);
        }

        public TimerCallback Callback { get; }

        public object? State { get; }

        public bool IsDue(DateTimeOffset now) =>
            !_disposed && _nextDue.HasValue && now >= _nextDue.Value;

        public void AdvanceNext(DateTimeOffset now)
        {
            if (_disposed)
            {
                _nextDue = null;
                return;
            }

            _nextDue = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero
                ? null
                : now + _period;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) =>
            Change(dueTime, period, _owner.GetUtcNow());

        private bool Change(TimeSpan dueTime, TimeSpan period, DateTimeOffset now)
        {
            if (_disposed)
                return false;

            _period = period;
            _nextDue = dueTime == Timeout.InfiniteTimeSpan
                ? null
                : now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            _nextDue = null;
            _owner.RemoveTimer(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
```

创建 `tests/WcsDemo.Wcs.Tests/TopologyAndStateStoreTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class TopologyAndStateStoreTests
{
    public static WcsGridTopology CreateSampleTopology()
    {
        var warehouse = new Warehouse("测试立库", 3, 4, 2);
        var version = new LayoutVersion(1, 1, "{}");

        var cells = new List<GridCell>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(1, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(1, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(1, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));

            cells.Add(new GridCell(1, layer, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(1, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(1, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));
        }

        var devices = new List<DeviceInstance>
        {
            new(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(1, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 2, 4, 1, 80),
            new(1, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new(1, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new(1, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        };

        var stations = new List<ChargingStation>
        {
            new(1, "CHG-L01", 1, 1, 3),
            new(1, "CHG-L02", 2, 1, 3),
        };

        var buffers = new List<BufferPosition>
        {
            new(1, "BUF-R3C3-L01", 1, 3, 3, 1),
            new(1, "BUF-R3C3-L02", 2, 3, 3, 1),
        };

        return WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
    }

    [Fact]
    public void Build_ResolvesLocationBufferStationAndHoistAccess()
    {
        var topology = CreateSampleTopology();

        Assert.True(topology.TryResolveCode("R2-C03-L02", out var locCoord));
        Assert.Equal(new GridCoord(2, 2, 3), locCoord);

        Assert.True(topology.TryResolveCode("BUF-R3C3-L01", out var bufCoord));
        Assert.Equal(new GridCoord(1, 3, 3), bufCoord);

        Assert.True(topology.TryResolveCode("CHG-L02", out var chgCoord));
        Assert.Equal(new GridCoord(2, 1, 3), chgCoord);

        Assert.Equal(new GridCoord(2, 1, 1), topology.GetHoistAccess("LIFT-01", 2));
        Assert.Equal(new GridCoord(1, 1, 4), topology.GetHoistAccess("LIFT-02", 1));
        Assert.True(topology.TryGetHoistIdAt(new GridCoord(1, 1, 4), out var hoistId));
        Assert.Equal("LIFT-02", hoistId);

        var standby = topology.FindStandbyCells(1);
        Assert.NotEmpty(standby);
        Assert.Equal(new GridCoord(1, 3, 3), standby[0]);
        Assert.DoesNotContain(new GridCoord(1, 1, 3), standby);
        Assert.DoesNotContain(new GridCoord(1, 1, 1), standby);
        Assert.DoesNotContain(new GridCoord(1, 1, 4), standby);
    }

    [Fact]
    public void DeviceStateStore_TracksReportsAndDrainsDirtySnapshots()
    {
        var topology = CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);

        store.ResetForLayout(topology);
        Assert.Equal(5, store.ListAll().Count);
        Assert.False(store.AreAllConnectedDevicesReported());

        store.MarkConnected("SHUTTLE-01");
        Assert.False(store.AreAllConnectedDevicesReported());

        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01",
            DeviceType.Shuttle,
            DeviceState.Charging,
            new Position(1, 3, 1),
            BatteryLevel: 45.5,
            ChargingState: ChargingState.Charging,
            IsLoaded: true,
            InHoist: false,
            HoistId: null));

        Assert.True(store.AreAllConnectedDevicesReported());
        var state = store.TryGet("SHUTTLE-01");
        Assert.NotNull(state);
        Assert.Equal(DeviceRunState.Charging, state.State);
        Assert.Equal(DeviceChargingState.Charging, state.ChargingState);
        Assert.Equal(45.5, state.BatteryLevel);
        Assert.Equal(new GridCoord(1, 1, 3), state.Position);
        Assert.True(state.IsLoaded);

        var dirty = store.DrainDirtySnapshots();
        Assert.Single(dirty);
        Assert.Equal("SHUTTLE-01", dirty[0].DeviceId);
        Assert.Empty(store.DrainDirtySnapshots());

        store.MarkDisconnected("SHUTTLE-01");
        Assert.Equal(DeviceRunState.Offline, store.TryGet("SHUTTLE-01")!.State);
        Assert.Single(store.DrainDirtySnapshots());
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~TopologyAndStateStoreTests"
```
Expected: FAIL（`WcsGridTopology`、`DeviceStateStore` 等类型尚未实现）。

- [ ] **Step 3: 实现 `WcsOptions`、`WcsGridTopology` 与 `DeviceStateStore`**

创建 `src/WcsDemo.Wcs/WcsOptions.cs`：

```csharp
namespace WcsDemo.Wcs;

/// <summary>WCS 引擎与设备 TCP 通信配置项。</summary>
public sealed class WcsOptions
{
    public const string SectionName = "Wcs";

    /// <summary>是否启用 WCS 后台调度引擎（WebApi 测试可按需关闭）。</summary>
    public bool Enabled { get; set; } = true;

    public string SimulatorHost { get; set; } = "127.0.0.1";

    public int HeartbeatIntervalSeconds { get; set; } = 3;

    public int HeartbeatTimeoutSeconds { get; set; } = 9;

    public int ReconnectDelaySeconds { get; set; } = 2;

    public int ConnectTimeoutSeconds { get; set; } = 5;

    public int StepTimeoutSeconds { get; set; } = 30;

    public int ScheduleIntervalMs { get; set; } = 200;

    public int SnapshotFlushIntervalSeconds { get; set; } = 5;

    public int ReservationWindowAhead { get; set; } = 2;

    /// <summary>改道次数超过上限后是否自动将任务标记为失败（默认仅告警挂起）。</summary>
    public bool FailTaskWhenRerouteLimitExceeded { get; set; } = false;

    public int ConveyorInboundFromSegment { get; set; } = 1;

    public int ConveyorInboundToSegment { get; set; } = 6;

    public int ConveyorOutboundFromSegment { get; set; } = 6;

    public int ConveyorOutboundToSegment { get; set; } = 1;
}
```

创建 `src/WcsDemo.Wcs/Topology/WcsGridTopology.cs`：

```csharp
using System.Text.RegularExpressions;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Topology;

/// <summary>三维网格坐标（层、排、列，从 1 开始）。</summary>
public readonly record struct GridCoord(int Layer, int Row, int Column)
{
    public override string ToString() => $"L{Layer}-R{Row}-C{Column}";
}

/// <summary>单步移动方向。</summary>
public enum StepDirection
{
    None = 0,
    North = 1,
    East = 2,
    South = 3,
    West = 4,
}

public static class StepDirectionExtensions
{
    public static StepDirection Opposite(this StepDirection direction) => direction switch
    {
        StepDirection.North => StepDirection.South,
        StepDirection.South => StepDirection.North,
        StepDirection.East => StepDirection.West,
        StepDirection.West => StepDirection.East,
        _ => StepDirection.None,
    };
}

/// <summary>WCS 运行时只读网格拓扑快照（布局版本、四向联通、设备与特殊格索引）。</summary>
public sealed partial class WcsGridTopology
{
    private readonly Dictionary<GridCoord, GridCell> _cells;
    private readonly Dictionary<string, GridCoord> _codeToCoord;
    private readonly Dictionary<(string HoistId, int Layer), GridCoord> _hoistAccessByHoistLayer;
    private readonly Dictionary<GridCoord, string> _coordToHoistId;
    private readonly Dictionary<int, ChargingStation> _chargingStationByLayer;
    private readonly Dictionary<int, List<BufferPosition>> _buffersByLayer;
    private readonly IReadOnlyList<DeviceInstance> _devices;

    private WcsGridTopology(
        long layoutVersionId,
        int layoutVersionNumber,
        int rows,
        int columns,
        int layers,
        Dictionary<GridCoord, GridCell> cells,
        Dictionary<string, GridCoord> codeToCoord,
        Dictionary<(string HoistId, int Layer), GridCoord> hoistAccessByHoistLayer,
        Dictionary<GridCoord, string> coordToHoistId,
        Dictionary<int, ChargingStation> chargingStationByLayer,
        Dictionary<int, List<BufferPosition>> buffersByLayer,
        IReadOnlyList<DeviceInstance> devices)
    {
        LayoutVersionId = layoutVersionId;
        LayoutVersionNumber = layoutVersionNumber;
        Rows = rows;
        Columns = columns;
        Layers = layers;
        _cells = cells;
        _codeToCoord = codeToCoord;
        _hoistAccessByHoistLayer = hoistAccessByHoistLayer;
        _coordToHoistId = coordToHoistId;
        _chargingStationByLayer = chargingStationByLayer;
        _buffersByLayer = buffersByLayer;
        _devices = devices;
    }

    public long LayoutVersionId { get; }

    public int LayoutVersionNumber { get; }

    public int Rows { get; }

    public int Columns { get; }

    public int Layers { get; }

    public static WcsGridTopology Build(
        Warehouse warehouse,
        LayoutVersion version,
        IEnumerable<GridCell> cells,
        IEnumerable<DeviceInstance> devices,
        IEnumerable<ChargingStation> chargingStations,
        IEnumerable<BufferPosition> buffers)
    {
        ArgumentNullException.ThrowIfNull(warehouse);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(chargingStations);
        ArgumentNullException.ThrowIfNull(buffers);

        var cellMap = cells.ToDictionary(c => new GridCoord(c.Layer, c.Row, c.Column));
        var deviceList = devices.OrderBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase).ToList();
        var stationList = chargingStations.ToList();
        var bufferList = buffers.ToList();

        var codeMap = new Dictionary<string, GridCoord>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in cellMap.Values)
        {
            if (cell.Kind == GridCellKind.Location)
                codeMap[FormatLocationCode(cell.Row, cell.Column, cell.Layer)] = new GridCoord(cell.Layer, cell.Row, cell.Column);
        }

        var stationByLayer = new Dictionary<int, ChargingStation>();
        foreach (var station in stationList)
        {
            var coord = new GridCoord(station.Layer, station.Row, station.Column);
            stationByLayer[station.Layer] = station;
            codeMap[station.Code] = coord;
        }

        // 若未单独提供 ChargingStations 记录，则从 GridCell 兜底构建
        foreach (var cell in cellMap.Values.Where(c => c.Kind == GridCellKind.ChargingStation))
        {
            if (!stationByLayer.ContainsKey(cell.Layer))
            {
                var fallbackCode = $"CHG-L{cell.Layer:D2}";
                var fallback = new ChargingStation(version.Id, fallbackCode, cell.Layer, cell.Row, cell.Column);
                stationByLayer[cell.Layer] = fallback;
                codeMap[fallbackCode] = new GridCoord(cell.Layer, cell.Row, cell.Column);
            }
        }

        var buffersByLayer = new Dictionary<int, List<BufferPosition>>();
        foreach (var buffer in bufferList)
        {
            var coord = new GridCoord(buffer.Layer, buffer.Row, buffer.Column);
            codeMap[buffer.Code] = coord;
            if (!buffersByLayer.TryGetValue(buffer.Layer, out var list))
            {
                list = [];
                buffersByLayer[buffer.Layer] = list;
            }
            list.Add(buffer);
        }

        var hoistAccessMap = new Dictionary<(string HoistId, int Layer), GridCoord>();
        var coordToHoistId = new Dictionary<GridCoord, string>();
        var lifts = deviceList.Where(d => d.Kind == DeviceKind.Lift).ToList();
        foreach (var lift in lifts)
        {
            for (var layer = 1; layer <= warehouse.Layers; layer++)
            {
                var coord = new GridCoord(layer, lift.Row, lift.Column);
                if (cellMap.TryGetValue(coord, out var cell) && cell.Kind == GridCellKind.HoistAccess)
                {
                    hoistAccessMap[(lift.DeviceId, layer)] = coord;
                    coordToHoistId[coord] = lift.DeviceId;
                }
            }
        }

        return new WcsGridTopology(
            version.Id,
            version.VersionNumber,
            warehouse.Rows,
            warehouse.Columns,
            warehouse.Layers,
            cellMap,
            codeMap,
            hoistAccessMap,
            coordToHoistId,
            stationByLayer,
            buffersByLayer,
            deviceList);
    }

    public static string FormatLocationCode(int row, int column, int layer) =>
        $"R{row}-C{column:D2}-L{layer:D2}";

    public bool Contains(GridCoord coord) => _cells.ContainsKey(coord);

    public bool TryGetCell(GridCoord coord, out GridCell cell) =>
        _cells.TryGetValue(coord, out cell!);

    public IEnumerable<GridCoord> GetNeighbors(GridCoord coord)
    {
        if (!_cells.TryGetValue(coord, out var cell))
            yield break;

        if (cell.Connectivity.HasFlag(GridDirection.North))
        {
            var next = coord with { Row = coord.Row - 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.East))
        {
            var next = coord with { Column = coord.Column + 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.South))
        {
            var next = coord with { Row = coord.Row + 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
        if (cell.Connectivity.HasFlag(GridDirection.West))
        {
            var next = coord with { Column = coord.Column - 1 };
            if (_cells.ContainsKey(next)) yield return next;
        }
    }

    public static StepDirection GetDirection(GridCoord from, GridCoord to)
    {
        if (from.Layer != to.Layer)
            return StepDirection.None;
        if (to.Row == from.Row - 1 && to.Column == from.Column)
            return StepDirection.North;
        if (to.Row == from.Row + 1 && to.Column == from.Column)
            return StepDirection.South;
        if (to.Column == from.Column + 1 && to.Row == from.Row)
            return StepDirection.East;
        if (to.Column == from.Column - 1 && to.Row == from.Row)
            return StepDirection.West;
        return StepDirection.None;
    }

    public bool TryResolveCode(string code, out GridCoord coord)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            coord = default;
            return false;
        }

        if (_codeToCoord.TryGetValue(code.Trim(), out coord))
            return true;

        var match = LocationCodeRegex().Match(code.Trim());
        if (match.Success
            && int.TryParse(match.Groups[1].Value, out var row)
            && int.TryParse(match.Groups[2].Value, out var col)
            && int.TryParse(match.Groups[3].Value, out var layer))
        {
            var parsed = new GridCoord(layer, row, col);
            if (_cells.ContainsKey(parsed))
            {
                coord = parsed;
                return true;
            }
        }

        coord = default;
        return false;
    }

    public GridCoord? GetHoistAccess(string hoistId, int layer) =>
        _hoistAccessByHoistLayer.TryGetValue((hoistId, layer), out var coord) ? coord : null;

    public bool TryGetHoistIdAt(GridCoord coord, out string hoistId) =>
        _coordToHoistId.TryGetValue(coord, out hoistId!);

    public IReadOnlyList<string> GetHoistIds() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).Select(d => d.DeviceId).ToArray();

    public ChargingStation? GetChargingStation(int layer) =>
        _chargingStationByLayer.TryGetValue(layer, out var station) ? station : null;

    public IReadOnlyList<BufferPosition> GetBuffersOnLayer(int layer) =>
        _buffersByLayer.TryGetValue(layer, out var list) ? list : [];

    public IReadOnlyList<DeviceInstance> GetDevices() => _devices;

    public IReadOnlyList<DeviceInstance> GetShuttles() =>
        _devices.Where(d => d.Kind == DeviceKind.Shuttle).ToArray();

    public IReadOnlyList<DeviceInstance> GetLifts() =>
        _devices.Where(d => d.Kind == DeviceKind.Lift).ToArray();

    public IReadOnlyList<DeviceInstance> GetConveyors() =>
        _devices.Where(d => d.Kind == DeviceKind.Conveyor).ToArray();

    /// <summary>选择本层适合充电完成后离桩停靠的待命格（优先缓冲位，其次过道格）。</summary>
    public IReadOnlyList<GridCoord> FindStandbyCells(int layer)
    {
        var station = GetChargingStation(layer);
        var stationCoord = station is null
            ? (GridCoord?)null
            : new GridCoord(station.Layer, station.Row, station.Column);

        var layerCells = _cells.Values.Where(c => c.Layer == layer).ToList();

        var buffers = layerCells
            .Where(c => c.Kind == GridCellKind.Buffer)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        var aisles = layerCells
            .Where(c => c.Kind == GridCellKind.Aisle)
            .Select(c => new GridCoord(c.Layer, c.Row, c.Column));

        int Distance(GridCoord c) => stationCoord is null
            ? 0
            : Math.Abs(c.Row - stationCoord.Value.Row) + Math.Abs(c.Column - stationCoord.Value.Column);

        return buffers
            .OrderBy(Distance)
            .ThenBy(c => c.Row)
            .ThenBy(c => c.Column)
            .Concat(aisles
                .OrderBy(Distance)
                .ThenBy(c => c.Row)
                .ThenBy(c => c.Column))
            .ToArray();
    }

    [GeneratedRegex(@"^R(\d+)-C(\d+)-L(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocationCodeRegex();
}
```

创建 `src/WcsDemo.Wcs/State/DeviceStateStore.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.State;

/// <summary>单台设备在 WCS 内存中的实时运行状态。</summary>
public sealed record DeviceRuntimeState(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    bool IsConnected,
    bool HasReported,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    GridCoord? Position,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTimeOffset UpdatedAt);

/// <summary>线程安全的设备运行时状态存储，负责协议状态合并与脏快照批刷。</summary>
public sealed class DeviceStateStore
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, MutableDeviceState> _states = new(StringComparer.OrdinalIgnoreCase);

    public DeviceStateStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void ResetForLayout(WcsGridTopology topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            _states.Clear();
            foreach (var device in topology.GetDevices())
            {
                _states[device.DeviceId] = new MutableDeviceState
                {
                    DeviceId = device.DeviceId,
                    Kind = device.Kind,
                    Port = device.Port,
                    IsConnected = false,
                    HasReported = false,
                    State = DeviceRunState.Offline,
                    BatteryLevel = device.InitialBattery,
                    ChargingState = DeviceChargingState.NotCharging,
                    Position = new GridCoord(device.Layer, device.Row, device.Column),
                    IsLoaded = false,
                    InHoist = false,
                    HoistId = null,
                    UpdatedAt = now,
                    IsDirty = true,
                };
            }
        }
    }

    public void MarkConnected(string deviceId)
    {
        lock (_gate)
        {
            if (_states.TryGetValue(deviceId, out var entry))
            {
                entry.IsConnected = true;
                entry.HasReported = false;
                entry.UpdatedAt = _timeProvider.GetUtcNow();
            }
        }
    }

    public DeviceRuntimeState? MarkDisconnected(string deviceId)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(deviceId, out var entry))
                return null;

            entry.IsConnected = false;
            entry.HasReported = false;
            entry.State = DeviceRunState.Offline;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    public DeviceRuntimeState ApplyStatusReport(DeviceStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        lock (_gate)
        {
            if (!_states.TryGetValue(status.DeviceId, out var entry))
            {
                entry = new MutableDeviceState
                {
                    DeviceId = status.DeviceId,
                    Kind = MapDeviceKind(status.DeviceType),
                    Port = 0,
                };
                _states[status.DeviceId] = entry;
            }

            entry.Kind = MapDeviceKind(status.DeviceType);
            entry.IsConnected = true;
            entry.HasReported = true;
            entry.State = MapRunState(status.State);
            entry.BatteryLevel = status.BatteryLevel;
            entry.ChargingState = MapChargingState(status.ChargingState);
            entry.Position = status.Position is null
                ? entry.Position
                : new GridCoord(status.Position.Layer, status.Position.Row, status.Position.Column);
            entry.IsLoaded = status.IsLoaded;
            entry.InHoist = status.InHoist;
            entry.HoistId = status.InHoist ? status.HoistId : null;
            entry.UpdatedAt = _timeProvider.GetUtcNow();
            entry.IsDirty = true;
            return entry.ToSnapshot();
        }
    }

    public DeviceRuntimeState? TryGet(string deviceId)
    {
        lock (_gate)
            return _states.TryGetValue(deviceId, out var entry) ? entry.ToSnapshot() : null;
    }

    public IReadOnlyList<DeviceRuntimeState> ListAll()
    {
        lock (_gate)
            return _states.Values
                .OrderBy(s => s.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(s => s.ToSnapshot())
                .ToArray();
    }

    public bool AreAllConnectedDevicesReported()
    {
        lock (_gate)
        {
            var connected = _states.Values.Where(s => s.IsConnected).ToList();
            return connected.Count > 0 && connected.All(s => s.HasReported);
        }
    }

    public IReadOnlyList<DeviceRuntimeState> DrainDirtySnapshots()
    {
        lock (_gate)
        {
            var list = new List<DeviceRuntimeState>();
            foreach (var entry in _states.Values)
            {
                if (!entry.IsDirty)
                    continue;
                entry.IsDirty = false;
                list.Add(entry.ToSnapshot());
            }
            return list;
        }
    }

    public static DeviceKind MapDeviceKind(DeviceType deviceType) => deviceType switch
    {
        DeviceType.Shuttle => DeviceKind.Shuttle,
        DeviceType.Conveyor => DeviceKind.Conveyor,
        DeviceType.Lift => DeviceKind.Lift,
        _ => throw new ArgumentOutOfRangeException(nameof(deviceType), deviceType, null),
    };

    public static DeviceRunState MapRunState(DeviceState state) => state switch
    {
        DeviceState.Offline => DeviceRunState.Offline,
        DeviceState.Idle => DeviceRunState.Idle,
        DeviceState.Busy => DeviceRunState.Busy,
        DeviceState.Charging => DeviceRunState.Charging,
        DeviceState.Fault => DeviceRunState.Fault,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static DeviceChargingState MapChargingState(ChargingState state) => state switch
    {
        ChargingState.NotCharging => DeviceChargingState.NotCharging,
        ChargingState.Charging => DeviceChargingState.Charging,
        ChargingState.FullyCharged => DeviceChargingState.FullyCharged,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private sealed class MutableDeviceState
    {
        public string DeviceId { get; set; } = string.Empty;
        public DeviceKind Kind { get; set; }
        public int Port { get; set; }
        public bool IsConnected { get; set; }
        public bool HasReported { get; set; }
        public DeviceRunState State { get; set; }
        public double? BatteryLevel { get; set; }
        public DeviceChargingState ChargingState { get; set; }
        public GridCoord? Position { get; set; }
        public bool IsLoaded { get; set; }
        public bool InHoist { get; set; }
        public string? HoistId { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public bool IsDirty { get; set; }

        public DeviceRuntimeState ToSnapshot() => new(
            DeviceId,
            Kind,
            Port,
            IsConnected,
            HasReported,
            State,
            BatteryLevel,
            ChargingState,
            Position,
            IsLoaded,
            InHoist,
            HoistId,
            UpdatedAt);
    }
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~TopologyAndStateStoreTests"
```
Expected: PASS（2 个测试全部通过）。

- [ ] **Step 5: 提交 Task 2**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs WcsDemoSolution/tests/WcsDemo.Wcs.Tests; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 实现 WCS 配置项、内存网格拓扑与设备状态存储" }
```


---

### Task 3: 空间预约管理器 (`SpaceReservationManager`)、同层 BFS 避障寻路 (`RoutePlanner`) 与多提升机调度 (`HoistScheduler`)

**Files:**
- Create: `src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs`
- Create: `src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`
- Create: `src/WcsDemo.Wcs/Routing/RoutePlanner.cs`
- Create: `src/WcsDemo.Wcs/Routing/HoistScheduler.cs`
- Create: `tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`

**Interfaces:**
- Consumes: `WcsGridTopology`、`GridCoord`、`StepDirection`、`DeviceStateStore`、`TimeProvider`
- Produces:
  - `ReservationResourceType`（`Cell`/`ChargingStation`/`Buffer`/`HoistAccess`/`HoistCabin`/`HoistShaft`）、`ReservationKind`（`Physical`/`Window`/`Exclusive`）、`ReservationResourceKey`、`ReservationEntry`
  - `SpaceReservationManager`：`RegisterPhysicalCell`、`TryAcquireMoveWindow`、`AdvanceMoveWindow`、`ReleaseUnusedWindow`、`TryAcquireHoistTransfer`、`TryAcquireHoistShaft`、`ReleaseHoistShaft`、`ReleaseHoistTransfer`、`TryAcquireChargingStation`、`ReleaseChargingStation`、`IsChargingStationOccupiedByOther`、`GetOccupiedChargingStationCoords`、`GetOccupiedCellsByOthers`、`ReleaseAllForDevice`、`ClearAll`、`GetSnapshot`
  - `RoutePlanner`：`FindPath(topology, start, goal, isLoaded, blockedCargoCells, occupiedChargingStations, dynamicAvoidCells = null, preferConflictFree = true, allowFallbackOnDynamicBlock = true)`
  - `HoistSelection`、`HoistScheduler.SelectBestHoist(...)`

- [ ] **Step 1: 编写 Task 3 失败测试（滑动窗口预约、相向禁止、同向间距、提升机原子预留、载货避障与多提升机选型）**

创建 `tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class SpaceReservationAndRoutingTests
{
    [Fact]
    public void TryAcquireMoveWindow_EnforcesWindowSizeOpposingBlockAndSameDirectionSpacing()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        var path1 = new[]
        {
            new GridCoord(1, 3, 1),
            new GridCoord(1, 3, 2),
            new GridCoord(1, 3, 3),
            new GridCoord(1, 3, 4),
        };
        var ok1 = mgr.TryAcquireMoveWindow("SHUTTLE-01", 1, path1, windowAhead: 2, out var conflict1);
        Assert.True(ok1);
        Assert.Null(conflict1);

        // 相向进入 SHUTTLE-01 已预约的 (1,3,2) / (1,3,3) 应被拒绝
        var opposingPath = new[]
        {
            new GridCoord(1, 3, 4),
            new GridCoord(1, 3, 3),
            new GridCoord(1, 3, 2),
        };
        var okOpp = mgr.TryAcquireMoveWindow("SHUTTLE-02", 2, opposingPath, windowAhead: 2, out var conflictOpp);
        Assert.False(okOpp);
        Assert.NotNull(conflictOpp);

        // 同向跟随但在 2 格窗口内重叠也应等待（不发生原子部分泄漏）
        var followPath = new[]
        {
            new GridCoord(1, 3, 1),
            new GridCoord(1, 3, 2),
        };
        var okFollow = mgr.TryAcquireMoveWindow("SHUTTLE-02", 2, followPath, windowAhead: 2, out var conflictFollow);
        Assert.False(okFollow);
        Assert.Equal("Cell(1,3,1)", conflictFollow);
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-02");

        // SHUTTLE-01 向前推进一步后释放 (1,3,1)，并将当前物理格更新至 (1,3,2)
        mgr.AdvanceMoveWindow("SHUTTLE-01", new GridCoord(1, 3, 1), new GridCoord(1, 3, 2));
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.Resource.ToKeyString() == "Cell(1,3,1)");

        // 释放未用窗口仅保留当前物理格 (1,3,2)
        mgr.ReleaseUnusedWindow("SHUTTLE-01", new GridCoord(1, 3, 2));
        var remaining = Assert.Single(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-01");
        Assert.Equal("Cell(1,3,2)", remaining.Resource.ToKeyString());
        Assert.Equal(ReservationKind.Physical, remaining.Kind);
    }

    [Fact]
    public void TryAcquireHoistTransfer_IsAtomicWhenTargetAccessOccupied()
    {
        var time = new TestTimeProvider();
        var mgr = new SpaceReservationManager(time);

        // 先让 SHUTTLE-02 占用目标层井道口 (2,1,1)
        mgr.RegisterPhysicalCell("SHUTTLE-02", new GridCoord(2, 1, 1));

        var ok = mgr.TryAcquireHoistTransfer(
            "SHUTTLE-01",
            taskId: 10,
            hoistId: "LIFT-01",
            targetLayer: 2,
            targetAccessCoord: new GridCoord(2, 1, 1),
            out var conflict);

        Assert.False(ok);
        Assert.Equal("Cell(2,1,1)", conflict);
        // 确认未留下任何 SHUTTLE-01 的 HoistCabin/HoistAccess 半成品预约
        Assert.DoesNotContain(mgr.GetSnapshot(), e => e.DeviceId == "SHUTTLE-01");
    }

    [Fact]
    public void RoutePlanner_AvoidsLoadedLocationsAndPrefersConflictFreePath()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var planner = new RoutePlanner();

        var start = new GridCoord(1, 2, 1);
        var goal = new GridCoord(1, 2, 4);

        // R2-C02-L01 与 R2-C03-L01 有货时，载货车必须绕行第 3 排过道
        var cargoBlocked = new HashSet<GridCoord>
        {
            new(1, 2, 2),
            new(1, 2, 3),
        };
        var loadedPath = planner.FindPath(
            topology, start, goal, isLoaded: true,
            cargoBlocked, new HashSet<GridCoord>());

        Assert.NotNull(loadedPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 2), loadedPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 3), loadedPath);
        Assert.Contains(new GridCoord(1, 3, 2), loadedPath);

        // 空车不受有货库位限制，且优先避开其他车动态占用的格
        var dynamicAvoid = new HashSet<GridCoord> { new(1, 2, 2), new(1, 2, 3) };
        var emptyPath = planner.FindPath(
            topology, start, goal, isLoaded: false,
            cargoBlocked, new HashSet<GridCoord>(), dynamicAvoid,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false);

        Assert.NotNull(emptyPath);
        Assert.DoesNotContain(new GridCoord(1, 2, 2), emptyPath);
    }

    [Fact]
    public void HoistScheduler_PrefersIdleAndCloserHoist()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 2)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var scheduler = new HoistScheduler(planner, reservations, store);

        // 车在 (1,2,4)，离 LIFT-02 (1,1,4) 仅 1 步且 LIFT-02 当前在 1 层
        var selection = scheduler.SelectBestHoist(
            topology,
            shuttleId: "SHUTTLE-02",
            shuttleCoord: new GridCoord(1, 2, 4),
            sourceLayer: 1,
            targetLayer: 2,
            isLoaded: false,
            blockedCargoCells: new HashSet<GridCoord>());

        Assert.NotNull(selection);
        Assert.Equal("LIFT-02", selection.HoistId);
        Assert.Equal(new GridCoord(1, 1, 4), selection.SourceAccess);
        Assert.Equal(new GridCoord(2, 1, 4), selection.TargetAccess);
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservationAndRoutingTests"
```
Expected: FAIL（`SpaceReservationManager`、`RoutePlanner`、`HoistScheduler` 未定义）。

- [ ] **Step 3: 实现 `ReservationResourceKey`、`SpaceReservationManager`、`RoutePlanner` 与 `HoistScheduler`**

创建 `src/WcsDemo.Wcs/Routing/ReservationResourceKey.cs`：

```csharp
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>空间预约资源类型（对应设计文档 5.8.4 六类资源）。</summary>
public enum ReservationResourceType
{
    Cell,
    ChargingStation,
    Buffer,
    HoistAccess,
    HoistCabin,
    HoistShaft,
}

/// <summary>空间预约性质。</summary>
public enum ReservationKind
{
    /// <summary>车辆当前实际停靠占用的物理格。</summary>
    Physical,

    /// <summary>分段移动路径的前瞻预约窗口。</summary>
    Window,

    /// <summary>独占型资源（充电桩、提升机轿厢、井道、井道口等）。</summary>
    Exclusive,
}

/// <summary>不可变的空间预约资源键。</summary>
public readonly record struct ReservationResourceKey(
    ReservationResourceType Type,
    int Layer,
    int Row,
    int Column,
    string? HoistId)
{
    public static ReservationResourceKey Cell(GridCoord coord) =>
        new(ReservationResourceType.Cell, coord.Layer, coord.Row, coord.Column, null);

    public static ReservationResourceKey ChargingStation(int layer) =>
        new(ReservationResourceType.ChargingStation, layer, 0, 0, null);

    public static ReservationResourceKey Buffer(GridCoord coord) =>
        new(ReservationResourceType.Buffer, coord.Layer, coord.Row, coord.Column, null);

    public static ReservationResourceKey HoistAccess(string hoistId, int layer) =>
        new(ReservationResourceType.HoistAccess, layer, 0, 0, hoistId.ToUpperInvariant());

    public static ReservationResourceKey HoistCabin(string hoistId) =>
        new(ReservationResourceType.HoistCabin, 0, 0, 0, hoistId.ToUpperInvariant());

    public static ReservationResourceKey HoistShaft(string hoistId) =>
        new(ReservationResourceType.HoistShaft, 0, 0, 0, hoistId.ToUpperInvariant());

    public string ToKeyString() => Type switch
    {
        ReservationResourceType.Cell => $"Cell({Layer},{Row},{Column})",
        ReservationResourceType.ChargingStation => $"ChargingStation({Layer})",
        ReservationResourceType.Buffer => $"Buffer({Layer},{Row},{Column})",
        ReservationResourceType.HoistAccess => $"HoistAccess({HoistId},{Layer})",
        ReservationResourceType.HoistCabin => $"HoistCabin({HoistId})",
        ReservationResourceType.HoistShaft => $"HoistShaft({HoistId})",
        _ => Type.ToString(),
    };

    public override string ToString() => ToKeyString();
}

/// <summary>单条活动空间预约记录。</summary>
public sealed record ReservationEntry(
    ReservationResourceKey Resource,
    string DeviceId,
    long? TaskId,
    ReservationKind Kind,
    StepDirection Direction,
    DateTimeOffset AcquiredAt);
```

创建 `src/WcsDemo.Wcs/Routing/SpaceReservationManager.cs`：

```csharp
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>
/// 线程安全的内存空间预约管理器：管理 6 类空间资源、当前格 + 前方 2 格滑动窗口、
/// 相向冲突禁止与提升机跨层原子预留。
/// </summary>
public sealed class SpaceReservationManager
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<ReservationResourceKey, ReservationEntry> _reservations = new();

    public SpaceReservationManager(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void RegisterPhysicalCell(string deviceId, GridCoord coord, long? taskId = null)
    {
        var key = ReservationResourceKey.Cell(coord);
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_reservations.TryGetValue(key, out var existing)
                && !string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _reservations[key] = new ReservationEntry(
                key, deviceId, taskId, ReservationKind.Physical, StepDirection.None, now);
        }
    }

    public bool TryAcquireMoveWindow(
        string deviceId,
        long taskId,
        IReadOnlyList<GridCoord> remainingPath,
        int windowAhead,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        if (remainingPath.Count == 0)
            return true;

        var takeCount = Math.Min(remainingPath.Count, Math.Max(1, windowAhead) + 1);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            var planned = new List<(ReservationResourceKey Key, ReservationKind Kind, StepDirection Dir)>(takeCount);
            for (var i = 0; i < takeCount; i++)
            {
                var coord = remainingPath[i];
                var key = ReservationResourceKey.Cell(coord);
                var kind = i == 0 ? ReservationKind.Physical : ReservationKind.Window;
                var dir = i + 1 < remainingPath.Count
                    ? WcsGridTopology.GetDirection(coord, remainingPath[i + 1])
                    : (i > 0 ? WcsGridTopology.GetDirection(remainingPath[i - 1], coord) : StepDirection.None);

                // 充电桩若正在被他车充电占用，其他车不可进入该格
                var stationKey = new ReservationResourceKey(
                    ReservationResourceType.ChargingStation,
                    coord.Layer,
                    coord.Row,
                    coord.Column,
                    null);
                if (_reservations.TryGetValue(stationKey, out var stationHolder)
                    && !string.Equals(stationHolder.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    conflictResourceKey = stationKey.ToKeyString();
                    return false;
                }

                if (_reservations.TryGetValue(key, out var existing)
                    && !string.Equals(existing.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    // 任何他车物理占用/窗口预约或相向通行均阻止进入
                    conflictResourceKey = key.ToKeyString();
                    return false;
                }

                // 若同层相邻前方格上有他车正迎面驶来（即该邻居的下一步指向本路径格）也阻断相向
                if (dir != StepDirection.None && i + 1 < takeCount)
                {
                    var nextKey = ReservationResourceKey.Cell(remainingPath[i + 1]);
                    if (_reservations.TryGetValue(nextKey, out var nextExisting)
                        && !string.Equals(nextExisting.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                        && nextExisting.Direction == dir.Opposite())
                    {
                        conflictResourceKey = nextKey.ToKeyString();
                        return false;
                    }
                }

                planned.Add((key, kind, dir));
            }

            foreach (var (key, kind, dir) in planned)
            {
                _reservations[key] = new ReservationEntry(key, deviceId, taskId, kind, dir, now);
            }

            return true;
        }
    }

    public void AdvanceMoveWindow(string deviceId, GridCoord previousCoord, GridCoord currentCoord)
    {
        var prevKey = ReservationResourceKey.Cell(previousCoord);
        var currKey = ReservationResourceKey.Cell(currentCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (previousCoord != currentCoord
                && _reservations.TryGetValue(prevKey, out var prevEntry)
                && string.Equals(prevEntry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(prevKey);
            }

            if (_reservations.TryGetValue(currKey, out var currEntry)
                && string.Equals(currEntry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations[currKey] = currEntry with
                {
                    Kind = ReservationKind.Physical,
                    AcquiredAt = now,
                };
            }
            else if (!_reservations.ContainsKey(currKey))
            {
                _reservations[currKey] = new ReservationEntry(
                    currKey, deviceId, null, ReservationKind.Physical, StepDirection.None, now);
            }
        }
    }

    public void ReleaseUnusedWindow(string deviceId, GridCoord keepPhysicalCoord)
    {
        var keepKey = ReservationResourceKey.Cell(keepPhysicalCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            var toRemove = _reservations
                .Where(kv => string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                    && kv.Key.Type == ReservationResourceType.Cell
                    && kv.Key != keepKey)
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in toRemove)
                _reservations.Remove(key);

            if (_reservations.TryGetValue(keepKey, out var current)
                && string.Equals(current.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations[keepKey] = current with
                {
                    Kind = ReservationKind.Physical,
                    Direction = StepDirection.None,
                    AcquiredAt = now,
                };
            }
            else if (!_reservations.ContainsKey(keepKey))
            {
                _reservations[keepKey] = new ReservationEntry(
                    keepKey, deviceId, null, ReservationKind.Physical, StepDirection.None, now);
            }
        }
    }

    /// <summary>提升机换层原子预留：轿厢 + 目标层井道口 + 目标层井道口物理格。</summary>
    public bool TryAcquireHoistTransfer(
        string shuttleId,
        long taskId,
        string hoistId,
        int targetLayer,
        GridCoord targetAccessCoord,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        var cellKey = ReservationResourceKey.Cell(targetAccessCoord);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(cabinKey, shuttleId))
            {
                conflictResourceKey = cabinKey.ToKeyString();
                return false;
            }
            if (IsOccupiedByOther(accessKey, shuttleId))
            {
                conflictResourceKey = accessKey.ToKeyString();
                return false;
            }
            if (IsOccupiedByOther(cellKey, shuttleId))
            {
                conflictResourceKey = cellKey.ToKeyString();
                return false;
            }

            _reservations[cabinKey] = new ReservationEntry(
                cabinKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            _reservations[accessKey] = new ReservationEntry(
                accessKey, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            _reservations[cellKey] = new ReservationEntry(
                cellKey, shuttleId, taskId, ReservationKind.Window, StepDirection.None, now);
            return true;
        }
    }

    public bool TryAcquireHoistShaft(
        string hoistId,
        long taskId,
        int targetLayer,
        string? allowedShuttleAtTargetAccess,
        out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (IsOccupiedByOther(shaftKey, hoistId))
            {
                conflictResourceKey = shaftKey.ToKeyString();
                return false;
            }

            if (_reservations.TryGetValue(accessKey, out var accessHolder)
                && !string.Equals(accessHolder.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase)
                && (allowedShuttleAtTargetAccess is null
                    || !string.Equals(accessHolder.DeviceId, allowedShuttleAtTargetAccess, StringComparison.OrdinalIgnoreCase)))
            {
                conflictResourceKey = accessKey.ToKeyString();
                return false;
            }

            _reservations[shaftKey] = new ReservationEntry(
                shaftKey, hoistId, taskId, ReservationKind.Exclusive, StepDirection.None, now);
            return true;
        }
    }

    public void ReleaseHoistShaft(string hoistId)
    {
        var shaftKey = ReservationResourceKey.HoistShaft(hoistId);
        lock (_gate)
        {
            if (_reservations.TryGetValue(shaftKey, out var entry)
                && string.Equals(entry.DeviceId, hoistId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(shaftKey);
            }
        }
    }

    public void ReleaseHoistTransfer(string shuttleId, string hoistId, int targetLayer, GridCoord? keepPhysicalCoord = null)
    {
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        var accessKey = ReservationResourceKey.HoistAccess(hoistId, targetLayer);
        lock (_gate)
        {
            if (_reservations.TryGetValue(cabinKey, out var c)
                && string.Equals(c.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(cabinKey);
            }
            if (_reservations.TryGetValue(accessKey, out var a)
                && string.Equals(a.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove(accessKey);
            }

            if (keepPhysicalCoord.HasValue)
            {
                var cellKey = ReservationResourceKey.Cell(keepPhysicalCoord.Value);
                _reservations[cellKey] = new ReservationEntry(
                    cellKey, shuttleId, null, ReservationKind.Physical, StepDirection.None, _timeProvider.GetUtcNow());
            }
        }
    }

    public bool TryAcquireChargingStation(string shuttleId, long? taskId, GridCoord stationCoord, out string? conflictResourceKey)
    {
        conflictResourceKey = null;
        var key = new ReservationResourceKey(
            ReservationResourceType.ChargingStation,
            stationCoord.Layer,
            stationCoord.Row,
            stationCoord.Column,
            null);

        lock (_gate)
        {
            // 按 Layer 唯一索引查找充电桩占用
            var existing = _reservations.Values.FirstOrDefault(e =>
                e.Resource.Type == ReservationResourceType.ChargingStation
                && e.Resource.Layer == stationCoord.Layer);

            if (existing is not null && !string.Equals(existing.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
            {
                conflictResourceKey = existing.Resource.ToKeyString();
                return false;
            }

            if (existing is not null)
                _reservations.Remove(existing.Resource);

            _reservations[key] = new ReservationEntry(
                key, shuttleId, taskId, ReservationKind.Exclusive, StepDirection.None, _timeProvider.GetUtcNow());
            return true;
        }
    }

    public void ReleaseChargingStation(string shuttleId, int layer)
    {
        lock (_gate)
        {
            var keys = _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.ChargingStation
                    && e.Resource.Layer == layer
                    && string.Equals(e.DeviceId, shuttleId, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Resource)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public bool IsChargingStationOccupiedByOther(int layer, string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values.Any(e =>
                e.Resource.Type == ReservationResourceType.ChargingStation
                && e.Resource.Layer == layer
                && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public HashSet<GridCoord> GetOccupiedChargingStationCoords(string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.ChargingStation
                    && e.Resource.Row > 0
                    && e.Resource.Column > 0
                    && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(e => new GridCoord(e.Resource.Layer, e.Resource.Row, e.Resource.Column))
                .ToHashSet();
        }
    }

    public HashSet<GridCoord> GetOccupiedCellsByOthers(string excludeDeviceId)
    {
        lock (_gate)
        {
            return _reservations.Values
                .Where(e => e.Resource.Type == ReservationResourceType.Cell
                    && !string.Equals(e.DeviceId, excludeDeviceId, StringComparison.OrdinalIgnoreCase))
                .Select(e => new GridCoord(e.Resource.Layer, e.Resource.Row, e.Resource.Column))
                .ToHashSet();
        }
    }

    public bool IsHoistCabinFree(string hoistId, string? allowedDeviceId = null)
    {
        var cabinKey = ReservationResourceKey.HoistCabin(hoistId);
        lock (_gate)
        {
            return !_reservations.TryGetValue(cabinKey, out var entry)
                || (allowedDeviceId is not null
                    && string.Equals(entry.DeviceId, allowedDeviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void ReleasePhysicalCell(string deviceId)
    {
        lock (_gate)
        {
            var keys = _reservations
                .Where(kv => kv.Key.Type == ReservationResourceType.Cell
                    && string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public void ReleaseAllForDevice(string deviceId)
    {
        lock (_gate)
        {
            var keys = _reservations
                .Where(kv => string.Equals(kv.Value.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
                _reservations.Remove(key);
        }
    }

    public void ClearAll()
    {
        lock (_gate)
            _reservations.Clear();
    }

    public IReadOnlyList<ReservationEntry> GetSnapshot()
    {
        lock (_gate)
            return _reservations.Values
                .OrderBy(e => e.Resource.ToKeyString(), StringComparer.Ordinal)
                .ToArray();
    }

    private bool IsOccupiedByOther(ReservationResourceKey key, string deviceId) =>
        _reservations.TryGetValue(key, out var entry)
        && !string.Equals(entry.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
}
```

创建 `src/WcsDemo.Wcs/Routing/RoutePlanner.cs`：

```csharp
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>同层网格 BFS 避障寻路器（载货库位障碍 + 充电桩避让 + 优先无冲突绕行）。</summary>
public sealed class RoutePlanner
{
    public IReadOnlyList<GridCoord>? FindPath(
        WcsGridTopology topology,
        GridCoord start,
        GridCoord goal,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        IReadOnlySet<GridCoord> occupiedChargingStations,
        IReadOnlySet<GridCoord>? dynamicAvoidCells = null,
        bool preferConflictFree = true,
        bool allowFallbackOnDynamicBlock = true)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(blockedCargoCells);
        ArgumentNullException.ThrowIfNull(occupiedChargingStations);

        if (start.Layer != goal.Layer || !topology.Contains(start) || !topology.Contains(goal))
            return null;

        if (start == goal)
            return [start];

        if (preferConflictFree && dynamicAvoidCells is { Count: > 0 })
        {
            var conflictFree = RunBfs(topology, start, goal, isLoaded, blockedCargoCells, occupiedChargingStations, dynamicAvoidCells);
            if (conflictFree is not null || !allowFallbackOnDynamicBlock)
                return conflictFree;
        }

        return RunBfs(topology, start, goal, isLoaded, blockedCargoCells, occupiedChargingStations, dynamicAvoidCells: null);
    }

    private static IReadOnlyList<GridCoord>? RunBfs(
        WcsGridTopology topology,
        GridCoord start,
        GridCoord goal,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        IReadOnlySet<GridCoord> occupiedChargingStations,
        IReadOnlySet<GridCoord>? dynamicAvoidCells)
    {
        var queue = new Queue<GridCoord>();
        var visited = new HashSet<GridCoord> { start };
        var parent = new Dictionary<GridCoord, GridCoord>();
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in topology.GetNeighbors(current))
            {
                if (visited.Contains(next))
                    continue;

                if (next != goal)
                {
                    if (occupiedChargingStations.Contains(next))
                        continue;

                    if (isLoaded && blockedCargoCells.Contains(next))
                        continue;

                    if (dynamicAvoidCells is not null && dynamicAvoidCells.Contains(next))
                        continue;
                }
                else
                {
                    // 终点若是被他车充电占用的充电桩也不允许进入
                    if (occupiedChargingStations.Contains(next))
                        continue;
                }

                visited.Add(next);
                parent[next] = current;

                if (next == goal)
                {
                    var path = new List<GridCoord> { next };
                    while (path[^1] != start)
                        path.Add(parent[path[^1]]);
                    path.Reverse();
                    return path;
                }

                queue.Enqueue(next);
            }
        }

        return null;
    }
}
```

创建 `src/WcsDemo.Wcs/Routing/HoistScheduler.cs`：

```csharp
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>提升机选型结果。</summary>
public sealed record HoistSelection(
    string HoistId,
    GridCoord SourceAccess,
    GridCoord TargetAccess,
    int Score);

/// <summary>多提升机综合选型策略：空闲优先 + 车到井道口 BFS 距离 + 轿厢层差。</summary>
public sealed class HoistScheduler
{
    private readonly RoutePlanner _routePlanner;
    private readonly SpaceReservationManager _reservations;
    private readonly DeviceStateStore _stateStore;

    public HoistScheduler(
        RoutePlanner routePlanner,
        SpaceReservationManager reservations,
        DeviceStateStore stateStore)
    {
        _routePlanner = routePlanner;
        _reservations = reservations;
        _stateStore = stateStore;
    }

    public HoistSelection? SelectBestHoist(
        WcsGridTopology topology,
        string shuttleId,
        GridCoord shuttleCoord,
        int sourceLayer,
        int targetLayer,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(shuttleId);
        var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(shuttleId);

        HoistSelection? best = null;
        foreach (var lift in topology.GetLifts())
        {
            var srcAccess = topology.GetHoistAccess(lift.DeviceId, sourceLayer);
            var dstAccess = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (!srcAccess.HasValue || !dstAccess.HasValue)
                continue;

            var liftState = _stateStore.TryGet(lift.DeviceId);
            if (liftState is not null && liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            var pathToHoist = _routePlanner.FindPath(
                topology,
                shuttleCoord,
                srcAccess.Value,
                isLoaded,
                blockedCargoCells,
                occupiedStations,
                dynamicAvoid,
                preferConflictFree: true,
                allowFallbackOnDynamicBlock: true);

            if (pathToHoist is null)
                continue;

            var distance = pathToHoist.Count - 1;
            var liftLayer = liftState?.Position?.Layer ?? lift.Layer;
            var layerDiff = Math.Abs(liftLayer - sourceLayer);

            var busyPenalty = 0;
            if (!_reservations.IsHoistCabinFree(lift.DeviceId, shuttleId))
                busyPenalty += 500;
            if (liftState is { State: DeviceRunState.Busy })
                busyPenalty += 200;

            var score = busyPenalty + distance + layerDiff * 2;
            if (best is null || score < best.Score)
                best = new HoistSelection(lift.DeviceId, srcAccess.Value, dstAccess.Value, score);
        }

        return best;
    }
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~SpaceReservationAndRoutingTests"
```
Expected: PASS（4 个测试全部通过）。

- [ ] **Step 5: 提交 Task 3**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Routing WcsDemoSolution/tests/WcsDemo.Wcs.Tests/SpaceReservationAndRoutingTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 实现空间预约管理器、BFS 避障寻路与多提升机选型" }
```


---

### Task 4: 设备 TCP 驱动层 (`TcpDeviceConnection` & `DeviceClientManager`)

**Files:**
- Create: `src/WcsDemo.Wcs/Drivers/DeviceChannelEvent.cs`
- Create: `src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs`
- Create: `src/WcsDemo.Wcs/Drivers/TcpDeviceConnection.cs`
- Create: `src/WcsDemo.Wcs/Drivers/DeviceClientManager.cs`
- Create: `tests/WcsDemo.Wcs.Tests/DeviceClientManagerTests.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts.Protocol.*`（`Envelope`、`LengthPrefixCodec`、`MessageType`、`ProtocolJson`、`TaskRequestPayload`、`TaskAcceptedPayload`、`TaskCompletedPayload`、`TaskFailedPayload`、`StatusReportPayload`、`HeartbeatPayload`、`ClearFaultPayload`、`StatusQueryPayload`）、`WcsDemo.Contracts.Devices.DeviceStatus`、`WcsDemo.Domain.Layout.DeviceKind`、`WcsOptions`、`TimeProvider`
- Produces:
  - `DeviceEndpoint(string DeviceId, DeviceKind Kind, int Port)`
  - `DeviceChannelEvent` 及 7 个子类：`DeviceConnectedEvent`、`DeviceDisconnectedEvent`、`DeviceStatusReportedEvent`、`DeviceTaskAcceptedEvent`、`DeviceTaskCompletedEvent`、`DeviceTaskFailedEvent`、`EngineWakeupEvent`
  - `IDeviceClientManager`：`ChannelReader<DeviceChannelEvent> Events`、`PostWakeup`、`SyncDevicesAsync`、`SendTaskRequestAsync`、`SendClearFaultAsync`、`SendStatusQueryAsync`、`IsConnected`、`GetConnectedCount`
  - `TcpDeviceConnection`、`DeviceClientManager`

- [ ] **Step 1: 编写 Task 4 失败测试（建连状态推送、`CorrelationId` 任务执行、心跳超时断线与重连）**

创建 `tests/WcsDemo.Wcs.Tests/DeviceClientManagerTests.cs`：

```csharp
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using WcsDemo.Domain.Layout;
using WcsDemo.Wcs.Drivers;
using SimGridCellType = WcsDemo.DeviceSimulator.Layout.GridCellType;
using SimGridDirection = WcsDemo.DeviceSimulator.Layout.GridDirection;

namespace WcsDemo.Wcs.Tests;

public sealed class DeviceClientManagerTests
{
    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<T> WaitForEventAsync<T>(
        ChannelReader<DeviceChannelEvent> reader,
        TimeSpan timeout,
        Func<T, bool>? predicate = null)
        where T : DeviceChannelEvent
    {
        using var cts = new CancellationTokenSource(timeout);
        while (await reader.WaitToReadAsync(cts.Token))
        {
            while (reader.TryRead(out var ev))
            {
                if (ev is T typed && (predicate is null || predicate(typed)))
                    return typed;
            }
        }

        throw new TimeoutException($"等待事件 {typeof(T).Name} 超时");
    }

    [Fact]
    public async Task ConnectAndSendTaskRequest_CorrelatesAcceptedAndCompleted()
    {
        var port = GetFreePort();
        var layout = new SimulatorLayout(
            1,
            new WarehouseSpec(2, 2, 1),
            [
                new DeviceSpec("SHUTTLE-01", DeviceType.Shuttle, port, Row: 1, Column: 2, Layer: 1, InitialBattery: 85),
                new DeviceSpec("LIFT-01", DeviceType.Lift, GetFreePort(), Row: 1, Column: 1, Layer: 1),
            ],
            [])
        {
            Grid = new GridSpec
            {
                Cells =
                [
                    new GridCellSpec(1, 1, 1, SimGridCellType.HoistAccess, [SimGridDirection.East, SimGridDirection.South]),
                    new GridCellSpec(1, 1, 2, SimGridCellType.ChargingStation, [SimGridDirection.West, SimGridDirection.South]),
                    new GridCellSpec(1, 2, 1, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.East]),
                    new GridCellSpec(1, 2, 2, SimGridCellType.Location, [SimGridDirection.North, SimGridDirection.West]),
                ],
            },
            Simulation = new SimulationParameters
            {
                TravelSecondsPerCell = 0.05,
                FaultInjection = new FaultInjectionOptions { RandomFailureRate = 0 },
            },
        };

        var registry = new DeviceRegistry();
        var faultInjector = new FaultInjector(layout.Simulation.FaultInjection);
        registry.Replace(DeviceFactory.Create(layout, faultInjector));

        await using var server = new DeviceTcpServer(
            NullLogger<DeviceTcpServer>.Instance,
            registry,
            Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
        await server.StartAsync([port]);

        using var tickCts = new CancellationTokenSource();
        var tickLoop = Task.Run(async () =>
        {
            while (!tickCts.IsCancellationRequested)
            {
                foreach (var device in registry.All)
                {
                    foreach (var ev in device.Tick(TimeSpan.FromMilliseconds(20)))
                    {
                        if (ev is TaskCompletedEvent completed)
                        {
                            server.SendToPort(port, Envelope.Create(
                                MessageType.TaskCompleted, completed.DeviceId,
                                new TaskCompletedPayload(completed.StepId), completed.StepId));
                        }
                        else if (ev is DeviceStatusChangedEvent statusChanged)
                        {
                            server.SendToPort(port, Envelope.Create(
                                MessageType.StatusReport, statusChanged.DeviceId,
                                new StatusReportPayload(statusChanged.Status)));
                        }
                    }
                }
                await Task.Delay(20, tickCts.Token);
            }
        });

        await using var clientManager = new DeviceClientManager(
            Options.Create(new WcsOptions
            {
                SimulatorHost = "127.0.0.1",
                HeartbeatIntervalSeconds = 1,
                HeartbeatTimeoutSeconds = 9,
                ReconnectDelaySeconds = 1,
                ConnectTimeoutSeconds = 3,
            }),
            TimeProvider.System,
            NullLoggerFactory.Instance);

        await clientManager.SyncDevicesAsync(
            [new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, port)],
            CancellationToken.None);

        await WaitForEventAsync<DeviceConnectedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));
        var initialReport = await WaitForEventAsync<DeviceStatusReportedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));
        Assert.Equal(85, initialReport.Status.BatteryLevel);
        Assert.True(clientManager.IsConnected("SHUTTLE-01"));

        var sent = await clientManager.SendTaskRequestAsync(
            "SHUTTLE-01",
            "step-1001",
            DeviceCommands.MoveTo,
            new { row = 2, column = 2 },
            CancellationToken.None);
        Assert.True(sent);

        var accepted = await WaitForEventAsync<DeviceTaskAcceptedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5), e => e.CorrelationId == "step-1001");
        Assert.Equal("SHUTTLE-01", accepted.DeviceId);

        var completedEv = await WaitForEventAsync<DeviceTaskCompletedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5), e => e.CorrelationId == "step-1001");
        Assert.Equal("SHUTTLE-01", completedEv.DeviceId);

        // 主动查询状态验证 CorrelationId 透传
        Assert.True(await clientManager.SendStatusQueryAsync("SHUTTLE-01", "query-1", CancellationToken.None));
        var queried = await WaitForEventAsync<DeviceStatusReportedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5),
            e => e.Status.Position == new Position(2, 2, 1));
        Assert.Equal(DeviceState.Idle, queried.Status.State);

        tickCts.Cancel();
        try { await tickLoop; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task SilentServer_TriggersHeartbeatTimeoutAndDisconnectedEvent()
    {
        var port = GetFreePort();
        using var silentListener = new TcpListener(IPAddress.Loopback, port);
        silentListener.Start();
        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var acceptTask = silentListener.AcceptTcpClientAsync(acceptCts.Token).AsTask();

        var time = new TestTimeProvider();
        await using var clientManager = new DeviceClientManager(
            Options.Create(new WcsOptions
            {
                SimulatorHost = "127.0.0.1",
                HeartbeatIntervalSeconds = 3,
                HeartbeatTimeoutSeconds = 9,
                ReconnectDelaySeconds = 10,
                ConnectTimeoutSeconds = 3,
            }),
            time,
            NullLoggerFactory.Instance);

        await clientManager.SyncDevicesAsync(
            [new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, port)],
            CancellationToken.None);

        using var serverClient = await acceptTask;
        await WaitForEventAsync<DeviceConnectedEvent>(clientManager.Events, TimeSpan.FromSeconds(5));

        // 推进 10 秒（超过 9 秒心跳超时），触发心跳定时器检查并断开
        time.Advance(TimeSpan.FromSeconds(10));

        var disconnected = await WaitForEventAsync<DeviceDisconnectedEvent>(
            clientManager.Events, TimeSpan.FromSeconds(5));
        Assert.Equal("SHUTTLE-01", disconnected.DeviceId);
        Assert.Contains("TIMEOUT", disconnected.Reason, StringComparison.OrdinalIgnoreCase);
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~DeviceClientManagerTests"
```
Expected: FAIL（`DeviceClientManager`、`TcpDeviceConnection`、`DeviceChannelEvent` 未定义）。

- [ ] **Step 3: 实现 `DeviceChannelEvent`、`IDeviceClientManager`、`TcpDeviceConnection` 与 `DeviceClientManager`**

创建 `src/WcsDemo.Wcs/Drivers/DeviceChannelEvent.cs`：

```csharp
using WcsDemo.Contracts.Devices;

namespace WcsDemo.Wcs.Drivers;

/// <summary>WCS 引擎统一事件通道基类（所有 TCP 报文与控制唤醒均汇聚到单消费循环）。</summary>
public abstract record DeviceChannelEvent(DateTimeOffset OccurredAt);

public sealed record DeviceConnectedEvent(
    string DeviceId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record DeviceDisconnectedEvent(
    string DeviceId,
    string Reason,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record DeviceStatusReportedEvent(
    string DeviceId,
    DeviceStatus Status,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record DeviceTaskAcceptedEvent(
    string DeviceId,
    string CorrelationId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record DeviceTaskCompletedEvent(
    string DeviceId,
    string CorrelationId,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record DeviceTaskFailedEvent(
    string DeviceId,
    string CorrelationId,
    string ErrorCode,
    string Message,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);

public sealed record EngineWakeupEvent(
    string Reason,
    DateTimeOffset OccurredAt) : DeviceChannelEvent(OccurredAt);
```

创建 `src/WcsDemo.Wcs/Drivers/IDeviceClientManager.cs`：

```csharp
using System.Threading.Channels;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wcs.Drivers;

/// <summary>设备 TCP 连接端点定义。</summary>
public sealed record DeviceEndpoint(string DeviceId, DeviceKind Kind, int Port);

/// <summary>WCS 设备通信驱动门面（支持真实 TCP 与测试替身）。</summary>
public interface IDeviceClientManager : IAsyncDisposable
{
    ChannelReader<DeviceChannelEvent> Events { get; }

    void PostWakeup(string reason);

    Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken);

    Task<bool> SendTaskRequestAsync(
        string deviceId,
        string correlationId,
        string command,
        object args,
        CancellationToken cancellationToken);

    Task<bool> SendClearFaultAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    Task<bool> SendStatusQueryAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken);

    bool IsConnected(string deviceId);

    int GetConnectedCount();
}
```

创建 `src/WcsDemo.Wcs/Drivers/TcpDeviceConnection.cs`：

```csharp
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;

namespace WcsDemo.Wcs.Drivers;

/// <summary>
/// 单设备独立 TCP 长连接：负责建连/重连、长度前缀帧编解码、
/// 每 3 秒心跳发送与 9 秒无帧超时判定，将报文转为 <see cref="DeviceChannelEvent"/>。
/// </summary>
public sealed class TcpDeviceConnection : IAsyncDisposable
{
    private readonly DeviceEndpoint _endpoint;
    private readonly WcsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ChannelWriter<DeviceChannelEvent> _events;
    private readonly ILogger _logger;
    private readonly Lock _sendGate = new();

    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private Channel<Envelope>? _outbox;
    private volatile bool _isConnected;
    private long _lastReceivedTicks;

    public TcpDeviceConnection(
        DeviceEndpoint endpoint,
        WcsOptions options,
        TimeProvider timeProvider,
        ChannelWriter<DeviceChannelEvent> events,
        ILogger logger)
    {
        _endpoint = endpoint;
        _options = options;
        _timeProvider = timeProvider;
        _events = events;
        _logger = logger;
    }

    public string DeviceId => _endpoint.DeviceId;

    public int Port => _endpoint.Port;

    public bool IsConnected => _isConnected;

    public void Start()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        _runTask = RunLoopAsync(_cts.Token);
    }

    public bool TryEnqueue(Envelope envelope)
    {
        lock (_sendGate)
        {
            if (!_isConnected || _outbox is null)
                return false;

            return _outbox.Writer.TryWrite(envelope);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is null)
            return;

        _cts.Cancel();
        lock (_sendGate)
            _outbox?.Writer.TryComplete();

        if (_runTask is not null)
        {
            try
            {
                await _runTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts.Dispose();
        _cts = null;
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        var reconnectDelay = TimeSpan.FromSeconds(Math.Max(1, _options.ReconnectDelaySeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            var disconnectReason = "CONNECTION_CLOSED";
            try
            {
                using var tcp = new TcpClient { NoDelay = true };
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                connectCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.ConnectTimeoutSeconds)));

                await tcp.ConnectAsync(_options.SimulatorHost, _endpoint.Port, connectCts.Token);

                var outbox = Channel.CreateUnbounded<Envelope>(new UnboundedChannelOptions { SingleReader = true });
                lock (_sendGate)
                {
                    _outbox = outbox;
                    _isConnected = true;
                }

                Interlocked.Exchange(ref _lastReceivedTicks, _timeProvider.GetUtcNow().UtcTicks);
                _events.TryWrite(new DeviceConnectedEvent(_endpoint.DeviceId, _timeProvider.GetUtcNow()));
                _logger.LogInformation("设备 {DeviceId} 已连接 {Host}:{Port}",
                    _endpoint.DeviceId, _options.SimulatorHost, _endpoint.Port);

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var stream = tcp.GetStream();

                var readTask = ReadLoopAsync(stream, sessionCts.Token);
                var writeTask = WriteLoopAsync(stream, outbox, sessionCts.Token);
                var heartbeatTask = HeartbeatLoopAsync(outbox, sessionCts.Token);

                var completed = await Task.WhenAny(readTask, writeTask, heartbeatTask);
                if (completed == heartbeatTask && heartbeatTask.IsCompletedSuccessfully)
                    disconnectReason = "HEARTBEAT_TIMEOUT";

                sessionCts.Cancel();
                outbox.Writer.TryComplete();

                try
                {
                    await Task.WhenAll(readTask, writeTask, heartbeatTask);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException
                    or EndOfStreamException or InvalidDataException or JsonException or ObjectDisposedException)
                {
                    if (disconnectReason == "CONNECTION_CLOSED" && ex is not OperationCanceledException)
                        disconnectReason = ex.GetType().Name;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                disconnectReason = ex.GetType().Name;
                _logger.LogDebug(ex, "设备 {DeviceId} 连接 {Host}:{Port} 失败，等待重连",
                    _endpoint.DeviceId, _options.SimulatorHost, _endpoint.Port);
            }
            finally
            {
                var wasConnected = _isConnected;
                lock (_sendGate)
                {
                    _isConnected = false;
                    _outbox?.Writer.TryComplete();
                    _outbox = null;
                }

                if (wasConnected)
                {
                    _events.TryWrite(new DeviceDisconnectedEvent(
                        _endpoint.DeviceId, disconnectReason, _timeProvider.GetUtcNow()));
                    _logger.LogWarning("设备 {DeviceId} 断开连接：{Reason}", _endpoint.DeviceId, disconnectReason);
                }
            }

            if (stoppingToken.IsCancellationRequested)
                break;

            try
            {
                await Task.Delay(reconnectDelay, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var envelope = await LengthPrefixCodec.ReadAsync(stream, ct);
            if (envelope is null)
                return;

            // 收到任意合法报文（含 DeviceId="SIMULATOR" 的心跳）即刷新连接存活时间戳
            Interlocked.Exchange(ref _lastReceivedTicks, _timeProvider.GetUtcNow().UtcTicks);
            HandleInboundEnvelope(envelope);
        }
    }

    private async Task WriteLoopAsync(NetworkStream stream, Channel<Envelope> outbox, CancellationToken ct)
    {
        await foreach (var envelope in outbox.Reader.ReadAllAsync(ct))
        {
            var frame = LengthPrefixCodec.Encode(envelope);
            await stream.WriteAsync(frame, ct);
            _logger.LogDebug("→ {MessageType} {DeviceId} (corr={CorrelationId})",
                envelope.MessageType, envelope.DeviceId, envelope.CorrelationId);
        }
    }

    private async Task HeartbeatLoopAsync(Channel<Envelope> outbox, CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.HeartbeatIntervalSeconds));
        var timeout = TimeSpan.FromSeconds(Math.Max(2, _options.HeartbeatTimeoutSeconds));

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(interval, _timeProvider, ct);

            var now = _timeProvider.GetUtcNow();
            var lastTicks = Interlocked.Read(ref _lastReceivedTicks);
            var elapsed = now - new DateTimeOffset(lastTicks, TimeSpan.Zero);
            if (elapsed >= timeout)
            {
                _logger.LogWarning("设备 {DeviceId} 超过 {Timeout}s 未收到报文，判定掉线",
                    _endpoint.DeviceId, timeout.TotalSeconds);
                return;
            }

            var hb = Envelope.Create(MessageType.Heartbeat, _endpoint.DeviceId, new HeartbeatPayload());
            outbox.Writer.TryWrite(hb);
        }
    }

    private void HandleInboundEnvelope(Envelope envelope)
    {
        var now = _timeProvider.GetUtcNow();
        switch (envelope.MessageType)
        {
            case MessageType.Heartbeat:
                break;

            case MessageType.StatusReport:
            {
                var payload = envelope.Payload.Deserialize<StatusReportPayload>(ProtocolJson.Options);
                if (payload?.Status is not null)
                    _events.TryWrite(new DeviceStatusReportedEvent(payload.Status.DeviceId, payload.Status, now));
                break;
            }

            case MessageType.TaskAccepted:
            {
                var payload = envelope.Payload.Deserialize<TaskAcceptedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId;
                if (!string.IsNullOrWhiteSpace(corr))
                    _events.TryWrite(new DeviceTaskAcceptedEvent(envelope.DeviceId, corr, now));
                break;
            }

            case MessageType.TaskCompleted:
            {
                var payload = envelope.Payload.Deserialize<TaskCompletedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId;
                if (!string.IsNullOrWhiteSpace(corr))
                    _events.TryWrite(new DeviceTaskCompletedEvent(envelope.DeviceId, corr, now));
                break;
            }

            case MessageType.TaskFailed:
            {
                var payload = envelope.Payload.Deserialize<TaskFailedPayload>(ProtocolJson.Options);
                var corr = envelope.CorrelationId ?? payload?.StepId ?? string.Empty;
                var errorCode = payload?.ErrorCode ?? "DEVICE_FAILED";
                var message = payload?.Message ?? "设备执行失败";
                _events.TryWrite(new DeviceTaskFailedEvent(envelope.DeviceId, corr, errorCode, message, now));
                break;
            }

            default:
                _logger.LogWarning("收到未知消息类型 {MessageType} 来自 {DeviceId}",
                    envelope.MessageType, envelope.DeviceId);
                break;
        }
    }
}
```

创建 `src/WcsDemo.Wcs/Drivers/DeviceClientManager.cs`：

```csharp
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;

namespace WcsDemo.Wcs.Drivers;

/// <summary>管理全部设备 TCP 连接与按设备 Id 路由出站指令。</summary>
public sealed class DeviceClientManager : IDeviceClientManager
{
    private readonly WcsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DeviceClientManager> _logger;
    private readonly Channel<DeviceChannelEvent> _events =
        Channel.CreateUnbounded<DeviceChannelEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<string, TcpDeviceConnection> _connections =
        new(StringComparer.OrdinalIgnoreCase);

    public DeviceClientManager(
        IOptions<WcsOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<DeviceClientManager>();
    }

    public ChannelReader<DeviceChannelEvent> Events => _events.Reader;

    public void PostWakeup(string reason) =>
        _events.Writer.TryWrite(new EngineWakeupEvent(reason, _timeProvider.GetUtcNow()));

    public async Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var oldConnections = _connections.Values.ToList();
        _connections.Clear();
        foreach (var old in oldConnections)
            await old.DisposeAsync();

        foreach (var endpoint in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var conn = new TcpDeviceConnection(
                endpoint,
                _options,
                _timeProvider,
                _events.Writer,
                _loggerFactory.CreateLogger<TcpDeviceConnection>());
            if (_connections.TryAdd(endpoint.DeviceId, conn))
                conn.Start();
        }

        _logger.LogInformation("设备连接池已同步，共 {Count} 台设备", _connections.Count);
    }

    public Task<bool> SendTaskRequestAsync(
        string deviceId,
        string correlationId,
        string command,
        object args,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.TaskRequest,
            deviceId,
            TaskRequestPayload.For(command, args),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    public Task<bool> SendClearFaultAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.ClearFault,
            deviceId,
            new ClearFaultPayload(),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    public Task<bool> SendStatusQueryAsync(
        string deviceId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!_connections.TryGetValue(deviceId, out var conn))
            return Task.FromResult(false);

        var envelope = Envelope.Create(
            MessageType.StatusQuery,
            deviceId,
            new StatusQueryPayload(),
            correlationId);

        return Task.FromResult(conn.TryEnqueue(envelope));
    }

    public bool IsConnected(string deviceId) =>
        _connections.TryGetValue(deviceId, out var conn) && conn.IsConnected;

    public int GetConnectedCount() =>
        _connections.Values.Count(c => c.IsConnected);

    public async ValueTask DisposeAsync()
    {
        var list = _connections.Values.ToList();
        _connections.Clear();
        foreach (var conn in list)
            await conn.DisposeAsync();
        _events.Writer.TryComplete();
    }
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~DeviceClientManagerTests"
```
Expected: PASS（2 个测试全部通过）。

- [ ] **Step 5: 提交 Task 4**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Drivers WcsDemoSolution/tests/WcsDemo.Wcs.Tests/DeviceClientManagerTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 实现每设备独立 TCP 驱动连接、心跳保活与事件通道" }
```


---

### Task 5: 7 类任务编排器 (`TransferTaskOrchestrator`) 与电量/充电调度器 (`BatteryChargeScheduler`)

**Files:**
- Create: `src/WcsDemo.Wcs/Engine/ExecutionStage.cs`
- Create: `src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs`
- Create: `src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs`
- Create: `tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`

**Interfaces:**
- Consumes: `WcsGridTopology`、`GridCoord`、`DeviceStateStore`、`SpaceReservationManager`、`RoutePlanner`、`HoistScheduler`、`WcsOptions`、`WcsDemo.Domain.Layout.*`（`ChargingPolicy`、`ChargingPriority`、`DeviceKind`）、`WcsDemo.Domain.Wcs.*`（`TransferTask`、`TransferTaskType`、`DeviceRunState`、`DeviceChargingState`）
- Produces:
  - `ExecutionStage` 及 6 个子类：`ConveyorTransferStage`、`LiftMoveStage`、`ShuttleMoveStage`、`ShuttleForkStage`、`HoistTransferStage`、`ShuttleExitHoistStage`
  - `HoistTransferSubState`、`MoveSession`、`TaskExecutionContext`
  - `TransferTaskOrchestrator`：`SelectShuttleForTask`、`BuildStagesForNewTask`、`BuildStagesForRecovery`
  - `BatteryAction`、`CreateChargeTaskAction`、`CreateLeaveChargerTaskAction`、`StandbyUnavailableAction`、`BatteryChargeScheduler`（`ResolvePolicy`、`CanAcceptNewWork`、`ToTaskPriority`、`EvaluateShuttles`）

- [ ] **Step 1: 编写 Task 5 失败测试（7 类任务拆解、跨层换层、重启恢复在轿厢/已载货、低电量门禁与离桩）**

创建 `tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Tests;

public sealed class OrchestratorAndBatteryTests
{
    private static (
        WcsGridTopology Topology,
        TestTimeProvider Time,
        DeviceStateStore Store,
        SpaceReservationManager Reservations,
        TransferTaskOrchestrator Orchestrator,
        BatteryChargeScheduler Battery) CreateContext()
    {
        var topology = TopologyAndStateStoreTests.CreateSampleTopology();
        var time = new TestTimeProvider();
        var store = new DeviceStateStore(time);
        store.ResetForLayout(topology);
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 4, 2), 85));
        store.ApplyStatusReport(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        store.ApplyStatusReport(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 2)));

        var reservations = new SpaceReservationManager(time);
        var planner = new RoutePlanner();
        var hoistScheduler = new HoistScheduler(planner, reservations, store);
        var options = Microsoft.Extensions.Options.Options.Create(new WcsOptions());
        var orchestrator = new TransferTaskOrchestrator(planner, hoistScheduler, reservations, store, options);
        var battery = new BatteryChargeScheduler(store, reservations);
        return (topology, time, store, reservations, orchestrator, battery);
    }

    [Fact]
    public void BuildStagesForNewTask_InboundCrossLayer_BuildsConveyorLiftAndShuttleStages()
    {
        var (topology, _, _, _, orchestrator, _) = CreateContext();
        var task = new TransferTask("TSK-IN-1", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C03-L02", "IN-001");

        var stages = orchestrator.BuildStagesForNewTask(
            topology, task, "SHUTTLE-02", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is ConveyorTransferStage { FromSegment: 1, ToSegment: 6 });
        Assert.Contains(stages, s => s is LiftMoveStage { TargetLayer: 2 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 2, Row: 2, Column: 3 } });
    }

    [Fact]
    public void BuildStagesForNewTask_CrossLayerMove_IncludesHoistTransferStage()
    {
        var (topology, _, _, _, orchestrator, _) = CreateContext();
        var task = new TransferTask("TSK-MV-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C04-L02", "MOV-001");

        var stages = orchestrator.BuildStagesForNewTask(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: true, Target: { Layer: 1, Row: 2, Column: 1 } });
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.Contains(stages, s => s is ShuttleForkStage { IsFetch: false, Target: { Layer: 2, Row: 2, Column: 4 } });
    }

    [Fact]
    public void BuildStagesForRecovery_ShuttleInsideHoistAndLoaded_StartsWithExitHoistThenStore()
    {
        var (topology, _, store, _, orchestrator, _) = CreateContext();
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 1, 1), 70, ChargingState.NotCharging,
            IsLoaded: true, InHoist: true, HoistId: "LIFT-01"));

        var task = new TransferTask("TSK-MV-REC", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C04-L02", "MOV-002");

        var stages = orchestrator.BuildStagesForRecovery(
            topology, task, "SHUTTLE-01", new HashSet<GridCoord>());

        Assert.NotNull(stages);
        Assert.IsType<ShuttleExitHoistStage>(stages[0]);
        Assert.Contains(stages, s => s is HoistTransferStage { SourceLayer: 1, TargetLayer: 2 });
        Assert.DoesNotContain(stages, s => s is ShuttleForkStage { IsFetch: true });
        Assert.IsType<ShuttleForkStage>(stages[^1]);
        var lastFork = (ShuttleForkStage)stages[^1];
        Assert.False(lastFork.IsFetch);
        Assert.Equal(new GridCoord(2, 2, 4), lastFork.Target);
    }

    [Fact]
    public void BatteryChargeScheduler_EnforcesThresholdsAndGeneratesChargeAndLeaveActions()
    {
        var (topology, _, store, _, _, battery) = CreateContext();
        var globalPolicy = new ChargingPolicy(lowBatteryThreshold: 20, criticalBatteryThreshold: 10, targetChargeLevel: 90);
        IReadOnlyDictionary<string, ChargingPolicy> policies = new Dictionary<string, ChargingPolicy>();

        // 15% 低于 LowBatteryThreshold (20%)，不接普通搬运单但会生成自动充电任务
        store.ApplyStatusReport(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 15));
        var shuttle1 = store.TryGet("SHUTTLE-01")!;
        Assert.False(battery.CanAcceptNewWork(shuttle1, globalPolicy));

        // SHUTTLE-02 停在充电桩且已充满
        store.ApplyStatusReport(new DeviceStatus(
            "SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle,
            new Position(1, 3, 2), 90, ChargingState.FullyCharged));

        var actions = battery.EvaluateShuttles(
            topology,
            globalPolicy,
            policies,
            busyShuttleIds: new HashSet<string>(),
            activeChargeShuttleIds: new HashSet<string>());

        Assert.Contains(actions, a => a is CreateChargeTaskAction { DeviceId: "SHUTTLE-01", TargetStationCode: "CHG-L01" });
        Assert.Contains(actions, a => a is CreateLeaveChargerTaskAction { DeviceId: "SHUTTLE-02" });
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~OrchestratorAndBatteryTests"
```
Expected: FAIL（`ExecutionStage`、`TransferTaskOrchestrator`、`BatteryChargeScheduler` 未定义）。

- [ ] **Step 3: 实现 `ExecutionStage`、`TransferTaskOrchestrator` 与 `BatteryChargeScheduler`**

创建 `src/WcsDemo.Wcs/Engine/ExecutionStage.cs`：

```csharp
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>任务逻辑执行阶段基类（由 WcsEngine 逐阶段按格展开下发）。</summary>
public abstract record ExecutionStage;

public sealed record ConveyorTransferStage(
    string ConveyorId,
    int FromSegment,
    int ToSegment,
    GridCoord? VisualCoord) : ExecutionStage;

public sealed record LiftMoveStage(
    string HoistId,
    int TargetLayer,
    GridCoord TargetAccessCoord,
    string? AllowedShuttleAtTargetAccess) : ExecutionStage;

public sealed record ShuttleMoveStage(
    string ShuttleId,
    GridCoord Target,
    bool IsLoaded) : ExecutionStage;

public sealed record ShuttleForkStage(
    string ShuttleId,
    GridCoord Target,
    bool IsFetch,
    bool TargetIsBuffer) : ExecutionStage;

/// <summary>穿梭车乘提升机跨层阶段：进轿厢 → 提升机移动 → 出轿厢至目标层井道口。</summary>
public sealed record HoistTransferStage(
    string ShuttleId,
    string HoistId,
    int SourceLayer,
    int TargetLayer,
    GridCoord SourceAccess,
    GridCoord TargetAccess) : ExecutionStage;

/// <summary>WCS 重启恢复用：穿梭车当前仍在轿厢内时先驶出至所在层井道口。</summary>
public sealed record ShuttleExitHoistStage(
    string ShuttleId,
    string HoistId,
    GridCoord ExitAccessCoord) : ExecutionStage;

public enum HoistTransferSubState
{
    NeedAcquire,
    CallingLiftToSource,
    EnteringHoist,
    WaitingLiftAcquire,
    MovingLift,
    ExitingHoist,
}

/// <summary>内存中的分段移动会话（对应设计 5.8.3）。</summary>
public sealed class MoveSession
{
    public MoveSession(
        string deviceId,
        GridCoord target,
        bool isLoaded,
        IReadOnlyList<GridCoord> fullPath)
    {
        DeviceId = deviceId;
        Target = target;
        IsLoaded = isLoaded;
        RemainingPath = new List<GridCoord>(fullPath);
    }

    public string DeviceId { get; }

    public GridCoord Target { get; }

    public bool IsLoaded { get; }

    public List<GridCoord> RemainingPath { get; set; }

    public bool IsWaiting { get; set; }

    public DateTimeOffset? WaitingSince { get; set; }

    public string? WaitingResourceKey { get; set; }

    public DateTimeOffset? LastWaitingNotifyAt { get; set; }
}

/// <summary>WcsEngine 内存中维护的单个运行中任务上下文。</summary>
public sealed class TaskExecutionContext
{
    public TaskExecutionContext(
        long taskId,
        string taskNo,
        TransferTaskType taskType,
        string assignedShuttleId,
        IEnumerable<ExecutionStage> stages)
    {
        TaskId = taskId;
        TaskNo = taskNo;
        TaskType = taskType;
        AssignedShuttleId = assignedShuttleId;
        StageQueue = new Queue<ExecutionStage>(stages);
    }

    public long TaskId { get; }

    public string TaskNo { get; }

    public TransferTaskType TaskType { get; }

    public string AssignedShuttleId { get; }

    public Queue<ExecutionStage> StageQueue { get; }

    public ExecutionStage? CurrentStage { get; set; }

    public MoveSession? ActiveMoveSession { get; set; }

    public HoistTransferSubState HoistSubState { get; set; }

    public long? InFlightStepId { get; set; }

    public string? InFlightDeviceId { get; set; }

    public string? InFlightCorrelationId { get; set; }

    public DateTimeOffset? InFlightDispatchedAt { get; set; }

    public int NextSegmentIndex { get; set; }

    public DateTimeOffset? ResourceWaitSince { get; set; }

    public string? ResourceWaitKey { get; set; }

    public DateTimeOffset? LastWaitNotifyAt { get; set; }

    public int RerouteCount { get; set; }
}
```

创建 `src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs`：

```csharp
using Microsoft.Extensions.Options;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>7 类 WCS 任务编排器：新任务拆解 + 重启后按设备实报位置重规划。</summary>
public sealed class TransferTaskOrchestrator
{
    private readonly RoutePlanner _routePlanner;
    private readonly HoistScheduler _hoistScheduler;
    private readonly SpaceReservationManager _reservations;
    private readonly DeviceStateStore _stateStore;
    private readonly WcsOptions _options;

    public TransferTaskOrchestrator(
        RoutePlanner routePlanner,
        HoistScheduler hoistScheduler,
        SpaceReservationManager reservations,
        DeviceStateStore stateStore,
        IOptions<WcsOptions> options)
    {
        _routePlanner = routePlanner;
        _hoistScheduler = hoistScheduler;
        _reservations = reservations;
        _stateStore = stateStore;
        _options = options.Value;
    }

    public string? SelectShuttleForTask(
        WcsGridTopology topology,
        TransferTask task,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<GridCoord> blockedCargoCells,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        Func<DeviceRuntimeState, ChargingPolicy, bool> canAcceptWork)
    {
        if (task.Type is TransferTaskType.Charge or TransferTaskType.LeaveCharger)
        {
            if (string.IsNullOrWhiteSpace(task.OrderNo))
                return null;
            var owner = _stateStore.TryGet(task.OrderNo);
            if (owner is null || !owner.IsConnected || !owner.HasReported || owner.Position is null)
                return null;
            if (busyShuttleIds.Contains(owner.DeviceId)
                || owner.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline
                || owner.IsLoaded || owner.InHoist)
                return null;
            return owner.DeviceId;
        }

        if (!TryResolveTaskOriginCoord(topology, task, out var taskAnchor))
            return null;

        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(string.Empty);
        string? bestShuttle = null;
        var bestScore = int.MaxValue;

        foreach (var shuttle in topology.GetShuttles())
        {
            if (busyShuttleIds.Contains(shuttle.DeviceId))
                continue;

            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
                continue;

            if (state.IsLoaded || state.InHoist)
                continue;

            var policy = perDevicePolicies.TryGetValue(shuttle.DeviceId, out var overridePolicy)
                ? overridePolicy
                : globalPolicy;

            if (!canAcceptWork(state, policy))
                continue;

            var shuttleCoord = state.Position.Value;
            int distanceScore;
            if (shuttleCoord.Layer == taskAnchor.Layer)
            {
                var path = _routePlanner.FindPath(
                    topology, shuttleCoord, taskAnchor, isLoaded: false,
                    blockedCargoCells, occupiedStations);
                if (path is null)
                    continue;
                distanceScore = path.Count - 1;
            }
            else
            {
                var hoist = _hoistScheduler.SelectBestHoist(
                    topology, shuttle.DeviceId, shuttleCoord, shuttleCoord.Layer, taskAnchor.Layer,
                    isLoaded: false, blockedCargoCells);
                if (hoist is null)
                    continue;
                distanceScore = 100 + hoist.Score;
            }

            var batteryBonus = (int)((100 - (state.BatteryLevel ?? 100)) / 5);
            var totalScore = distanceScore + batteryBonus;
            if (totalScore < bestScore)
            {
                bestScore = totalScore;
                bestShuttle = shuttle.DeviceId;
            }
        }

        return bestShuttle;
    }

    public IReadOnlyList<ExecutionStage>? BuildStagesForNewTask(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var shuttleState = _stateStore.TryGet(shuttleId);
        if (shuttleState?.Position is null)
            return null;

        var shuttleCoord = shuttleState.Position.Value;

        switch (task.Type)
        {
            case TransferTaskType.Inbound:
                return BuildInboundStages(topology, task, shuttleId, shuttleCoord, blockedCargoCells);

            case TransferTaskType.Outbound:
                return BuildOutboundStages(topology, task, shuttleId, shuttleCoord, blockedCargoCells);

            case TransferTaskType.Move:
            case TransferTaskType.Clearance:
            case TransferTaskType.Restore:
                return BuildPointToPointMoveStages(
                    topology, task, shuttleId, shuttleCoord, isAlreadyLoaded: false, blockedCargoCells);

            case TransferTaskType.Charge:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var stationCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, stationCoord, isLoaded: false, blockedCargoCells);
            }

            case TransferTaskType.LeaveCharger:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var standbyCoord))
                    return null;
                return BuildShuttleReachStages(
                    topology, shuttleId, shuttleCoord, standbyCoord, isLoaded: false, blockedCargoCells);
            }

            default:
                return null;
        }
    }

    /// <summary>WCS 重启后根据设备实报位置、载货与在轿厢状态从当前点重规划剩余阶段。</summary>
    public IReadOnlyList<ExecutionStage>? BuildStagesForRecovery(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var state = _stateStore.TryGet(shuttleId);
        if (state?.Position is null)
            return null;

        var stages = new List<ExecutionStage>();
        var currentCoord = state.Position.Value;

        // 若重启时车仍在提升机轿厢内，先出轿厢到所在层井道口
        if (state.InHoist && !string.IsNullOrWhiteSpace(state.HoistId))
        {
            var exitAccess = topology.GetHoistAccess(state.HoistId, currentCoord.Layer);
            if (!exitAccess.HasValue)
                return null;
            stages.Add(new ShuttleExitHoistStage(shuttleId, state.HoistId, exitAccess.Value));
            currentCoord = exitAccess.Value;
        }

        switch (task.Type)
        {
            case TransferTaskType.Inbound:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
                    return null;

                if (state.IsLoaded)
                {
                    var reachTarget = BuildShuttleReachStages(
                        topology, shuttleId, currentCoord, targetCoord, isLoaded: true, blockedCargoCells);
                    if (reachTarget is null) return null;
                    stages.AddRange(reachTarget);
                    stages.Add(new ShuttleForkStage(shuttleId, targetCoord, IsFetch: false, TargetIsBuffer: false));
                    return stages;
                }

                // 若尚未载货，从头重走入库流程（按需由当前穿梭车位置出发）
                var fullInbound = BuildInboundStages(topology, task, shuttleId, currentCoord, blockedCargoCells);
                if (fullInbound is null) return null;
                stages.AddRange(fullInbound);
                return stages;
            }

            case TransferTaskType.Outbound:
            {
                if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord))
                    return null;
                var conveyorId = ResolveConveyorId(topology, task.TargetCode);
                if (conveyorId is null) return null;

                var hoist = _hoistScheduler.SelectBestHoist(
                    topology, shuttleId, currentCoord, sourceCoord.Layer, targetLayer: 1,
                    isLoaded: state.IsLoaded, blockedCargoCells);
                if (hoist is null) return null;

                if (!state.IsLoaded)
                {
                    var toSource = BuildShuttleReachStages(
                        topology, shuttleId, currentCoord, sourceCoord, isLoaded: false, blockedCargoCells);
                    if (toSource is null) return null;
                    stages.AddRange(toSource);
                    stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));
                    currentCoord = sourceCoord;
                }

                var toHoist = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, hoist.SourceAccess, isLoaded: true, blockedCargoCells);
                if (toHoist is null) return null;
                stages.AddRange(toHoist);
                stages.Add(new ShuttleForkStage(shuttleId, hoist.SourceAccess, IsFetch: false, TargetIsBuffer: false));
                if (sourceCoord.Layer != 1)
                {
                    stages.Add(new LiftMoveStage(
                        hoist.HoistId, 1, topology.GetHoistAccess(hoist.HoistId, 1)!.Value, null));
                }
                stages.Add(new ConveyorTransferStage(
                    conveyorId, _options.ConveyorOutboundFromSegment, _options.ConveyorOutboundToSegment, null));
                return stages;
            }

            case TransferTaskType.Move:
            case TransferTaskType.Clearance:
            case TransferTaskType.Restore:
            {
                var ptStages = BuildPointToPointMoveStages(
                    topology, task, shuttleId, currentCoord, state.IsLoaded, blockedCargoCells);
                if (ptStages is null) return null;
                stages.AddRange(ptStages);
                return stages;
            }

            case TransferTaskType.Charge:
            case TransferTaskType.LeaveCharger:
            {
                if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
                    return null;
                var reach = BuildShuttleReachStages(
                    topology, shuttleId, currentCoord, targetCoord, isLoaded: false, blockedCargoCells);
                if (reach is null) return null;
                stages.AddRange(reach);
                return stages;
            }

            default:
                return null;
        }
    }

    private IReadOnlyList<ExecutionStage>? BuildInboundStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord shuttleCoord,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.TargetCode, out var targetCoord))
            return null;

        var conveyorId = ResolveConveyorId(topology, task.SourceCode);
        if (conveyorId is null)
            return null;

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, targetCoord, targetCoord.Layer, targetCoord.Layer,
            isLoaded: true, blockedCargoCells);
        if (hoist is null)
        {
            // 若车当前与目标不同层，按目标层任一井道口可达选型
            hoist = SelectHoistForLayer(topology, shuttleId, targetCoord.Layer);
            if (hoist is null)
                return null;
        }

        var accessOnTargetLayer = topology.GetHoistAccess(hoist.HoistId, targetCoord.Layer);
        if (!accessOnTargetLayer.HasValue)
            return null;

        var stages = new List<ExecutionStage>
        {
            new ConveyorTransferStage(
                conveyorId, _options.ConveyorInboundFromSegment, _options.ConveyorInboundToSegment, null),
            new LiftMoveStage(hoist.HoistId, targetCoord.Layer, accessOnTargetLayer.Value, shuttleId),
        };

        // 穿梭车（空载）从当前位置前往目标层井道口取货
        var toAccess = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, accessOnTargetLayer.Value, isLoaded: false, blockedCargoCells);
        if (toAccess is null)
            return null;
        stages.AddRange(toAccess);
        stages.Add(new ShuttleForkStage(shuttleId, accessOnTargetLayer.Value, IsFetch: true, TargetIsBuffer: false));

        // 穿梭车（载货）前往目标库位放货
        var toTarget = BuildShuttleReachStages(
            topology, shuttleId, accessOnTargetLayer.Value, targetCoord, isLoaded: true, blockedCargoCells);
        if (toTarget is null)
            return null;
        stages.AddRange(toTarget);
        stages.Add(new ShuttleForkStage(shuttleId, targetCoord, IsFetch: false, TargetIsBuffer: false));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildOutboundStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord shuttleCoord,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord))
            return null;

        var conveyorId = ResolveConveyorId(topology, task.TargetCode);
        if (conveyorId is null)
            return null;

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, sourceCoord, sourceCoord.Layer, targetLayer: 1,
            isLoaded: true, blockedCargoCells);
        if (hoist is null)
            return null;

        var accessOnLayer1 = topology.GetHoistAccess(hoist.HoistId, 1);
        if (!accessOnLayer1.HasValue)
            return null;

        var stages = new List<ExecutionStage>();

        // 穿梭车（空载）前往源库位取货
        var toSource = BuildShuttleReachStages(
            topology, shuttleId, shuttleCoord, sourceCoord, isLoaded: false, blockedCargoCells);
        if (toSource is null)
            return null;
        stages.AddRange(toSource);
        stages.Add(new ShuttleForkStage(shuttleId, sourceCoord, IsFetch: true, TargetIsBuffer: false));

        // 穿梭车（载货）前往源层井道口放货给提升机
        var toAccess = BuildShuttleReachStages(
            topology, shuttleId, sourceCoord, hoist.SourceAccess, isLoaded: true, blockedCargoCells);
        if (toAccess is null)
            return null;
        stages.AddRange(toAccess);
        stages.Add(new ShuttleForkStage(shuttleId, hoist.SourceAccess, IsFetch: false, TargetIsBuffer: false));

        if (sourceCoord.Layer != 1)
            stages.Add(new LiftMoveStage(hoist.HoistId, 1, accessOnLayer1.Value, null));

        stages.Add(new ConveyorTransferStage(
            conveyorId, _options.ConveyorOutboundFromSegment, _options.ConveyorOutboundToSegment, null));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildPointToPointMoveStages(
        WcsGridTopology topology,
        TransferTask task,
        string shuttleId,
        GridCoord currentCoord,
        bool isAlreadyLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        if (!topology.TryResolveCode(task.SourceCode, out var sourceCoord)
            || !topology.TryResolveCode(task.TargetCode, out var targetCoord))
        {
            return null;
        }

        var stages = new List<ExecutionStage>();
        var cursor = currentCoord;

        if (!isAlreadyLoaded)
        {
            var toSource = BuildShuttleReachStages(
                topology, shuttleId, cursor, sourceCoord, isLoaded: false, blockedCargoCells);
            if (toSource is null)
                return null;
            stages.AddRange(toSource);
            stages.Add(new ShuttleForkStage(
                shuttleId, sourceCoord, IsFetch: true,
                TargetIsBuffer: task.Type == TransferTaskType.Restore));
            cursor = sourceCoord;
        }

        var toTarget = BuildShuttleReachStages(
            topology, shuttleId, cursor, targetCoord, isLoaded: true, blockedCargoCells);
        if (toTarget is null)
            return null;
        stages.AddRange(toTarget);
        stages.Add(new ShuttleForkStage(
            shuttleId, targetCoord, IsFetch: false,
            TargetIsBuffer: task.Type == TransferTaskType.Clearance));
        return stages;
    }

    private IReadOnlyList<ExecutionStage>? BuildShuttleReachStages(
        WcsGridTopology topology,
        string shuttleId,
        GridCoord from,
        GridCoord to,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells)
    {
        var stages = new List<ExecutionStage>();
        if (from.Layer == to.Layer)
        {
            if (from != to)
                stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded));
            return stages;
        }

        var hoist = _hoistScheduler.SelectBestHoist(
            topology, shuttleId, from, from.Layer, to.Layer, isLoaded, blockedCargoCells);
        if (hoist is null)
            return null;

        if (from != hoist.SourceAccess)
            stages.Add(new ShuttleMoveStage(shuttleId, hoist.SourceAccess, isLoaded));

        stages.Add(new HoistTransferStage(
            shuttleId, hoist.HoistId, from.Layer, to.Layer, hoist.SourceAccess, hoist.TargetAccess));

        if (hoist.TargetAccess != to)
            stages.Add(new ShuttleMoveStage(shuttleId, to, isLoaded));

        return stages;
    }

    private HoistSelection? SelectHoistForLayer(WcsGridTopology topology, string shuttleId, int targetLayer)
    {
        foreach (var lift in topology.GetLifts())
        {
            var access = topology.GetHoistAccess(lift.DeviceId, targetLayer);
            if (access.HasValue)
                return new HoistSelection(lift.DeviceId, access.Value, access.Value, 0);
        }
        return null;
    }

    private static string? ResolveConveyorId(WcsGridTopology topology, string code)
    {
        var conveyors = topology.GetConveyors();
        if (conveyors.Count == 0)
            return null;

        var matched = conveyors.FirstOrDefault(c => string.Equals(c.DeviceId, code, StringComparison.OrdinalIgnoreCase));
        return (matched ?? conveyors[0]).DeviceId;
    }

    private static bool TryResolveTaskOriginCoord(WcsGridTopology topology, TransferTask task, out GridCoord coord)
    {
        if (task.Type == TransferTaskType.Inbound)
        {
            if (topology.TryResolveCode(task.TargetCode, out var target))
            {
                var hoistIds = topology.GetHoistIds();
                if (hoistIds.Count > 0 && topology.GetHoistAccess(hoistIds[0], target.Layer) is GridCoord access)
                {
                    coord = access;
                    return true;
                }
                coord = target;
                return true;
            }
            coord = default;
            return false;
        }

        return topology.TryResolveCode(task.SourceCode, out coord);
    }
}
```

创建 `src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs`：

```csharp
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

public abstract record BatteryAction(string DeviceId);

public sealed record CreateChargeTaskAction(
    string DeviceId,
    int Priority,
    string SourceCode,
    string TargetStationCode) : BatteryAction(DeviceId);

public sealed record CreateLeaveChargerTaskAction(
    string DeviceId,
    int Priority,
    string SourceStationCode,
    string TargetStandbyCode) : BatteryAction(DeviceId);

public sealed record StandbyUnavailableAction(
    string DeviceId,
    int Layer,
    string Reason) : BatteryAction(DeviceId);

/// <summary>穿梭车电量门禁、自动充电与充满离桩调度策略。</summary>
public sealed class BatteryChargeScheduler
{
    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;

    public BatteryChargeScheduler(
        DeviceStateStore stateStore,
        SpaceReservationManager reservations)
    {
        _stateStore = stateStore;
        _reservations = reservations;
    }

    public ChargingPolicy ResolvePolicy(
        string deviceId,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies) =>
        perDevicePolicies.TryGetValue(deviceId, out var overridePolicy)
            ? overridePolicy
            : globalPolicy;

    public bool CanAcceptNewWork(DeviceRuntimeState shuttleState, ChargingPolicy policy)
    {
        if (shuttleState.BatteryLevel is not double battery)
            return true;

        if (shuttleState.State == DeviceRunState.Charging)
            return false;

        // 低于紧急或低电量阈值均不接新搬运任务（符合设计 5.5）
        return battery >= policy.LowBatteryThreshold
            && battery >= policy.CriticalBatteryThreshold;
    }

    public int ToTaskPriority(ChargingPriority priority) => priority switch
    {
        ChargingPriority.Low => 40,
        ChargingPriority.Normal => 65,
        ChargingPriority.High => 95,
        _ => 95,
    };

    public IReadOnlyList<BatteryAction> EvaluateShuttles(
        WcsGridTopology topology,
        ChargingPolicy globalPolicy,
        IReadOnlyDictionary<string, ChargingPolicy> perDevicePolicies,
        IReadOnlySet<string> busyShuttleIds,
        IReadOnlySet<string> activeChargeShuttleIds)
    {
        ArgumentNullException.ThrowIfNull(topology);
        var actions = new List<BatteryAction>();

        foreach (var shuttle in topology.GetShuttles())
        {
            var state = _stateStore.TryGet(shuttle.DeviceId);
            if (state is null || !state.IsConnected || !state.HasReported || state.Position is null)
                continue;

            if (state.InHoist || state.IsLoaded)
                continue;

            if (busyShuttleIds.Contains(shuttle.DeviceId) || activeChargeShuttleIds.Contains(shuttle.DeviceId))
                continue;

            var pos = state.Position.Value;
            var station = topology.GetChargingStation(pos.Layer);
            var atStation = station is not null && station.Row == pos.Row && station.Column == pos.Column;
            var policy = ResolvePolicy(shuttle.DeviceId, globalPolicy, perDevicePolicies);
            var priority = ToTaskPriority(policy.ChargeTaskPriority);

            // 1. 停靠在充电桩且已充满 -> 生成离桩移动任务至待命格
            if (atStation && state.State == DeviceRunState.Idle && state.ChargingState == DeviceChargingState.FullyCharged)
            {
                var standbyCoord = SelectAvailableStandbyCoord(topology, pos.Layer, shuttle.DeviceId);
                if (standbyCoord.HasValue)
                {
                    var standbyCode = WcsGridTopology.FormatLocationCode(
                        standbyCoord.Value.Row, standbyCoord.Value.Column, standbyCoord.Value.Layer);
                    actions.Add(new CreateLeaveChargerTaskAction(
                        shuttle.DeviceId, priority, station!.Code, standbyCode));
                }
                else
                {
                    actions.Add(new StandbyUnavailableAction(
                        shuttle.DeviceId, pos.Layer, $"第 {pos.Layer} 层暂无可用离桩待命格，原地等待重试"));
                }
                continue;
            }

            // 2. 空闲且不在充电桩上且电量低于阈值 -> 自动生成 Charge 任务
            if (!atStation
                && state.State == DeviceRunState.Idle
                && state.BatteryLevel is double level
                && level < policy.LowBatteryThreshold
                && station is not null
                && !_reservations.IsChargingStationOccupiedByOther(pos.Layer, shuttle.DeviceId))
            {
                var sourceCode = WcsGridTopology.FormatLocationCode(pos.Row, pos.Column, pos.Layer);
                actions.Add(new CreateChargeTaskAction(
                    shuttle.DeviceId, priority, sourceCode, station.Code));
            }
        }

        return actions;
    }

    private GridCoord? SelectAvailableStandbyCoord(WcsGridTopology topology, int layer, string shuttleId)
    {
        var occupiedByOthers = _reservations.GetOccupiedCellsByOthers(shuttleId);
        foreach (var candidate in topology.FindStandbyCells(layer))
        {
            if (!occupiedByOthers.Contains(candidate))
                return candidate;
        }
        return null;
    }
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~OrchestratorAndBatteryTests"
```
Expected: PASS（4 个测试全部通过）。

- [ ] **Step 5: 提交 Task 5**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/ExecutionStage.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/TransferTaskOrchestrator.cs WcsDemoSolution/src/WcsDemo.Wcs/Engine/BatteryChargeScheduler.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/OrchestratorAndBatteryTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 实现 7 类任务编排器与低电量自动充电调度器" }
```


---

### Task 6: WCS 单调度循环核心引擎 (`WcsEngine`)、外部控制服务 (`WcsControlService`) 与 DI 注册

**Files:**
- Create: `src/WcsDemo.Wcs/Engine/IWcsEngineControl.cs`
- Create: `src/WcsDemo.Wcs/Engine/IWcsControlService.cs`
- Create: `src/WcsDemo.Wcs/Engine/WcsControlService.cs`
- Create: `src/WcsDemo.Wcs/Engine/WcsEngine.cs`
- Create: `src/WcsDemo.Wcs/WcsServiceCollectionExtensions.cs`
- Create: `tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`

**Interfaces:**
- Consumes: `IDeviceClientManager`、`DeviceStateStore`、`SpaceReservationManager`、`RoutePlanner`、`HoistScheduler`、`TransferTaskOrchestrator`、`BatteryChargeScheduler`、`WcsGridTopology`、`WcsOptions`、`TimeProvider`、`IServiceScopeFactory`、`ITaskCompletionCallback`、`IWcsMonitorNotifier`、`ITransferTaskRepository`、`ITaskStepRepository`、`ITaskEventRepository`、`IDeviceStateSnapshotRepository`、`ILayoutRepository`、`ILocationRepository`、`IContainerRepository`、`IChargingPolicyRepository`、`ISimulationSettingRepository`、`IMoveOrderRepository`、`IOperationLogRepository`、`IUnitOfWork`
- Produces:
  - `WcsHealthSnapshot`、`IWcsEngineControl`（`NotifyWakeup`、`RequestLayoutReloadAsync`、`GetHealthSnapshot`）
  - `DeviceViewDto`、`ReservationViewDto`、`IWcsControlService`（`ListDevicesAsync`、`GetDeviceAsync`、`ListReservations`、`ClearFaultAsync`、`QueryStatusAsync`、`RequeueTaskAsync`）
  - `WcsEngine : BackgroundService, IWcsEngineControl`
  - `WcsServiceCollectionExtensions.AddWcsEngine(this IServiceCollection services, IConfiguration configuration)`

- [ ] **Step 1: 编写 Task 6 失败测试（入库全链路、双车冲突 60 秒改道、30 秒步骤超时、重发任务、重启恢复）**

创建 `tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`：

```csharp
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using WcsDemo.Contracts.Devices;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wcs.Tests;

public sealed class WcsEngineTests
{
    private sealed class FakeDeviceClientManager : IDeviceClientManager
    {
        private readonly TimeProvider _timeProvider;
        private readonly Channel<DeviceChannelEvent> _events = Channel.CreateUnbounded<DeviceChannelEvent>();
        private readonly ConcurrentDictionary<string, bool> _connected = new(StringComparer.OrdinalIgnoreCase);

        public FakeDeviceClientManager(TimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
        }

        public List<(string DeviceId, string CorrelationId, string Command, object Args)> SentTasks { get; } = [];
        public List<(string DeviceId, string CorrelationId)> SentClearFaults { get; } = [];
        public List<(string DeviceId, string CorrelationId)> SentStatusQueries { get; } = [];

        public ChannelReader<DeviceChannelEvent> Events => _events.Reader;

        public void PostWakeup(string reason) =>
            _events.Writer.TryWrite(new EngineWakeupEvent(reason, _timeProvider.GetUtcNow()));

        public Task SyncDevicesAsync(IReadOnlyList<DeviceEndpoint> endpoints, CancellationToken cancellationToken)
        {
            _connected.Clear();
            foreach (var ep in endpoints)
            {
                _connected[ep.DeviceId] = true;
                _events.Writer.TryWrite(new DeviceConnectedEvent(ep.DeviceId, _timeProvider.GetUtcNow()));
            }
            return Task.CompletedTask;
        }

        public Task<bool> SendTaskRequestAsync(
            string deviceId, string correlationId, string command, object args, CancellationToken cancellationToken)
        {
            SentTasks.Add((deviceId, correlationId, command, args));
            return Task.FromResult(true);
        }

        public Task<bool> SendClearFaultAsync(string deviceId, string correlationId, CancellationToken cancellationToken)
        {
            SentClearFaults.Add((deviceId, correlationId));
            return Task.FromResult(true);
        }

        public Task<bool> SendStatusQueryAsync(string deviceId, string correlationId, CancellationToken cancellationToken)
        {
            SentStatusQueries.Add((deviceId, correlationId));
            return Task.FromResult(true);
        }

        public bool IsConnected(string deviceId) => _connected.TryGetValue(deviceId, out var ok) && ok;
        public int GetConnectedCount() => _connected.Values.Count(v => v);

        public void PushStatus(DeviceStatus status) =>
            _events.Writer.TryWrite(new DeviceStatusReportedEvent(status.DeviceId, status, _timeProvider.GetUtcNow()));

        public void PushAccepted(string deviceId, string correlationId) =>
            _events.Writer.TryWrite(new DeviceTaskAcceptedEvent(deviceId, correlationId, _timeProvider.GetUtcNow()));

        public void PushCompleted(string deviceId, string correlationId) =>
            _events.Writer.TryWrite(new DeviceTaskCompletedEvent(deviceId, correlationId, _timeProvider.GetUtcNow()));

        public void PushFailed(string deviceId, string correlationId, string errorCode, string message) =>
            _events.Writer.TryWrite(new DeviceTaskFailedEvent(deviceId, correlationId, errorCode, message, _timeProvider.GetUtcNow()));

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingNotifier : IWcsMonitorNotifier
    {
        public List<TaskWaitingEvent> WaitingEvents { get; } = [];
        public List<TaskReroutedEvent> ReroutedEvents { get; } = [];
        public List<TaskTerminalEvent> CompletedEvents { get; } = [];
        public List<TaskTerminalEvent> FailedEvents { get; } = [];

        public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default)
        {
            CompletedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default)
        {
            FailedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default)
        {
            WaitingEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default)
        {
            ReroutedEvents.Add(payload);
            return Task.CompletedTask;
        }
        public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static ServiceProvider BuildProvider(
        string dbName,
        TestTimeProvider time,
        FakeDeviceClientManager fakeClient,
        RecordingNotifier notifier,
        Action<Dictionary<string, string?>>? configure = null)
    {
        var dict = new Dictionary<string, string?>
        {
            ["Wcs:Enabled"] = "true",
            ["Wcs:ScheduleIntervalMs"] = "20",
            ["Wcs:StepTimeoutSeconds"] = "30",
            ["Wcs:SnapshotFlushIntervalSeconds"] = "5",
            ["Wcs:ReservationWindowAhead"] = "2",
        };
        configure?.Invoke(dict);

        var config = new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWcsInfrastructure("server=localhost;database=unused;user=u;password=p");
        services.RemoveAll<DbContextOptions<WcsDbContext>>();
        services.RemoveAll<WcsDbContext>();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddWcsWms();
        services.AddWcsEngine(config);

        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(time));
        services.Replace(ServiceDescriptor.Singleton<IDeviceClientManager>(fakeClient));
        services.Replace(ServiceDescriptor.Singleton<IWcsMonitorNotifier>(notifier));

        return services.BuildServiceProvider();
    }

    private static async Task SeedLayoutAsync(IServiceProvider sp, bool twoShuttles = true)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
        var policies = scope.ServiceProvider.GetRequiredService<IChargingPolicyRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();

        var warehouse = new Warehouse("WCS单测仓", 3, 4, 2);
        await layouts.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();
        var version = new LayoutVersion(warehouse.Id, 1, "{}");
        await layouts.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 4, GridCellKind.Aisle, GridDirection.North | GridDirection.West));

            for (var col = 1; col <= 4; col++)
                await locations.AddRangeAsync([new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer)]);
        }

        await layouts.AddGridCellsAsync(cells);
        await layouts.AddChargingStationsAsync(
        [
            new ChargingStation(version.Id, "CHG-L01", 1, 1, 3),
            new ChargingStation(version.Id, "CHG-L02", 2, 1, 3),
        ]);
        await layouts.AddBufferPositionsAsync(
        [
            new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1),
            new BufferPosition(version.Id, "BUF-L2-R3-C3", 2, 3, 3, 1),
        ]);

        var devices = new List<DeviceInstance>
        {
            new(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 2, 1, 1, 80),
            new(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        };
        if (twoShuttles)
            devices.Add(new DeviceInstance(version.Id, "SHUTTLE-02", DeviceKind.Shuttle, 5102, 1, 2, 1, 80));

        await layouts.AddDeviceInstancesAsync(devices);
        await policies.AddAsync(new ChargingPolicy());
        await settings.AddAsync(new SimulationSetting(waitTimeoutSeconds: 60, rerouteLimit: 1));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task InboundTask_DispatchesStepsAndCompletesCallback()
    {
        var dbName = $"wcs-engine-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        // 先创建入库任务
        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();

            var item = await items.CreateAsync("SKU-E1", "引擎测试物料", "1x1");
            var order = await inbound.CreateAsync("IN-ENG-1", [new OrderLineInput(item.Id, 10)]);
            await inbound.ReceiveAsync(order.OrderNo);
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        using var runCts = new CancellationTokenSource();
        var engineTask = engine.StartAsync(runCts.Token);

        // 上报全部设备上线初始状态
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85));
        fake.PostWakeup("seed");

        // 自动驱动 Fake 响应收到的每条命令直到任务完成
        var handledCount = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handledCount < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handledCount++];
                fake.PushAccepted(devId, corr);

                if (devId == "SHUTTLE-01")
                {
                    var loaded = cmd == DeviceCommands.Fetch ? true
                        : cmd == DeviceCommands.Store ? false
                        : (bool?)null;
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    var row = json.TryGetProperty("row", out var r) ? r.GetInt32() : 1;
                    var col = json.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
                    fake.PushStatus(new DeviceStatus(
                        devId, DeviceType.Shuttle, DeviceState.Idle,
                        new Position(row, col, 1), 84,
                        IsLoaded: loaded ?? (cmd != DeviceCommands.MoveTo)));
                }

                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(25);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);

        using (var verifyScope = sp.CreateScope())
        {
            var tasks = verifyScope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var inbound = verifyScope.ServiceProvider.GetRequiredService<IInboundService>();
            var finished = await tasks.GetByIdAsync(taskId);
            Assert.Equal(TransferTaskStatus.Completed, finished!.Status);
            var order = await inbound.GetByNoAsync("IN-ENG-1");
            Assert.Equal(InboundOrderStatus.Completed, order!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
        await engineTask;
    }

    [Fact]
    public async Task StepTimeoutAndRequeue_MarksFailedAndRestartsMoveOrder()
    {
        var dbName = $"wcs-timeout-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: false);

        long moveTaskId;
        string moveOrderNo;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-M1", "移库测试物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc2 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-M1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, loc2.Id, "op");
            moveOrderNo = order.OrderNo;
            moveTaskId = (await tasks.ListAllAsync()).Single().Id;
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85));
        fake.PostWakeup("dispatch");

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(fake.SentTasks);

        // 不回报任何完成，直接推进时间 31 秒触发步骤超时
        time.Advance(TimeSpan.FromSeconds(31));
        fake.PostWakeup("timeout-check");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.FailedEvents.All(e => e.TaskId != moveTaskId))
            await Task.Delay(20);

        Assert.Contains(notifier.FailedEvents, e => e.TaskId == moveTaskId && e.ErrorCode == "STEP_TIMEOUT");

        // 通过 WcsControlService 重新下发失败任务，校验 MoveOrder 恢复 Executing
        using (var ctrlScope = sp.CreateScope())
        {
            var ctrl = ctrlScope.ServiceProvider.GetRequiredService<IWcsControlService>();
            var requeued = await ctrl.RequeueTaskAsync(moveTaskId, "admin");
            Assert.Equal(TransferTaskStatus.Queued, requeued.Status);

            var moveOrders = ctrlScope.ServiceProvider.GetRequiredService<IMoveOrderRepository>();
            var order = await moveOrders.GetByNoAsync(moveOrderNo);
            Assert.Equal(MoveOrderStatus.Executing, order!.Status);
        }

        await engine.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WaitTimeout60s_ReleasesWindowAndReroutesAroundBlocker()
    {
        var dbName = $"wcs-reroute-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        using (var scope = sp.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            // SHUTTLE-01 从 (1,1,1) 到 (3,4,1)，路径初始经 (1,2,1)->(1,3,1)->(1,4,1)->(2,4,1)->(3,4,1)
            // 先让 SHUTTLE-02 停在 (1,4,1) 之外的 (2,4,1) 还是直接停在 (1,4,1)：
            // (1,4,1) 在 2 格前瞻窗口外（初始窗口覆盖 1,1 / 1,2 / 1,3），
            // 但如果在 (1,1,1) 时通过 SHUTTLE-02 停在 (1,4,1) 让初始寻路走 (2,1,1)... 为确定触发窗口等待：
            // 令 SHUTTLE-02 先在 (3,1,1) 不阻挡第 1 排，等 SHUTTLE-01 受理第 1 步后再上报 SHUTTLE-02 移动占据 (1,4,1)
            var task = new TransferTask("TSK-RR-1", TransferTaskType.LeaveCharger, 90, "R1-C01-L01", "R3-C04-L01", "SHUTTLE-01");
            await tasks.AddAsync(task);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 1, 1), 85));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(3, 1, 1), 85));
        fake.PostWakeup("reroute-start");

        // 等待第 1 步 MoveTo(1,2) 下发
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && fake.SentTasks.Count == 0)
            await Task.Delay(20);
        Assert.Single(fake.SentTasks);

        // SHUTTLE-02 此时停靠在 (1,4,1) 上，阻挡 SHUTTLE-01 后续第 1 排窗口
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 4, 1), 85));

        var step1 = fake.SentTasks[0];
        fake.PushAccepted(step1.DeviceId, step1.CorrelationId);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 84));
        fake.PushCompleted(step1.DeviceId, step1.CorrelationId);

        // 等待触发窗口冲突通知 TaskWaitingEvent
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.WaitingEvents.Count == 0)
            await Task.Delay(20);
        Assert.NotEmpty(notifier.WaitingEvents);

        // 推进 61 秒触发改道，绕行第 2/3 排并成功推送 TaskReroutedEvent
        time.Advance(TimeSpan.FromSeconds(61));
        fake.PostWakeup("reroute-tick");

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.ReroutedEvents.Count == 0)
            await Task.Delay(20);

        var reroute = Assert.Single(notifier.ReroutedEvents);
        Assert.True(reroute.Succeeded);
        await engine.StopAsync(CancellationToken.None);
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~WcsEngineTests"
```
Expected: FAIL（`IWcsEngineControl`、`IWcsControlService`、`WcsControlService`、`WcsEngine`、`WcsServiceCollectionExtensions` 未定义）。

- [ ] **Step 3: 实现 `IWcsEngineControl`、`IWcsControlService`、`WcsControlService`、`WcsEngine` 与 `WcsServiceCollectionExtensions`**

创建 `src/WcsDemo.Wcs/Engine/IWcsEngineControl.cs`：

```csharp
namespace WcsDemo.Wcs.Engine;

/// <summary>WCS 引擎运行时健康快照（供 /health 探针读取）。</summary>
public sealed record WcsHealthSnapshot(
    bool Enabled,
    bool IsInitialized,
    int ConnectedDeviceCount,
    int TotalDeviceCount,
    int ActiveTaskCount,
    int ActiveReservationCount,
    long? CurrentLayoutVersionId,
    int? CurrentLayoutVersionNumber);

/// <summary>WebApi 与控制服务调用 WCS 引擎的内部控制契约。</summary>
public interface IWcsEngineControl
{
    void NotifyWakeup(string reason);

    Task RequestLayoutReloadAsync(CancellationToken cancellationToken = default);

    WcsHealthSnapshot GetHealthSnapshot();
}
```

创建 `src/WcsDemo.Wcs/Engine/IWcsControlService.cs`：

```csharp
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Routing;

namespace WcsDemo.Wcs.Engine;

/// <summary>设备实时状态视图 DTO。</summary>
public sealed record DeviceViewDto(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    bool IsConnected,
    DeviceRunState State,
    double? BatteryLevel,
    DeviceChargingState ChargingState,
    int? Row,
    int? Column,
    int? Layer,
    bool IsLoaded,
    bool InHoist,
    string? HoistId,
    DateTimeOffset UpdatedAt);

/// <summary>空间预约条目视图 DTO。</summary>
public sealed record ReservationViewDto(
    string ResourceKey,
    ReservationResourceType ResourceType,
    string DeviceId,
    long? TaskId,
    ReservationKind Kind,
    string Direction,
    DateTimeOffset AcquiredAt);

/// <summary>面向 API 的设备控制、预约查看与失败任务重发服务。</summary>
public interface IWcsControlService
{
    Task<IReadOnlyList<DeviceViewDto>> ListDevicesAsync(CancellationToken cancellationToken = default);

    Task<DeviceViewDto> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    IReadOnlyList<ReservationViewDto> ListReservations();

    Task ClearFaultAsync(string deviceId, string? operatorName = null, CancellationToken cancellationToken = default);

    Task QueryStatusAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<TransferTask> RequeueTaskAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default);
}
```

创建 `src/WcsDemo.Wcs/Engine/WcsControlService.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;

namespace WcsDemo.Wcs.Engine;

public sealed class WcsControlService(
    DeviceStateStore stateStore,
    SpaceReservationManager reservations,
    IDeviceClientManager clientManager,
    IWcsEngineControl engineControl,
    ITransferTaskRepository tasks,
    ITaskEventRepository taskEvents,
    IMoveOrderRepository moveOrders,
    ILocationRepository locations,
    IOperationLogRepository operationLogs,
    IUnitOfWork unitOfWork) : IWcsControlService
{
    public Task<IReadOnlyList<DeviceViewDto>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DeviceViewDto> list = stateStore.ListAll().Select(ToDto).ToArray();
        return Task.FromResult(list);
    }

    public Task<DeviceViewDto> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var state = stateStore.TryGet(deviceId.Trim())
            ?? throw new KeyNotFoundException($"设备 {deviceId} 不存在或尚未加载到当前布局");

        return Task.FromResult(ToDto(state));
    }

    public IReadOnlyList<ReservationViewDto> ListReservations() =>
        reservations.GetSnapshot()
            .Select(r => new ReservationViewDto(
                r.Resource.ToKeyString(),
                r.Resource.Type,
                r.DeviceId,
                r.TaskId,
                r.Kind,
                r.Direction.ToString(),
                r.AcquiredAt))
            .ToArray();

    public async Task ClearFaultAsync(
        string deviceId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        var state = stateStore.TryGet(normalized)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");

        var correlationId = $"clear-{Guid.NewGuid():N}";
        var sent = await clientManager.SendClearFaultAsync(normalized, correlationId, cancellationToken);
        if (!sent)
            throw new InvalidOperationException($"设备 {normalized} 当前离线，无法发送清故障指令");

        await operationLogs.AddAsync(
            new OperationLog("DeviceControl", $"向设备 {normalized} 发送清故障复位指令（原状态 {state.State}）", operatorName),
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        engineControl.NotifyWakeup($"ClearFault:{normalized}");
    }

    public async Task QueryStatusAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        var normalized = deviceId.Trim();
        _ = stateStore.TryGet(normalized)
            ?? throw new KeyNotFoundException($"设备 {normalized} 不存在");

        var correlationId = $"query-{Guid.NewGuid():N}";
        var sent = await clientManager.SendStatusQueryAsync(normalized, correlationId, cancellationToken);
        if (!sent)
            throw new InvalidOperationException($"设备 {normalized} 当前离线，无法查询状态");
    }

    public async Task<TransferTask> RequeueTaskAsync(
        long taskId,
        string? operatorName = null,
        CancellationToken cancellationToken = default)
    {
        TransferTask? requeued = null;
        await unitOfWork.ExecuteInTransactionAsync(async innerCt =>
        {
            var task = await tasks.GetByIdAsync(taskId, innerCt)
                ?? throw new KeyNotFoundException($"搬运任务 {taskId} 不存在");

            if (task.Status != TransferTaskStatus.Failed)
                throw new DomainException($"任务 {task.TaskNo} 当前状态 {task.Status} 不能重新下发");

            if (string.Equals(task.ErrorCode, "ORDER_CANCELLED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"任务 {task.TaskNo} 关联单据已取消，禁止重新下发");

            if (string.Equals(task.ErrorCode, "RESTORE_BLOCKED", StringComparison.OrdinalIgnoreCase))
            {
                var targetLoc = await locations.GetByCodeAsync(task.TargetCode, innerCt)
                    ?? throw new KeyNotFoundException($"恢复目标库位 {task.TargetCode} 不存在");
                if (targetLoc.Status != LocationStatus.Free)
                    throw new InvalidOperationException($"恢复目标库位 {targetLoc.Code} 当前状态为 {targetLoc.Status}，仍无法恢复");
                targetLoc.Lock();
            }

            if (task.Type is TransferTaskType.Move or TransferTaskType.Clearance or TransferTaskType.Restore
                && !string.IsNullOrWhiteSpace(task.OrderNo))
            {
                var moveOrder = await moveOrders.GetByNoAsync(task.OrderNo, innerCt);
                if (moveOrder is not null && moveOrder.Status == MoveOrderStatus.Failed)
                    moveOrder.Restart();
            }

            var waitingForClearance = false;
            if (task.Type is TransferTaskType.Inbound or TransferTaskType.Outbound or TransferTaskType.Move)
            {
                var children = await tasks.ListChildrenAsync(task.Id, innerCt);
                waitingForClearance = children.Any(c =>
                    c.Type == TransferTaskType.Clearance && c.Status != TransferTaskStatus.Completed);
            }

            task.Requeue(waitingForClearance);

            await taskEvents.AddAsync(
                new TaskEvent(task.Id, TaskEventType.Fault, $"人工清障后重新下发（操作人：{operatorName ?? "system"}）"),
                innerCt);
            await operationLogs.AddAsync(
                new OperationLog("TaskRequeue", $"重新下发失败任务 {task.TaskNo}", operatorName),
                innerCt);
            await unitOfWork.SaveChangesAsync(innerCt);
            requeued = task;
        }, cancellationToken);

        engineControl.NotifyWakeup($"Requeue:{requeued!.Id}");
        return requeued;
    }

    private static DeviceViewDto ToDto(DeviceRuntimeState s) => new(
        s.DeviceId,
        s.Kind,
        s.Port,
        s.IsConnected,
        s.State,
        s.BatteryLevel,
        s.ChargingState,
        s.Position?.Layer is not null ? s.Position.Value.Row : null,
        s.Position?.Layer is not null ? s.Position.Value.Column : null,
        s.Position?.Layer,
        s.IsLoaded,
        s.InHoist,
        s.HoistId,
        s.UpdatedAt);
}
```

创建 `src/WcsDemo.Wcs/WcsServiceCollectionExtensions.cs`：

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;

namespace WcsDemo.Wcs;

/// <summary>WCS 引擎与设备驱动依赖注入扩展。</summary>
public static class WcsServiceCollectionExtensions
{
    public static IServiceCollection AddWcsEngine(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<WcsOptions>(configuration.GetSection(WcsOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWcsMonitorNotifier, NullWcsMonitorNotifier>();

        services.AddSingleton<DeviceStateStore>();
        services.AddSingleton<SpaceReservationManager>();
        services.AddSingleton<RoutePlanner>();
        services.AddSingleton<HoistScheduler>();
        services.AddSingleton<TransferTaskOrchestrator>();
        services.AddSingleton<BatteryChargeScheduler>();
        services.AddSingleton<IDeviceClientManager, DeviceClientManager>();

        services.AddSingleton<WcsEngine>();
        services.AddSingleton<IWcsEngineControl>(sp => sp.GetRequiredService<WcsEngine>());
        services.AddHostedService(sp => sp.GetRequiredService<WcsEngine>());

        services.AddScoped<IWcsControlService, WcsControlService>();
        return services;
    }
}
```

创建 `src/WcsDemo.Wcs/Engine/WcsEngine.cs`：

```csharp
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Wcs.Drivers;
using WcsDemo.Wcs.Routing;
using WcsDemo.Wcs.State;
using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Engine;

/// <summary>
/// WCS 单调度循环引擎：串行消费设备通道事件、推进分段空间预约、
/// 处理 60 秒超时改道与 30 秒步骤超时、低电量充电与充满离桩、布局热重载与重启恢复。
/// </summary>
public sealed class WcsEngine : BackgroundService, IWcsEngineControl
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDeviceClientManager _clientManager;
    private readonly DeviceStateStore _stateStore;
    private readonly SpaceReservationManager _reservations;
    private readonly RoutePlanner _routePlanner;
    private readonly TransferTaskOrchestrator _orchestrator;
    private readonly BatteryChargeScheduler _batteryScheduler;
    private readonly IWcsMonitorNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly WcsOptions _options;
    private readonly ILogger<WcsEngine> _logger;

    private readonly Dictionary<long, TaskExecutionContext> _activeTasks = new();
    private readonly HashSet<string> _notifiedLowBatteryTasks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notifiedStandbyUnavailable = new(StringComparer.OrdinalIgnoreCase);

    private WcsGridTopology? _topology;
    private bool _initialized;
    private bool _recoveryPending;
    private bool _reloadRequested;
    private DateTimeOffset _lastLayoutCheckAt;
    private DateTimeOffset _lastSnapshotFlushAt;
    private DateTimeOffset _lastBatteryWarnAt;

    public WcsEngine(
        IServiceScopeFactory scopeFactory,
        IDeviceClientManager clientManager,
        DeviceStateStore stateStore,
        SpaceReservationManager reservations,
        RoutePlanner routePlanner,
        TransferTaskOrchestrator orchestrator,
        BatteryChargeScheduler batteryScheduler,
        IWcsMonitorNotifier notifier,
        TimeProvider timeProvider,
        IOptions<WcsOptions> options,
        ILogger<WcsEngine> logger)
    {
        _scopeFactory = scopeFactory;
        _clientManager = clientManager;
        _stateStore = stateStore;
        _reservations = reservations;
        _routePlanner = routePlanner;
        _orchestrator = orchestrator;
        _batteryScheduler = batteryScheduler;
        _notifier = notifier;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public void NotifyWakeup(string reason) => _clientManager.PostWakeup(reason);

    public Task RequestLayoutReloadAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _reloadRequested, true);
        _clientManager.PostWakeup("LayoutReload");
        return Task.CompletedTask;
    }

    public WcsHealthSnapshot GetHealthSnapshot() => new(
        _options.Enabled,
        _initialized,
        _clientManager.GetConnectedCount(),
        _topology?.GetDevices().Count ?? 0,
        _activeTasks.Count,
        _reservations.GetSnapshot().Count,
        _topology?.LayoutVersionId,
        _topology?.LayoutVersionNumber);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("WCS 调度引擎已通过配置禁用 (Wcs:Enabled = false)");
            return;
        }

        _logger.LogInformation("WCS 调度引擎启动");
        await TryLoadOrReloadTopologyAsync(force: true, stoppingToken);

        var interval = TimeSpan.FromMilliseconds(Math.Max(20, _options.ScheduleIntervalMs));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DrainEventsAsync(stoppingToken);

                if (Volatile.Read(ref _reloadRequested))
                {
                    Volatile.Write(ref _reloadRequested, false);
                    await TryLoadOrReloadTopologyAsync(force: true, stoppingToken);
                }

                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WCS 调度循环出现未预期异常");
            }

            try
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var waitReadTask = _clientManager.Events.WaitToReadAsync(delayCts.Token).AsTask();
                var delayTask = Task.Delay(interval, _timeProvider, delayCts.Token);
                await Task.WhenAny(waitReadTask, delayTask);
                delayCts.Cancel();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushDirtySnapshotsAsync(forceAll: true, cancellationToken);
    }

    private async Task DrainEventsAsync(CancellationToken ct)
    {
        while (_clientManager.Events.TryRead(out var ev))
        {
            switch (ev)
            {
                case DeviceConnectedEvent connected:
                    _stateStore.MarkConnected(connected.DeviceId);
                    break;

                case DeviceDisconnectedEvent disconnected:
                    await HandleDeviceDisconnectedAsync(disconnected, ct);
                    break;

                case DeviceStatusReportedEvent reported:
                    await HandleStatusReportedAsync(reported, ct);
                    break;

                case DeviceTaskAcceptedEvent accepted:
                    await HandleTaskAcceptedAsync(accepted, ct);
                    break;

                case DeviceTaskCompletedEvent completed:
                    await HandleTaskCompletedAsync(completed, ct);
                    break;

                case DeviceTaskFailedEvent failed:
                    await HandleTaskFailedAsync(failed, ct);
                    break;

                case EngineWakeupEvent:
                    break;
            }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (_topology is null)
        {
            if (now - _lastLayoutCheckAt >= TimeSpan.FromSeconds(2))
                await TryLoadOrReloadTopologyAsync(force: false, ct);
            return;
        }

        await RecoverExecutingTasksIfReadyAsync(ct);
        await CheckInFlightTimeoutsAsync(now, ct);
        await AdvanceActiveTasksAsync(now, ct);
        await DispatchQueuedTasksAsync(now, ct);
        await EvaluateBatteryPoliciesAsync(ct);
        await FlushDirtySnapshotsAsync(forceAll: false, ct);
    }

    private async Task TryLoadOrReloadTopologyAsync(bool force, CancellationToken ct)
    {
        _lastLayoutCheckAt = _timeProvider.GetUtcNow();
        using var scope = _scopeFactory.CreateScope();
        var layouts = scope.ServiceProvider.GetRequiredService<ILayoutRepository>();
        var warehouse = await layouts.GetDefaultWarehouseAsync(ct);
        if (warehouse is null || warehouse.CurrentVersionNumber <= 0)
            return;

        var version = await layouts.GetCurrentVersionAsync(warehouse.Id, ct);
        if (version is null)
            return;

        if (!force && _topology is not null && _topology.LayoutVersionId == version.Id)
            return;

        var cells = await layouts.ListGridCellsAsync(version.Id, ct);
        var devices = await layouts.ListDeviceInstancesAsync(version.Id, ct);
        var stations = await layouts.ListChargingStationsAsync(version.Id, ct);
        var buffers = await layouts.ListBufferPositionsAsync(version.Id, ct);

        _topology = WcsGridTopology.Build(warehouse, version, cells, devices, stations, buffers);
        _stateStore.ResetForLayout(_topology);
        _reservations.ClearAll();
        _activeTasks.Clear();
        _notifiedLowBatteryTasks.Clear();
        _notifiedStandbyUnavailable.Clear();
        _recoveryPending = true;
        _initialized = true;

        var endpoints = _topology.GetDevices()
            .Select(d => new DeviceEndpoint(d.DeviceId, d.Kind, d.Port))
            .ToArray();
        await _clientManager.SyncDevicesAsync(endpoints, ct);
        _logger.LogInformation("WCS 已加载布局版本 v{Version}，同步 {DeviceCount} 台设备连接",
            version.VersionNumber, endpoints.Length);
    }

    private async Task HandleDeviceDisconnectedAsync(DeviceDisconnectedEvent ev, CancellationToken ct)
    {
        var snapshot = _stateStore.MarkDisconnected(ev.DeviceId);
        _reservations.ReleaseAllForDevice(ev.DeviceId);

        if (snapshot is not null)
        {
            await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(snapshot), ct);
        }

        // 若有在途步骤归属该设备，则立即判步骤失败并释放在途上下文
        var affected = _activeTasks.Values
            .Where(ctx => string.Equals(ctx.InFlightDeviceId, ev.DeviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var ctx in affected)
        {
            await FailStepAndTaskAsync(ctx, "DEVICE_OFFLINE", $"设备 {ev.DeviceId} 离线：{ev.Reason}", ct);
        }
    }

    private async Task HandleStatusReportedAsync(DeviceStatusReportedEvent ev, CancellationToken ct)
    {
        var runtime = _stateStore.ApplyStatusReport(ev.Status);

        if (runtime.Kind == DeviceKind.Shuttle && runtime.Position is GridCoord coord)
        {
            if (runtime.State is DeviceRunState.Fault or DeviceRunState.Offline)
            {
                _reservations.ReleaseAllForDevice(runtime.DeviceId);
            }
            else if (!runtime.InHoist)
            {
                _reservations.RegisterPhysicalCell(runtime.DeviceId, coord);
                var onNonChargeTask = _activeTasks.Values.Any(c =>
                    c.TaskType != TransferTaskType.Charge
                    && string.Equals(c.AssignedShuttleId, runtime.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (runtime.State == DeviceRunState.Charging && !onNonChargeTask)
                    _reservations.TryAcquireChargingStation(runtime.DeviceId, null, coord, out _);
                else if (runtime.ChargingState == DeviceChargingState.NotCharging
                         && _topology?.GetChargingStation(coord.Layer) is ChargingStation station
                         && (station.Row != coord.Row || station.Column != coord.Column))
                {
                    _reservations.ReleaseChargingStation(runtime.DeviceId, coord.Layer);
                }
            }
            else
            {
                _reservations.ReleasePhysicalCell(runtime.DeviceId);
            }
        }

        await _notifier.NotifyDeviceStatusChangedAsync(ToStatusEvent(runtime), ct);
    }

    private async Task HandleTaskAcceptedAsync(DeviceTaskAcceptedEvent ev, CancellationToken ct)
    {
        var ctx = _activeTasks.Values.FirstOrDefault(c =>
            string.Equals(c.InFlightCorrelationId, ev.CorrelationId, StringComparison.OrdinalIgnoreCase));
        if (ctx?.InFlightStepId is not long stepId)
            return;

        using var scope = _scopeFactory.CreateScope();
        var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var step = await stepRepo.GetByIdAsync(stepId, ct);
        if (step is null || step.Status != TaskStepStatus.Dispatching)
            return;

        step.Accept();
        step.Start();
        await uow.SaveChangesAsync(ct);

        await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
            step.Id, step.DeviceId, step.Command, step.Status, step.SegmentIndex,
            _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    private async Task HandleTaskCompletedAsync(DeviceTaskCompletedEvent ev, CancellationToken ct)
    {
        var ctx = _activeTasks.Values.FirstOrDefault(c =>
            string.Equals(c.InFlightCorrelationId, ev.CorrelationId, StringComparison.OrdinalIgnoreCase));
        if (ctx?.InFlightStepId is not long stepId)
            return;

        using (var scope = _scopeFactory.CreateScope())
        {
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var step = await stepRepo.GetByIdAsync(stepId, ct);
            if (step is not null && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
            {
                if (step.Status == TaskStepStatus.Dispatching)
                    step.Accept();
                if (step.Status == TaskStepStatus.Accepted)
                    step.Start();
                step.Complete();
                await uow.SaveChangesAsync(ct);

                await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
                    ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
                    step.Id, step.DeviceId, step.Command, step.Status, step.SegmentIndex,
                    _timeProvider.GetUtcNow().UtcDateTime), ct);
            }
        }

        ctx.InFlightStepId = null;
        ctx.InFlightDeviceId = null;
        ctx.InFlightCorrelationId = null;
        ctx.InFlightDispatchedAt = null;

        switch (ctx.CurrentStage)
        {
            case ShuttleMoveStage moveStage when ctx.ActiveMoveSession is not null:
            {
                var session = ctx.ActiveMoveSession;
                if (session.RemainingPath.Count >= 2)
                {
                    var prev = session.RemainingPath[0];
                    var curr = session.RemainingPath[1];
                    _reservations.AdvanceMoveWindow(moveStage.ShuttleId, prev, curr);
                    session.RemainingPath.RemoveAt(0);
                }

                if (session.RemainingPath.Count <= 1)
                {
                    ctx.CurrentStage = null;
                    ctx.ActiveMoveSession = null;
                }
                break;
            }

            case HoistTransferStage hoistStage:
            {
                if (ctx.HoistSubState == HoistTransferSubState.CallingLiftToSource)
                {
                    _reservations.ReleaseHoistShaft(hoistStage.HoistId);
                    ctx.HoistSubState = HoistTransferSubState.NeedAcquire;
                }
                else if (ctx.HoistSubState == HoistTransferSubState.EnteringHoist)
                {
                    _reservations.ReleasePhysicalCell(hoistStage.ShuttleId);
                    ctx.HoistSubState = HoistTransferSubState.WaitingLiftAcquire;
                }
                else if (ctx.HoistSubState == HoistTransferSubState.MovingLift)
                {
                    _reservations.ReleaseHoistShaft(hoistStage.HoistId);
                    ctx.HoistSubState = HoistTransferSubState.ExitingHoist;
                }
                else if (ctx.HoistSubState == HoistTransferSubState.ExitingHoist)
                {
                    _reservations.ReleaseHoistTransfer(
                        hoistStage.ShuttleId, hoistStage.HoistId, hoistStage.TargetLayer, hoistStage.TargetAccess);
                    ctx.CurrentStage = null;
                }
                break;
            }

            case ShuttleExitHoistStage exitStage:
            {
                _reservations.ReleaseHoistTransfer(
                    exitStage.ShuttleId, exitStage.HoistId, exitStage.ExitAccessCoord.Layer, exitStage.ExitAccessCoord);
                ctx.CurrentStage = null;
                break;
            }

            case LiftMoveStage liftStage:
            {
                _reservations.ReleaseHoistShaft(liftStage.HoistId);
                ctx.CurrentStage = null;
                break;
            }

            default:
                ctx.CurrentStage = null;
                break;
        }
    }

    private async Task HandleTaskFailedAsync(DeviceTaskFailedEvent ev, CancellationToken ct)
    {
        var ctx = _activeTasks.Values.FirstOrDefault(c =>
            string.Equals(c.InFlightCorrelationId, ev.CorrelationId, StringComparison.OrdinalIgnoreCase));
        if (ctx is null)
            return;

        await FailStepAndTaskAsync(ctx, ev.ErrorCode, ev.Message, ct);
    }

    private async Task RecoverExecutingTasksIfReadyAsync(CancellationToken ct)
    {
        if (!_recoveryPending || _topology is null)
            return;

        if (!_stateStore.AreAllConnectedDevicesReported())
            return;

        _recoveryPending = false;
        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var executingTasks = await taskRepo.ListAllAsync(TransferTaskStatus.Executing, null, 200, ct);
        if (executingTasks.Count == 0)
            return;

        var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);

        foreach (var task in executingTasks)
        {
            var steps = await stepRepo.ListByTaskAsync(task.Id, ct);
            var hadPendingSave = false;
            foreach (var step in steps.Where(s =>
                s.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running))
            {
                step.Fail("WCS_RESTART");
                hadPendingSave = true;
            }
            if (hadPendingSave)
                await uow.SaveChangesAsync(ct);

            var shuttleId = steps
                .Select(s => s.DeviceId)
                .FirstOrDefault(id => _topology.GetShuttles().Any(sh =>
                    string.Equals(sh.DeviceId, id, StringComparison.OrdinalIgnoreCase)));

            if (string.IsNullOrWhiteSpace(shuttleId))
            {
                var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);
                shuttleId = _orchestrator.SelectShuttleForTask(
                    _topology, task, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    blockedCargo, globalPolicy, perDevice, _batteryScheduler.CanAcceptNewWork);
            }

            if (string.IsNullOrWhiteSpace(shuttleId))
                continue;

            var stages = _orchestrator.BuildStagesForRecovery(_topology, task, shuttleId, blockedCargo);
            if (stages is null)
            {
                await MarkTaskFailedDirectAsync(scope.ServiceProvider, task, "RECOVERY_PLAN_FAILED", ct);
                continue;
            }

            var ctx = new TaskExecutionContext(task.Id, task.TaskNo, task.Type, shuttleId, stages)
            {
                NextSegmentIndex = steps.Count > 0 ? steps.Max(s => s.SegmentIndex) + 1 : 0,
                RerouteCount = task.RerouteCount,
            };
            _activeTasks[task.Id] = ctx;
            _logger.LogInformation("WCS 重启已恢复执行中任务 {TaskNo}，分配穿梭车 {ShuttleId}", task.TaskNo, shuttleId);
        }
    }

    private async Task CheckInFlightTimeoutsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.StepTimeoutSeconds));
        var timedOut = _activeTasks.Values
            .Where(ctx => ctx.InFlightStepId.HasValue
                && ctx.InFlightDispatchedAt.HasValue
                && now - ctx.InFlightDispatchedAt.Value >= timeout)
            .ToList();

        foreach (var ctx in timedOut)
        {
            await TimeoutStepAndFailTaskAsync(ctx, ct);
        }
    }

    private async Task AdvanceActiveTasksAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_topology is null)
            return;

        foreach (var ctx in _activeTasks.Values.ToArray())
        {
            if (ctx.InFlightStepId.HasValue)
                continue;

            if (ctx.CurrentStage is null)
            {
                if (ctx.StageQueue.Count == 0)
                {
                    await CompleteActiveTaskAsync(ctx, ct);
                    continue;
                }

                ctx.CurrentStage = ctx.StageQueue.Dequeue();
                if (ctx.CurrentStage is HoistTransferStage)
                    ctx.HoistSubState = HoistTransferSubState.NeedAcquire;
            }

            await ProcessCurrentStageAsync(ctx, now, ct);
        }
    }

    private async Task ProcessCurrentStageAsync(TaskExecutionContext ctx, DateTimeOffset now, CancellationToken ct)
    {
        var topology = _topology!;
        switch (ctx.CurrentStage)
        {
            case ConveyorTransferStage conveyor:
            {
                var state = _stateStore.TryGet(conveyor.ConveyorId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (state.State == DeviceRunState.Busy)
                    return;

                await DispatchStepAsync(
                    ctx,
                    conveyor.ConveyorId,
                    DeviceCommands.Transfer,
                    new { from = conveyor.FromSegment, to = conveyor.ToSegment },
                    resourceKey: null,
                    fromCoord: null,
                    toCoord: null,
                    ct);
                break;
            }

            case LiftMoveStage lift:
            {
                var state = _stateStore.TryGet(lift.HoistId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (state.State == DeviceRunState.Busy)
                    return;

                if (!_reservations.TryAcquireHoistShaft(
                    lift.HoistId, ctx.TaskId, lift.TargetLayer, lift.AllowedShuttleAtTargetAccess, out var conflict))
                {
                    await RecordWaitingAsync(ctx, lift.HoistId, conflict ?? lift.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                await DispatchStepAsync(
                    ctx,
                    lift.HoistId,
                    DeviceCommands.MoveTo,
                    new { layer = lift.TargetLayer },
                    ReservationResourceKey.HoistShaft(lift.HoistId).ToKeyString(),
                    state.Position,
                    new GridCoord(lift.TargetLayer, lift.TargetAccessCoord.Row, lift.TargetAccessCoord.Column),
                    ct);
                break;
            }

            case ShuttleForkStage fork:
            {
                var state = _stateStore.TryGet(fork.ShuttleId);
                if (state is null || !state.IsConnected || state.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;
                if (state.State == DeviceRunState.Busy)
                    return;

                var command = fork.IsFetch ? DeviceCommands.Fetch : DeviceCommands.Store;
                await DispatchStepAsync(
                    ctx,
                    fork.ShuttleId,
                    command,
                    new { row = fork.Target.Row, column = fork.Target.Column, layer = fork.Target.Layer },
                    ReservationResourceKey.Cell(fork.Target).ToKeyString(),
                    state.Position,
                    fork.Target,
                    ct);
                break;
            }

            case ShuttleExitHoistStage exitStage:
            {
                var liftState = _stateStore.TryGet(exitStage.HoistId);
                if (liftState is { State: DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline })
                    return;

                var shuttleState = _stateStore.TryGet(exitStage.ShuttleId);
                if (shuttleState is null || !shuttleState.IsConnected || shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline)
                    return;

                if (!_reservations.TryAcquireHoistTransfer(
                    exitStage.ShuttleId, ctx.TaskId, exitStage.HoistId,
                    exitStage.ExitAccessCoord.Layer, exitStage.ExitAccessCoord, out var conflict))
                {
                    await RecordWaitingAsync(ctx, exitStage.ShuttleId, conflict ?? exitStage.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                await DispatchStepAsync(
                    ctx,
                    exitStage.ShuttleId,
                    DeviceCommands.ExitHoist,
                    new { row = exitStage.ExitAccessCoord.Row, column = exitStage.ExitAccessCoord.Column },
                    ReservationResourceKey.HoistAccess(exitStage.HoistId, exitStage.ExitAccessCoord.Layer).ToKeyString(),
                    shuttleState.Position,
                    exitStage.ExitAccessCoord,
                    ct);
                break;
            }

            case HoistTransferStage hoist:
                await ProcessHoistTransferStageAsync(ctx, hoist, now, ct);
                break;

            case ShuttleMoveStage move:
                await ProcessShuttleMoveStageAsync(ctx, move, now, ct);
                break;
        }
    }

    private async Task ProcessHoistTransferStageAsync(
        TaskExecutionContext ctx,
        HoistTransferStage hoist,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var shuttleState = _stateStore.TryGet(hoist.ShuttleId);
        var liftState = _stateStore.TryGet(hoist.HoistId);
        if (shuttleState is null || liftState is null || !shuttleState.IsConnected || !liftState.IsConnected)
            return;
        if (shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline
            || liftState.State is DeviceRunState.Fault or DeviceRunState.Offline)
            return;

        switch (ctx.HoistSubState)
        {
            case HoistTransferSubState.NeedAcquire:
            {
                if (shuttleState.State == DeviceRunState.Busy || liftState.State == DeviceRunState.Busy)
                    return;

                if (!_reservations.TryAcquireHoistTransfer(
                    hoist.ShuttleId, ctx.TaskId, hoist.HoistId, hoist.TargetLayer, hoist.TargetAccess, out var conflict))
                {
                    await RecordWaitingAsync(ctx, hoist.ShuttleId, conflict ?? hoist.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);

                // 若提升机不在源层，先空轿厢移动到源层接车
                if (liftState.Position?.Layer != hoist.SourceLayer)
                {
                    if (!_reservations.TryAcquireHoistShaft(
                        hoist.HoistId, ctx.TaskId, hoist.SourceLayer, hoist.ShuttleId, out var shaftConflict))
                    {
                        await RecordWaitingAsync(ctx, hoist.HoistId, shaftConflict ?? hoist.HoistId, now, ct);
                        return;
                    }

                    ctx.HoistSubState = HoistTransferSubState.CallingLiftToSource;
                    await DispatchStepAsync(
                        ctx,
                        hoist.HoistId,
                        DeviceCommands.MoveTo,
                        new { layer = hoist.SourceLayer },
                        ReservationResourceKey.HoistShaft(hoist.HoistId).ToKeyString(),
                        liftState.Position,
                        hoist.SourceAccess,
                        ct);
                    return;
                }

                ctx.HoistSubState = HoistTransferSubState.EnteringHoist;
                await DispatchStepAsync(
                    ctx,
                    hoist.ShuttleId,
                    DeviceCommands.EnterHoist,
                    new { hoistId = hoist.HoistId },
                    ReservationResourceKey.HoistCabin(hoist.HoistId).ToKeyString(),
                    shuttleState.Position,
                    hoist.SourceAccess,
                    ct);
                break;
            }

            case HoistTransferSubState.WaitingLiftAcquire:
            {
                if (liftState.State == DeviceRunState.Busy)
                    return;

                if (!_reservations.TryAcquireHoistShaft(
                    hoist.HoistId, ctx.TaskId, hoist.TargetLayer, hoist.ShuttleId, out var shaftConflict))
                {
                    await RecordWaitingAsync(ctx, hoist.HoistId, shaftConflict ?? hoist.HoistId, now, ct);
                    return;
                }

                ClearWaiting(ctx);
                ctx.HoistSubState = HoistTransferSubState.MovingLift;
                await DispatchStepAsync(
                    ctx,
                    hoist.HoistId,
                    DeviceCommands.MoveTo,
                    new { layer = hoist.TargetLayer },
                    ReservationResourceKey.HoistShaft(hoist.HoistId).ToKeyString(),
                    liftState.Position,
                    hoist.TargetAccess,
                    ct);
                break;
            }

            case HoistTransferSubState.ExitingHoist:
            {
                if (shuttleState.State == DeviceRunState.Busy || liftState.State == DeviceRunState.Busy)
                    return;

                // 设计规定：ExitHoist 参数为目标层井道口（0 格出轿厢），随后由下一段 ShuttleMoveStage 逐格预约推进
                await DispatchStepAsync(
                    ctx,
                    hoist.ShuttleId,
                    DeviceCommands.ExitHoist,
                    new { row = hoist.TargetAccess.Row, column = hoist.TargetAccess.Column },
                    ReservationResourceKey.HoistAccess(hoist.HoistId, hoist.TargetLayer).ToKeyString(),
                    shuttleState.Position,
                    hoist.TargetAccess,
                    ct);
                break;
            }
        }
    }

    private async Task ProcessShuttleMoveStageAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var topology = _topology!;
        var shuttleState = _stateStore.TryGet(move.ShuttleId);
        if (shuttleState is null || !shuttleState.IsConnected || shuttleState.Position is null)
            return;
        if (shuttleState.State is DeviceRunState.Fault or DeviceRunState.Offline or DeviceRunState.Busy)
            return;

        var currentCoord = shuttleState.Position.Value;
        if (currentCoord == move.Target)
        {
            ctx.CurrentStage = null;
            ctx.ActiveMoveSession = null;
            return;
        }

        if (ctx.ActiveMoveSession is null)
        {
            var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
            var occupiedStations = _reservations.GetOccupiedChargingStationCoords(move.ShuttleId);
            var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(move.ShuttleId);

            var path = _routePlanner.FindPath(
                topology, currentCoord, move.Target, move.IsLoaded,
                blockedCargo, occupiedStations, dynamicAvoid,
                preferConflictFree: true, allowFallbackOnDynamicBlock: true);

            if (path is null || path.Count < 2)
            {
                await RecordWaitingAsync(ctx, move.ShuttleId, $"Path({currentCoord}->{move.Target})", now, ct);
                await TryHandleMoveWaitTimeoutAsync(ctx, move, currentCoord, now, ct);
                return;
            }

            ctx.ActiveMoveSession = new MoveSession(move.ShuttleId, move.Target, move.IsLoaded, path);
        }

        var session = ctx.ActiveMoveSession;
        if (session.RemainingPath.Count < 2)
        {
            ctx.CurrentStage = null;
            ctx.ActiveMoveSession = null;
            return;
        }

        // 确保首元素与当前位置对齐
        if (session.RemainingPath[0] != currentCoord)
        {
            var idx = session.RemainingPath.IndexOf(currentCoord);
            if (idx > 0)
                session.RemainingPath.RemoveRange(0, idx);
        }

        if (!_reservations.TryAcquireMoveWindow(
            move.ShuttleId, ctx.TaskId, session.RemainingPath, _options.ReservationWindowAhead, out var conflictKey))
        {
            await RecordWaitingAsync(ctx, move.ShuttleId, conflictKey ?? "WindowConflict", now, ct);
            await TryHandleMoveWaitTimeoutAsync(ctx, move, currentCoord, now, ct);
            return;
        }

        ClearWaiting(ctx);
        var nextCoord = session.RemainingPath[1];
        await DispatchStepAsync(
            ctx,
            move.ShuttleId,
            DeviceCommands.MoveTo,
            new { row = nextCoord.Row, column = nextCoord.Column },
            ReservationResourceKey.Cell(nextCoord).ToKeyString(),
            currentCoord,
            nextCoord,
            ct);
    }

    private async Task TryHandleMoveWaitTimeoutAsync(
        TaskExecutionContext ctx,
        ShuttleMoveStage move,
        GridCoord currentCoord,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!ctx.ResourceWaitSince.HasValue)
            return;

        var (waitTimeoutSeconds, rerouteLimit) = await LoadSimulationThresholdsAsync(ct);
        if (now - ctx.ResourceWaitSince.Value < TimeSpan.FromSeconds(waitTimeoutSeconds))
            return;

        _reservations.ReleaseUnusedWindow(move.ShuttleId, currentCoord);

        var blockedCargo = await LoadBlockedCargoCellsAsync(ct);
        var occupiedStations = _reservations.GetOccupiedChargingStationCoords(move.ShuttleId);
        var dynamicAvoid = _reservations.GetOccupiedCellsByOthers(move.ShuttleId);

        var newPath = _routePlanner.FindPath(
            _topology!, currentCoord, move.Target, move.IsLoaded,
            blockedCargo, occupiedStations, dynamicAvoid,
            preferConflictFree: true, allowFallbackOnDynamicBlock: false);

        var rerouteSucceeded = newPath is not null
            && newPath.Count >= 2
            && (ctx.ActiveMoveSession is null || !newPath.SequenceEqual(ctx.ActiveMoveSession.RemainingPath));

        ctx.RerouteCount++;
        var detail = rerouteSucceeded
            ? $"等待超时 {waitTimeoutSeconds}s 改道成功：{string.Join(" -> ", newPath!)}"
            : $"等待超时 {waitTimeoutSeconds}s 改道失败：无可用无冲突替代路径";

        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null)
            {
                task.RecordReroute();
                await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.Reroute, detail), ct);
                await uow.SaveChangesAsync(ct);
            }
        }

        await _notifier.NotifyTaskReroutedAsync(new TaskReroutedEvent(
            ctx.TaskId, ctx.TaskNo, move.ShuttleId, ctx.RerouteCount, rerouteSucceeded, detail, now.UtcDateTime), ct);

        if (rerouteSucceeded)
        {
            ctx.ActiveMoveSession = new MoveSession(move.ShuttleId, move.Target, move.IsLoaded, newPath!);
            ClearWaiting(ctx);
            return;
        }

        if (_options.FailTaskWhenRerouteLimitExceeded && ctx.RerouteCount > rerouteLimit)
        {
            await FailStepAndTaskAsync(ctx, "REROUTE_LIMIT_EXCEEDED", detail, ct);
            return;
        }

        // 重置等待起始时间，下个超时周期再试
        ctx.ResourceWaitSince = now;
    }

    private async Task DispatchQueuedTasksAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_topology is null || _recoveryPending)
            return;

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var queued = await taskRepo.ListDispatchableQueuedAsync(ct);
        if (queued.Count == 0)
            return;

        var busyShuttles = _activeTasks.Values
            .Select(c => c.AssignedShuttleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var blockedCargo = await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
        var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);

        var hasAnyHealthyShuttle = _topology.GetShuttles()
            .Select(s => _stateStore.TryGet(s.DeviceId))
            .Any(st => st is not null
                && st.IsConnected
                && st.HasReported
                && st.State is not (DeviceRunState.Fault or DeviceRunState.Offline)
                && _batteryScheduler.CanAcceptNewWork(st, _batteryScheduler.ResolvePolicy(st.DeviceId, globalPolicy, perDevice)));

        foreach (var task in queued)
        {
            if (_activeTasks.ContainsKey(task.Id))
                continue;

            var shuttleId = _orchestrator.SelectShuttleForTask(
                _topology, task, busyShuttles, blockedCargo, globalPolicy, perDevice, _batteryScheduler.CanAcceptNewWork);

            if (shuttleId is null)
            {
                if (task.Type is not (TransferTaskType.Charge or TransferTaskType.LeaveCharger)
                    && !hasAnyHealthyShuttle
                    && _stateStore.AreAllConnectedDevicesReported()
                    && _notifiedLowBatteryTasks.Add(task.TaskNo)
                    && now - _lastBatteryWarnAt >= TimeSpan.FromSeconds(10))
                {
                    _lastBatteryWarnAt = now;
                    var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
                    var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    await eventRepo.AddAsync(new TaskEvent(task.Id, TaskEventType.ReservationWait, "全部可用穿梭车电量不足或离线，任务等待"), ct);
                    await uow.SaveChangesAsync(ct);
                    await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                        task.Id, task.TaskNo, "ALL_SHUTTLES", "BATTERY_LOW", 0, now.UtcDateTime), ct);
                }
                continue;
            }

            var stages = _orchestrator.BuildStagesForNewTask(_topology, task, shuttleId, blockedCargo);
            if (stages is null)
            {
                await MarkTaskFailedDirectAsync(scope.ServiceProvider, task, "NO_ROUTE", ct);
                continue;
            }

            if (task.Type == TransferTaskType.LeaveCharger)
            {
                var st = _stateStore.TryGet(shuttleId);
                if (st?.Position is GridCoord pos)
                    _reservations.ReleaseChargingStation(shuttleId, pos.Layer);
            }

            task.Start();
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);

            busyShuttles.Add(shuttleId);
            _activeTasks[task.Id] = new TaskExecutionContext(task.Id, task.TaskNo, task.Type, shuttleId, stages);
        }
    }

    private async Task EvaluateBatteryPoliciesAsync(CancellationToken ct)
    {
        if (_topology is null || _recoveryPending)
            return;

        using var scope = _scopeFactory.CreateScope();
        var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var queuedAndExec = await taskRepo.ListAllAsync(null, null, 200, ct);
        var activeChargeShuttles = queuedAndExec
            .Where(t => t.Status is TransferTaskStatus.Queued or TransferTaskStatus.Executing
                && t.Type is TransferTaskType.Charge or TransferTaskType.LeaveCharger
                && !string.IsNullOrWhiteSpace(t.OrderNo))
            .Select(t => t.OrderNo!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var busyShuttles = _activeTasks.Values
            .Select(c => c.AssignedShuttleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var (globalPolicy, perDevice) = await LoadPoliciesAsync(scope.ServiceProvider, ct);
        var actions = _batteryScheduler.EvaluateShuttles(
            _topology, globalPolicy, perDevice, busyShuttles, activeChargeShuttles);

        foreach (var action in actions)
        {
            switch (action)
            {
                case CreateChargeTaskAction charge:
                {
                    var taskNo = $"CHG-{DateTime.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                    var task = new TransferTask(
                        taskNo, TransferTaskType.Charge, charge.Priority,
                        charge.SourceCode, charge.TargetStationCode, orderNo: charge.DeviceId);
                    await taskRepo.AddAsync(task, ct);
                    await uow.SaveChangesAsync(ct);
                    _logger.LogInformation("穿梭车 {DeviceId} 电量低于阈值，已生成自动充电任务 {TaskNo}", charge.DeviceId, taskNo);
                    break;
                }

                case CreateLeaveChargerTaskAction leave:
                {
                    _notifiedStandbyUnavailable.Remove(leave.DeviceId);
                    var taskNo = $"LCH-{DateTime.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                    var task = new TransferTask(
                        taskNo, TransferTaskType.LeaveCharger, leave.Priority,
                        leave.SourceStationCode, leave.TargetStandbyCode, orderNo: leave.DeviceId);
                    await taskRepo.AddAsync(task, ct);
                    await uow.SaveChangesAsync(ct);
                    _logger.LogInformation("穿梭车 {DeviceId} 充满电，已生成离桩任务 {TaskNo} -> {Standby}",
                        leave.DeviceId, taskNo, leave.TargetStandbyCode);
                    break;
                }

                case StandbyUnavailableAction waitStandby:
                {
                    if (_notifiedStandbyUnavailable.Add(waitStandby.DeviceId))
                    {
                        _logger.LogWarning("穿梭车 {DeviceId} 充满但第 {Layer} 层暂无可用待命格，原地等待重试",
                            waitStandby.DeviceId, waitStandby.Layer);
                    }
                    break;
                }
            }
        }
    }

    private async Task DispatchStepAsync(
        TaskExecutionContext ctx,
        string deviceId,
        string command,
        object args,
        string? resourceKey,
        GridCoord? fromCoord,
        GridCoord? toCoord,
        CancellationToken ct)
    {
        var argsJson = JsonSerializer.Serialize(args, ProtocolJson.Options);
        var segmentIndex = ctx.NextSegmentIndex++;

        long stepId;
        using (var scope = _scopeFactory.CreateScope())
        {
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var step = new TaskStep(
                ctx.TaskId,
                deviceId,
                command,
                argsJson,
                segmentIndex,
                resourceKey,
                fromCoord?.Row,
                fromCoord?.Column,
                fromCoord?.Layer,
                toCoord?.Row,
                toCoord?.Column,
                toCoord?.Layer);
            step.Dispatch();
            await stepRepo.AddAsync(step, ct);
            await uow.SaveChangesAsync(ct);
            stepId = step.Id;
        }

        var correlationId = $"step-{stepId}";
        var sent = await _clientManager.SendTaskRequestAsync(deviceId, correlationId, command, args, ct);
        if (!sent)
        {
            ctx.InFlightStepId = stepId;
            ctx.InFlightDeviceId = deviceId;
            ctx.InFlightCorrelationId = correlationId;
            await FailStepAndTaskAsync(ctx, "DEVICE_OFFLINE", $"下发指令时设备 {deviceId} 已离线", ct);
            return;
        }

        ctx.InFlightStepId = stepId;
        ctx.InFlightDeviceId = deviceId;
        ctx.InFlightCorrelationId = correlationId;
        ctx.InFlightDispatchedAt = _timeProvider.GetUtcNow();

        await _notifier.NotifyTaskProgressAsync(new TaskProgressEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Executing,
            stepId, deviceId, command, TaskStepStatus.Dispatching, segmentIndex,
            _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    private async Task CompleteActiveTaskAsync(TaskExecutionContext ctx, CancellationToken ct)
    {
        _activeTasks.Remove(ctx.TaskId);

        if (ctx.TaskType == TransferTaskType.Charge)
        {
            var st = _stateStore.TryGet(ctx.AssignedShuttleId);
            if (st?.Position is GridCoord stationCoord)
                _reservations.TryAcquireChargingStation(ctx.AssignedShuttleId, ctx.TaskId, stationCoord, out _);
        }

        using (var scope = _scopeFactory.CreateScope())
        {
            var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var task = await taskRepo.GetByIdAsync(ctx.TaskId, ct);
            if (task is not null && task.Status == TransferTaskStatus.Executing)
            {
                task.Complete();
                await uow.SaveChangesAsync(ct);
            }

            await callback.OnTaskCompletedAsync(ctx.TaskId, ct);
        }

        await _notifier.NotifyTaskCompletedAsync(new TaskTerminalEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Completed,
            null, _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    private async Task FailStepAndTaskAsync(
        TaskExecutionContext ctx,
        string errorCode,
        string detail,
        CancellationToken ct)
    {
        _activeTasks.Remove(ctx.TaskId);

        // 释放未用窗口与提升机资源，保留/清理异常车物理占位
        var st = _stateStore.TryGet(ctx.AssignedShuttleId);
        if (st is { State: DeviceRunState.Fault or DeviceRunState.Offline } || st?.Position is null)
            _reservations.ReleaseAllForDevice(ctx.AssignedShuttleId);
        else
            _reservations.ReleaseUnusedWindow(ctx.AssignedShuttleId, st.Position.Value);

        if (ctx.CurrentStage is HoistTransferStage hoist)
        {
            _reservations.ReleaseHoistShaft(hoist.HoistId);
            _reservations.ReleaseHoistTransfer(hoist.ShuttleId, hoist.HoistId, hoist.TargetLayer, st?.Position);
        }
        else if (ctx.CurrentStage is LiftMoveStage lift)
        {
            _reservations.ReleaseHoistShaft(lift.HoistId);
        }

        using (var scope = _scopeFactory.CreateScope())
        {
            if (ctx.InFlightStepId is long stepId)
            {
                var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var step = await stepRepo.GetByIdAsync(stepId, ct);
                if (step is not null
                    && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
                {
                    step.Fail(errorCode);
                    await uow.SaveChangesAsync(ct);
                }
            }

            var callback = scope.ServiceProvider.GetRequiredService<ITaskCompletionCallback>();
            await callback.OnTaskFailedAsync(ctx.TaskId, errorCode, ct);
        }

        await _notifier.NotifyTaskFailedAsync(new TaskTerminalEvent(
            ctx.TaskId, ctx.TaskNo, ctx.TaskType, TransferTaskStatus.Failed,
            errorCode, _timeProvider.GetUtcNow().UtcDateTime), ct);
        _logger.LogWarning("任务 {TaskNo} 失败：{ErrorCode} - {Detail}", ctx.TaskNo, errorCode, detail);
    }

    private async Task TimeoutStepAndFailTaskAsync(TaskExecutionContext ctx, CancellationToken ct)
    {
        if (ctx.InFlightStepId is long stepId)
        {
            using var scope = _scopeFactory.CreateScope();
            var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var step = await stepRepo.GetByIdAsync(stepId, ct);
            if (step is not null
                && step.Status is TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running)
            {
                step.Timeout();
                await uow.SaveChangesAsync(ct);
            }
        }

        ctx.InFlightStepId = null;
        await FailStepAndTaskAsync(ctx, "STEP_TIMEOUT", "设备执行步骤超时", ct);
    }

    private async Task MarkTaskFailedDirectAsync(
        IServiceProvider sp,
        TransferTask task,
        string errorCode,
        CancellationToken ct)
    {
        var callback = sp.GetRequiredService<ITaskCompletionCallback>();
        await callback.OnTaskFailedAsync(task.Id, errorCode, ct);
        await _notifier.NotifyTaskFailedAsync(new TaskTerminalEvent(
            task.Id, task.TaskNo, task.Type, TransferTaskStatus.Failed,
            errorCode, _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    private async Task RecordWaitingAsync(
        TaskExecutionContext ctx,
        string deviceId,
        string resourceKey,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!ctx.ResourceWaitSince.HasValue || ctx.ResourceWaitKey != resourceKey)
        {
            ctx.ResourceWaitSince = now;
            ctx.ResourceWaitKey = resourceKey;
            ctx.LastWaitNotifyAt = now;

            using (var scope = _scopeFactory.CreateScope())
            {
                var eventRepo = scope.ServiceProvider.GetRequiredService<ITaskEventRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await eventRepo.AddAsync(new TaskEvent(
                    ctx.TaskId, TaskEventType.ReservationWait, $"设备 {deviceId} 等待资源 {resourceKey}"), ct);
                await uow.SaveChangesAsync(ct);
            }

            await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                ctx.TaskId, ctx.TaskNo, deviceId, resourceKey, 0, now.UtcDateTime), ct);
            return;
        }

        if (!ctx.LastWaitNotifyAt.HasValue || now - ctx.LastWaitNotifyAt.Value >= TimeSpan.FromSeconds(5))
        {
            ctx.LastWaitNotifyAt = now;
            var waitedSeconds = (int)(now - ctx.ResourceWaitSince.Value).TotalSeconds;
            await _notifier.NotifyTaskWaitingAsync(new TaskWaitingEvent(
                ctx.TaskId, ctx.TaskNo, deviceId, resourceKey, waitedSeconds, now.UtcDateTime), ct);
        }
    }

    private static void ClearWaiting(TaskExecutionContext ctx)
    {
        ctx.ResourceWaitSince = null;
        ctx.ResourceWaitKey = null;
        ctx.LastWaitNotifyAt = null;
    }

    private async Task<HashSet<GridCoord>> LoadBlockedCargoCellsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        return await LoadBlockedCargoCellsAsync(scope.ServiceProvider, ct);
    }

    private async Task<HashSet<GridCoord>> LoadBlockedCargoCellsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var locationRepo = sp.GetRequiredService<ILocationRepository>();
        var containerRepo = sp.GetRequiredService<IContainerRepository>();
        var blocked = new HashSet<GridCoord>();

        foreach (var status in new[] { LocationStatus.Occupied, LocationStatus.Reserved, LocationStatus.Locked })
        {
            foreach (var loc in await locationRepo.ListByStatusAsync(status, ct))
                blocked.Add(new GridCoord(loc.Layer, loc.Row, loc.Column));
        }

        if (_topology is not null)
        {
            var containers = await containerRepo.ListAllAsync(ct);
            var stagedBufferIds = containers
                .Where(c => c.Status == ContainerStatus.Staged && c.StagingBufferId.HasValue)
                .Select(c => c.StagingBufferId!.Value)
                .ToHashSet();

            for (var layer = 1; layer <= _topology.Layers; layer++)
            {
                foreach (var buf in _topology.GetBuffersOnLayer(layer))
                {
                    if (stagedBufferIds.Contains(buf.Id))
                        blocked.Add(new GridCoord(buf.Layer, buf.Row, buf.Column));
                }
            }
        }

        return blocked;
    }

    private static async Task<(ChargingPolicy Global, IReadOnlyDictionary<string, ChargingPolicy> PerDevice)> LoadPoliciesAsync(
        IServiceProvider sp,
        CancellationToken ct)
    {
        var policyRepo = sp.GetRequiredService<IChargingPolicyRepository>();
        var all = await policyRepo.ListAllAsync(ct);
        var global = all.FirstOrDefault(p => p.DeviceId is null) ?? new ChargingPolicy();
        var perDevice = all
            .Where(p => !string.IsNullOrWhiteSpace(p.DeviceId))
            .ToDictionary(p => p.DeviceId!, StringComparer.OrdinalIgnoreCase);
        return (global, perDevice);
    }

    private async Task<(int WaitTimeoutSeconds, int RerouteLimit)> LoadSimulationThresholdsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var settingRepo = scope.ServiceProvider.GetRequiredService<ISimulationSettingRepository>();
        var setting = await settingRepo.GetAsync(ct);
        return setting is null ? (60, 1) : (setting.WaitTimeoutSeconds, setting.RerouteLimit);
    }

    private async Task FlushDirtySnapshotsAsync(bool forceAll, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (!forceAll && now - _lastSnapshotFlushAt < TimeSpan.FromSeconds(Math.Max(1, _options.SnapshotFlushIntervalSeconds)))
            return;

        _lastSnapshotFlushAt = now;
        var snapshotsToSave = forceAll ? _stateStore.ListAll() : _stateStore.DrainDirtySnapshots();
        if (snapshotsToSave.Count == 0)
            return;

        using var scope = _scopeFactory.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        foreach (var runtime in snapshotsToSave)
        {
            var snap = new DeviceStateSnapshot(runtime.DeviceId, runtime.Kind);
            snap.Update(
                runtime.State,
                runtime.BatteryLevel,
                runtime.Position?.Row,
                runtime.Position?.Column,
                runtime.Position?.Layer,
                runtime.IsLoaded,
                runtime.InHoist,
                runtime.HoistId,
                runtime.ChargingState,
                runtime.Kind);
            await repo.UpsertAsync(snap, ct);
        }

        await uow.SaveChangesAsync(ct);
    }

    private static DeviceStatusChangedEvent ToStatusEvent(DeviceRuntimeState s) => new(
        s.DeviceId,
        s.Kind,
        s.State,
        s.BatteryLevel,
        s.ChargingState,
        s.Position?.Row,
        s.Position?.Column,
        s.Position?.Layer,
        s.IsLoaded,
        s.InHoist,
        s.HoistId,
        s.UpdatedAt.UtcDateTime);
}
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~WcsEngineTests"
```
Expected: PASS（3 个测试全部通过）。

- [ ] **Step 5: 提交 Task 6**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 实现 WCS 单调度循环引擎、控制服务与 DI 注册" }
```


---

### Task 7: WebApi 集成（SignalR `/hubs/monitor`、`DevicesController`、`TasksController` 重发、`LayoutsController` 重载、`WcsHealthCheck`）

**Files:**
- Create: `src/WcsDemoWebApi/Hubs/IMonitorHubClient.cs`
- Create: `src/WcsDemoWebApi/Hubs/MonitorHub.cs`
- Create: `src/WcsDemoWebApi/Hubs/SignalRMonitorNotifier.cs`
- Create: `src/WcsDemoWebApi/Common/WcsHealthCheck.cs`
- Create: `src/WcsDemoWebApi/Controllers/DevicesController.cs`
- Modify: `src/WcsDemoWebApi/Controllers/TasksController.cs`
- Modify: `src/WcsDemoWebApi/Controllers/LayoutsController.cs`
- Modify: `src/WcsDemoWebApi/Program.cs`
- Modify: `src/WcsDemoWebApi/appsettings.json`
- Modify: `tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj`
- Modify: `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs`
- Create: `tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs`

**Interfaces:**
- Consumes: `IWcsControlService`、`IWcsEngineControl`、`IWcsMonitorNotifier`、`AddWcsEngine`、`AuthPolicies`、`ApiResponse<T>`、`ILayoutService`、`ITransferTaskRepository`
- Produces:
  - `IMonitorHubClient`（强类型 8 个客户端推送方法：`DeviceStatusChanged`、`TaskProgress`、`TaskCompleted`、`TaskFailed`、`LayoutPublished`、`TaskWaiting`、`TaskRerouted`、`RelocationCreated`）
  - `MonitorHub`（`/hubs/monitor`，`[Authorize(Policy = AuthPolicies.ViewerOrAbove)]`）
  - `SignalRMonitorNotifier : IWcsMonitorNotifier`
  - `WcsHealthCheck : IHealthCheck`（挂入 `/health`）
  - `DevicesController`：`GET /api/v1/devices`、`GET /api/v1/devices/{deviceId}`、`GET /api/v1/devices/reservations`、`POST /api/v1/devices/{deviceId}/clear-fault`、`POST /api/v1/devices/{deviceId}/query-status`
  - `TasksController`：`POST /api/v1/tasks/{id:long}/requeue`（`OperatorOrAbove`）
  - `LayoutsController`：`Publish` / `Rollback` 后触发 `IWcsEngineControl.RequestLayoutReloadAsync` 与 `IWcsMonitorNotifier.NotifyLayoutPublishedAsync`

- [ ] **Step 1: 配置测试项目并编写 Task 7 失败测试（`WcsAndSignalRApiTests`）**

修改 `tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="coverlet.collector" Version="6.0.4" />
    <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.1" />
    <PackageReference Include="Microsoft.AspNetCore.SignalR.Client" Version="10.0.1" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" Version="9.0.23" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\WcsDemoWebApi\WcsDemoWebApi.csproj" />
    <ProjectReference Include="..\..\src\WcsDemo.DeviceSimulator\WcsDemo.DeviceSimulator.csproj" />
  </ItemGroup>

</Project>
```

修改 `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs`（保留无参构造函数兼容现有 `IClassFixture<WcsWebApiFactory>`，新增 `bool enableWcsEngine` 与 `extraConfig`）：

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemoWebApi.Tests;

/// <summary>WebApi 集成测试工厂（使用独立内存数据库与测试 JWT 配置）。</summary>
public sealed class WcsWebApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"webapi-tests-{Guid.NewGuid():N}";
    private readonly bool _enableWcsEngine;
    private readonly IReadOnlyDictionary<string, string?>? _extraConfig;

    public WcsWebApiFactory()
        : this(enableWcsEngine: false, extraConfig: null)
    {
    }

    public WcsWebApiFactory(
        bool enableWcsEngine,
        IReadOnlyDictionary<string, string?>? extraConfig = null)
    {
        _enableWcsEngine = enableWcsEngine;
        _extraConfig = extraConfig;
    }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Jwt:SigningKey"] = "wcsdemo-test-signing-key-at-least-32-bytes!",
                ["Jwt:Issuer"] = "WcsDemo.Tests",
                ["Jwt:Audience"] = "WcsDemo.Tests.Client",
                ["Jwt:ExpireMinutes"] = "60",
                ["Identity:SeedDefaultAdmin"] = "true",
                ["Serilog:ConsoleOnly"] = "true",
                ["Wcs:Enabled"] = _enableWcsEngine ? "true" : "false",
            };

            if (_extraConfig is not null)
            {
                foreach (var kv in _extraConfig)
                    settings[kv.Key] = kv.Value;
            }

            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<WcsDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<IDbContextOptionsConfiguration<WcsDbContext>>();

            services.AddDbContext<WcsDbContext>(options =>
                options.UseInMemoryDatabase(_dbName));
        });
    }

    public async Task<ApplicationUser> SeedUserAsync(
        string userName,
        string password,
        string role,
        bool isActive = true,
        string? displayName = null)
    {
        using var scope = Services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        if (!await roleManager.RoleExistsAsync(role))
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole(role));
            if (!roleResult.Succeeded)
                throw new InvalidOperationException(string.Join("; ", roleResult.Errors.Select(e => e.Description)));
        }

        var existing = await userManager.FindByNameAsync(userName);
        if (existing is not null)
            return existing;

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = $"{userName}@wcsdemo.local",
            EmailConfirmed = true,
            DisplayName = displayName ?? userName,
            IsActive = isActive,
            CreatedAt = DateTime.UtcNow,
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
            throw new InvalidOperationException(string.Join("; ", createResult.Errors.Select(e => e.Description)));

        var addRoleResult = await userManager.AddToRoleAsync(user, role);
        if (!addRoleResult.Succeeded)
            throw new InvalidOperationException(string.Join("; ", addRoleResult.Errors.Select(e => e.Description)));

        return user;
    }

    public async Task<string> LoginAndGetTokenAsync(string userName, string password)
    {
        using var client = CreateClient();
        var loginResp = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { userName, password });
        loginResp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await loginResp.Content.ReadAsStreamAsync());
        var token = doc.RootElement
            .GetProperty("data")
            .GetProperty("token")
            .GetString();

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("登录响应未包含有效的 JWT Token");

        return token;
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string userName, string password)
    {
        var token = await LoginAndGetTokenAsync(userName, password);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
```

创建 `tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs`：

```csharp
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Wms.Services;

namespace WcsDemoWebApi.Tests;

public sealed class WcsAndSignalRApiTests
{
    private static LayoutDraft CreateValidDraft()
    {
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new LayoutCellDraft(layer, 1, 1, GridCellKind.HoistAccess, GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 1, 2, GridCellKind.Aisle, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 3, GridCellKind.ChargingStation, GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 4, GridCellKind.HoistAccess, GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 1, GridCellKind.Aisle, GridDirection.North | GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Aisle, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, GridCellKind.Buffer, GridDirection.North | GridDirection.West));
        }

        var devices = new List<LayoutDeviceDraft>
        {
            new("SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 85),
            new("CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1, null),
            new("LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1, null),
            new("LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1, null),
        };

        return new LayoutDraft("SignalR测试仓", 3, 4, 2, cells, devices);
    }

    [Fact]
    public async Task SignalRHub_RequiresJwtAndBroadcastsLayoutPublishedOnPublish()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        using var adminClient = await factory.CreateAuthenticatedClientAsync("admin", "Admin@123");
        var token = await factory.LoginAndGetTokenAsync("admin", "Admin@123");

        // 无令牌连接应被拒绝
        await using var unauthConn = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/monitor"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        await Assert.ThrowsAnyAsync<Exception>(() => unauthConn.StartAsync());

        var receivedLayout = new TaskCompletionSource<LayoutPublishedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var authConn = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, $"/hubs/monitor?access_token={Uri.EscapeDataString(token)}"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();

        authConn.On<LayoutPublishedEvent>("LayoutPublished", payload => receivedLayout.TrySetResult(payload));
        await authConn.StartAsync();

        var publishResp = await adminClient.PostAsJsonAsync("/api/v1/layouts/publish", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        publishResp.EnsureSuccessStatusCode();

        var completed = await Task.WhenAny(receivedLayout.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(receivedLayout.Task, completed);
        var ev = await receivedLayout.Task;
        Assert.Equal(1, ev.VersionNumber);
    }

    [Fact]
    public async Task DevicesAndTaskRequeueEndpoints_EnforceRbacAndValidateState()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        var viewerName = $"vw_{Guid.NewGuid():N}"[..16];
        var opName = $"op_{Guid.NewGuid():N}"[..16];
        await factory.SeedUserAsync(viewerName, "View@123", AppRoles.Viewer);
        await factory.SeedUserAsync(opName, "Oper@123", AppRoles.Operator);

        using var viewerClient = await factory.CreateAuthenticatedClientAsync(viewerName, "View@123");
        using var opClient = await factory.CreateAuthenticatedClientAsync(opName, "Oper@123");

        // Viewer 可读设备与预约视图，但不能清故障或重发任务
        var devicesResp = await viewerClient.GetAsync("/api/v1/devices");
        Assert.Equal(HttpStatusCode.OK, devicesResp.StatusCode);
        var resResp = await viewerClient.GetAsync("/api/v1/devices/reservations");
        Assert.Equal(HttpStatusCode.OK, resResp.StatusCode);

        var forbiddenClear = await viewerClient.PostAsync("/api/v1/devices/SHUTTLE-01/clear-fault", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenClear.StatusCode);

        // 写入一条失败任务供 Operator 重发
        long failedTaskId;
        using (var scope = factory.Services.CreateScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var failed = new TransferTask("TSK-API-FAIL", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C01-L01", "IN-API-1");
            failed.Fail("STEP_TIMEOUT");
            await tasks.AddAsync(failed);
            await uow.SaveChangesAsync();
            failedTaskId = failed.Id;
        }

        var forbiddenRequeue = await viewerClient.PostAsync($"/api/v1/tasks/{failedTaskId}/requeue", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRequeue.StatusCode);

        var requeueResp = await opClient.PostAsync($"/api/v1/tasks/{failedTaskId}/requeue", null);
        Assert.Equal(HttpStatusCode.OK, requeueResp.StatusCode);
        using var doc = await JsonDocument.ParseAsync(await requeueResp.Content.ReadAsStreamAsync());
        Assert.Equal("Queued", doc.RootElement.GetProperty("data").GetProperty("status").GetString());

        // /health 包含 wcs 探针
        using var anon = factory.CreateClient();
        var healthResp = await anon.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
    }
}
```

- [ ] **Step 2: 运行测试验证编译失败**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter "FullyQualifiedName~WcsAndSignalRApiTests"
```
Expected: FAIL（`MonitorHub`、`DevicesController`、`WcsHealthCheck` 等未实现）。

- [ ] **Step 3: 实现 SignalR Hub/Notifier、`DevicesController`、`WcsHealthCheck` 并扩展 `TasksController`、`LayoutsController`、`Program.cs` 与 `appsettings.json`**

创建 `src/WcsDemoWebApi/Hubs/IMonitorHubClient.cs`：

```csharp
using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>SignalR 监控大屏客户端强类型方法契约（方法名对齐设计 8.3）。</summary>
public interface IMonitorHubClient
{
    Task DeviceStatusChanged(DeviceStatusChangedEvent payload);
    Task TaskProgress(TaskProgressEvent payload);
    Task TaskCompleted(TaskTerminalEvent payload);
    Task TaskFailed(TaskTerminalEvent payload);
    Task LayoutPublished(LayoutPublishedEvent payload);
    Task TaskWaiting(TaskWaitingEvent payload);
    Task TaskRerouted(TaskReroutedEvent payload);
    Task RelocationCreated(RelocationCreatedEvent payload);
}
```

创建 `src/WcsDemoWebApi/Hubs/MonitorHub.cs`：

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using WcsDemoWebApi.Auth;

namespace WcsDemoWebApi.Hubs;

/// <summary>实时监控中心 SignalR Hub。</summary>
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class MonitorHub : Hub<IMonitorHubClient>;
```

创建 `src/WcsDemoWebApi/Hubs/SignalRMonitorNotifier.cs`：

```csharp
using Microsoft.AspNetCore.SignalR;
using WcsDemo.Domain.Wcs;

namespace WcsDemoWebApi.Hubs;

/// <summary>基于 SignalR IHubContext 的实时监控事件广播器。</summary>
public sealed class SignalRMonitorNotifier(IHubContext<MonitorHub, IMonitorHubClient> hubContext)
    : IWcsMonitorNotifier
{
    public Task NotifyDeviceStatusChangedAsync(DeviceStatusChangedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.DeviceStatusChanged(payload);

    public Task NotifyTaskProgressAsync(TaskProgressEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskProgress(payload);

    public Task NotifyTaskCompletedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskCompleted(payload);

    public Task NotifyTaskFailedAsync(TaskTerminalEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskFailed(payload);

    public Task NotifyLayoutPublishedAsync(LayoutPublishedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.LayoutPublished(payload);

    public Task NotifyTaskWaitingAsync(TaskWaitingEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskWaiting(payload);

    public Task NotifyTaskReroutedAsync(TaskReroutedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.TaskRerouted(payload);

    public Task NotifyRelocationCreatedAsync(RelocationCreatedEvent payload, CancellationToken ct = default) =>
        hubContext.Clients.All.RelocationCreated(payload);
}
```

创建 `src/WcsDemoWebApi/Common/WcsHealthCheck.cs`：

```csharp
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WcsDemo.Wcs.Engine;

namespace WcsDemoWebApi.Common;

/// <summary>WCS 引擎、设备连接与预约队列健康检查。</summary>
public sealed class WcsHealthCheck(IWcsEngineControl engineControl) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var snapshot = engineControl.GetHealthSnapshot();
        var data = new Dictionary<string, object>
        {
            ["enabled"] = snapshot.Enabled,
            ["initialized"] = snapshot.IsInitialized,
            ["connectedDevices"] = snapshot.ConnectedDeviceCount,
            ["totalDevices"] = snapshot.TotalDeviceCount,
            ["activeTasks"] = snapshot.ActiveTaskCount,
            ["activeReservations"] = snapshot.ActiveReservationCount,
            ["layoutVersionNumber"] = snapshot.CurrentLayoutVersionNumber ?? 0,
        };

        if (!snapshot.Enabled)
            return Task.FromResult(HealthCheckResult.Healthy("WCS 调度引擎已禁用", data));

        if (!snapshot.IsInitialized)
            return Task.FromResult(HealthCheckResult.Degraded("WCS 尚未加载已发布布局", null, data));

        if (snapshot.TotalDeviceCount > 0 && snapshot.ConnectedDeviceCount < snapshot.TotalDeviceCount)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                $"部分设备离线（已连接 {snapshot.ConnectedDeviceCount}/{snapshot.TotalDeviceCount}）",
                null,
                data));
        }

        return Task.FromResult(HealthCheckResult.Healthy("WCS 引擎与设备连接正常", data));
    }
}
```

创建 `src/WcsDemoWebApi/Controllers/DevicesController.cs`：

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Wcs.Engine;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

/// <summary>WCS 设备实时状态、空间预约视图与人工清故障控制接口。</summary>
[ApiController]
[Route("api/v1/devices")]
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class DevicesController(IWcsControlService wcsControl) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DeviceViewDto>>>> List(
        CancellationToken cancellationToken)
    {
        var devices = await wcsControl.ListDevicesAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<DeviceViewDto>>.Ok(devices));
    }

    [HttpGet("reservations")]
    public ActionResult<ApiResponse<IReadOnlyList<ReservationViewDto>>> ListReservations()
    {
        var entries = wcsControl.ListReservations();
        return Ok(ApiResponse<IReadOnlyList<ReservationViewDto>>.Ok(entries));
    }

    [HttpGet("{deviceId}")]
    public async Task<ActionResult<ApiResponse<DeviceViewDto>>> GetById(
        string deviceId,
        CancellationToken cancellationToken)
    {
        var device = await wcsControl.GetDeviceAsync(deviceId, cancellationToken);
        return Ok(ApiResponse<DeviceViewDto>.Ok(device));
    }

    [HttpPost("{deviceId}/clear-fault")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<object?>>> ClearFault(
        string deviceId,
        CancellationToken cancellationToken)
    {
        await wcsControl.ClearFaultAsync(deviceId, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<object?>.Ok(null, $"已向设备 {deviceId} 发送清故障指令"));
    }

    [HttpPost("{deviceId}/query-status")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<object?>>> QueryStatus(
        string deviceId,
        CancellationToken cancellationToken)
    {
        await wcsControl.QueryStatusAsync(deviceId, cancellationToken);
        return Ok(ApiResponse<object?>.Ok(null, $"已向设备 {deviceId} 发送状态查询"));
    }
}
```

修改 `src/WcsDemoWebApi/Controllers/TasksController.cs`（注入 `IWcsControlService` 并增加 `POST /{id:long}/requeue`）：

1. 在文件顶部添加 `using WcsDemo.Wcs.Engine;`。
2. 类主构造函数追加 `IWcsControlService wcsControl` 参数。
3. 在 `ListEvents` 之后添加：

```csharp
    /// <summary>人工清障后重新下发失败任务（操作员及以上）。</summary>
    [HttpPost("{id:long}/requeue")]
    [Authorize(Policy = AuthPolicies.OperatorOrAbove)]
    public async Task<ActionResult<ApiResponse<TransferTaskResponse>>> Requeue(
        long id,
        CancellationToken cancellationToken)
    {
        var task = await wcsControl.RequeueTaskAsync(id, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<TransferTaskResponse>.Ok(ToTaskResponse(task), "任务已重新排队等待调度"));
    }
```

修改 `src/WcsDemoWebApi/Controllers/LayoutsController.cs`（注入 `IWcsEngineControl` 与 `IWcsMonitorNotifier`）：

1. 添加 `using WcsDemo.Domain.Wcs;` 与 `using WcsDemo.Wcs.Engine;`。
2. 主构造函数增加 `IWcsEngineControl engineControl, IWcsMonitorNotifier monitorNotifier`。
3. 在 `Publish` 返回前加入：

```csharp
        await engineControl.RequestLayoutReloadAsync(cancellationToken);
        await monitorNotifier.NotifyLayoutPublishedAsync(
            new LayoutPublishedEvent(published.WarehouseId, published.CurrentVersionNumber, published.PublishedAt),
            cancellationToken);
```

4. 在 `Rollback` 返回前加入：

```csharp
        await engineControl.RequestLayoutReloadAsync(cancellationToken);
        await monitorNotifier.NotifyLayoutPublishedAsync(
            new LayoutPublishedEvent(layout.WarehouseId, layout.CurrentVersionNumber, layout.PublishedAt),
            cancellationToken);
```

修改 `src/WcsDemoWebApi/Program.cs`：

1. 添加引用 `using WcsDemo.Domain.Wcs;`、`using WcsDemo.Wcs;`、`using WcsDemoWebApi.Hubs;`。
2. 在 `builder.Services.AddWcsWms();` 之后注册：

```csharp
builder.Services.AddWcsEngine(builder.Configuration);
builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PayloadSerializerOptions.Converters.Add(
            new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    });
builder.Services.AddSingleton<IWcsMonitorNotifier, SignalRMonitorNotifier>();
```

3. 在 `JwtBearerEvents` 中追加 `OnMessageReceived`（保留既有 `OnTokenValidated`）：

```csharp
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/monitor"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            },
```

4. 在 `builder.Services.AddHealthChecks()` 中链式追加 `.AddCheck<WcsHealthCheck>("wcs")`；在 `app.MapControllers();` 之后追加 `app.MapHub<MonitorHub>("/hubs/monitor");`。

修改 `src/WcsDemoWebApi/appsettings.json`：**仅在根对象内追加 `"Wcs"` 配置节**（保留既有的 `ConnectionStrings`、`Jwt`、`Identity`、`SimulatorAuth`、`Serilog` 不动）：

```json
  "Wcs": {
    "Enabled": true,
    "SimulatorHost": "127.0.0.1",
    "HeartbeatIntervalSeconds": 3,
    "HeartbeatTimeoutSeconds": 9,
    "ReconnectDelaySeconds": 2,
    "ConnectTimeoutSeconds": 5,
    "StepTimeoutSeconds": 30,
    "ScheduleIntervalMs": 200,
    "SnapshotFlushIntervalSeconds": 5,
    "ReservationWindowAhead": 2,
    "FailTaskWhenRerouteLimitExceeded": false
  },
```

- [ ] **Step 4: 运行测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj
```
Expected: PASS（既有 20 个测试 + 新增 `WcsAndSignalRApiTests` 全部通过）。

- [ ] **Step 5: 提交 Task 7**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/src/WcsDemoWebApi WcsDemoSolution/tests/WcsDemoWebApi.Tests; if ($LASTEXITCODE -eq 0) { git commit -m "feat: 接入 SignalR 实时推送、设备控制 API、失败任务重发与 WCS 健康检查" }
```


---

### Task 8: 真实 TCP 设备模拟器端到端闭环集成测试 (`WcsSimulatorEndToEndTests`)

**Files:**
- Create: `tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes: `WcsEngine`、`IWcsControlService`、`IWcsEngineControl`、`AddWcsEngine`、`AddWcsWms`、`AddWcsInfrastructure`、`DeviceFactory`、`DeviceRegistry`、`DeviceTcpServer`、`FaultInjector`、`SimulatorLayout`
- Produces: 5 个覆盖真实 TCP 通信的端到端闭环集成测试（入库+出库、跨层移库、盲巷清障+LIFO恢复、故障注入+清故障+重发、低电量自动充电+充满离桩）

- [ ] **Step 1: 编写 Task 8 端到端集成测试文件**

创建 `tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`：

```csharp
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WcsDemo.Contracts.Devices;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using WcsDemo.DeviceSimulator.Layout;
using WcsDemo.DeviceSimulator.Networking;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Wcs.Engine;
using WcsDemo.Wms;
using WcsDemo.Wms.Services;
using SimGridCellType = WcsDemo.DeviceSimulator.Layout.GridCellType;
using SimGridDirection = WcsDemo.DeviceSimulator.Layout.GridDirection;

namespace WcsDemo.Wcs.Tests;

public sealed class WcsSimulatorEndToEndTests
{
    private sealed class E2EHarness : IAsyncDisposable
    {
        private readonly CancellationTokenSource _tickCts = new();
        private Task? _tickLoop;

        public required ServiceProvider Services { get; init; }
        public required DeviceRegistry Registry { get; init; }
        public required DeviceTcpServer TcpServer { get; init; }
        public required FaultInjector FaultInjector { get; init; }
        public required WcsEngine Engine { get; init; }

        public static async Task<E2EHarness> StartAsync(
            LayoutDraft draft,
            double chargeRatePerSecond = 50,
            int failOnTaskNumber = 0)
        {
            var dbName = $"wcs-e2e-{Guid.NewGuid():N}";
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Wcs:Enabled"] = "true",
                    ["Wcs:SimulatorHost"] = "127.0.0.1",
                    ["Wcs:ScheduleIntervalMs"] = "20",
                    ["Wcs:HeartbeatIntervalSeconds"] = "2",
                    ["Wcs:HeartbeatTimeoutSeconds"] = "9",
                    ["Wcs:ReconnectDelaySeconds"] = "1",
                    ["Wcs:ConnectTimeoutSeconds"] = "3",
                    ["Wcs:StepTimeoutSeconds"] = "15",
                    ["Wcs:SnapshotFlushIntervalSeconds"] = "2",
                    ["Wcs:ReservationWindowAhead"] = "2",
                })
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddWcsInfrastructure("server=localhost;database=unused;user=u;password=p");
            services.RemoveAll<DbContextOptions<WcsDbContext>>();
            services.RemoveAll<WcsDbContext>();
            services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(dbName));
            services.AddWcsWms();
            services.AddWcsEngine(config);

            var sp = services.BuildServiceProvider();

            using (var scope = sp.CreateScope())
            {
                var layoutService = scope.ServiceProvider.GetRequiredService<ILayoutService>();
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                await layoutService.PublishAsync(draft, "e2e-seed");
                await settingsService.UpdateSimulationSettingAsync(
                    new SimulationSettingUpdate(
                        TravelSecondsPerCell: 0.04,
                        ForkSecondsPerOperation: 0.04,
                        ConveyorSecondsPerSegment: 0.04,
                        LiftSecondsPerLayer: 0.04,
                        BatteryDrainPerCell: 0.2,
                        ForkBatteryDrain: 0.5,
                        ChargeRatePerSecond: chargeRatePerSecond,
                        TargetChargeLevel: 90,
                        StatusReportIntervalSeconds: 1,
                        RandomFailureRate: 0,
                        FailOnTaskNumber: failOnTaskNumber,
                        WaitTimeoutSeconds: 60,
                        RerouteLimit: 1),
                    "e2e-seed");
            }

            var simLayout = ToSimulatorLayout(draft, chargeRatePerSecond, failOnTaskNumber);
            var faultInjector = new FaultInjector(simLayout.Simulation.FaultInjection);
            var registry = new DeviceRegistry();
            registry.Replace(DeviceFactory.Create(simLayout, faultInjector));

            var tcpServer = new DeviceTcpServer(
                NullLogger<DeviceTcpServer>.Instance,
                registry,
                Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
            await tcpServer.StartAsync(registry.Ports.ToList());

            var harness = new E2EHarness
            {
                Services = sp,
                Registry = registry,
                TcpServer = tcpServer,
                FaultInjector = faultInjector,
                Engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>(),
            };

            harness._tickLoop = Task.Run(() => harness.RunSimulatorTickLoopAsync());
            await harness.Engine.StartAsync(CancellationToken.None);

            // 等待全部设备 TCP 建连并上报初始状态
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                var health = harness.Engine.GetHealthSnapshot();
                if (health.IsInitialized && health.ConnectedDeviceCount == health.TotalDeviceCount)
                {
                    using var checkScope = sp.CreateScope();
                    var ctrl = checkScope.ServiceProvider.GetRequiredService<IWcsControlService>();
                    var devs = await ctrl.ListDevicesAsync();
                    if (devs.All(d => d.IsConnected && d.State != DeviceRunState.Offline))
                        break;
                }
                await Task.Delay(25);
            }

            return harness;
        }

        private async Task RunSimulatorTickLoopAsync()
        {
            var tick = TimeSpan.FromMilliseconds(20);
            var sinceHeartbeat = TimeSpan.Zero;
            using var timer = new PeriodicTimer(tick);
            try
            {
                while (await timer.WaitForNextTickAsync(_tickCts.Token))
                {
                    foreach (var device in Registry.All)
                    {
                        foreach (var ev in device.Tick(tick))
                        {
                            var binding = Registry.FindBinding(ev.DeviceId);
                            if (binding is null) continue;

                            var envelope = ev switch
                            {
                                TaskCompletedEvent c => Envelope.Create(
                                    MessageType.TaskCompleted, c.DeviceId, new TaskCompletedPayload(c.StepId), c.StepId),
                                TaskFailedEvent f => Envelope.Create(
                                    MessageType.TaskFailed, f.DeviceId, new TaskFailedPayload(f.StepId, f.ErrorCode, f.Message), f.StepId),
                                DeviceStatusChangedEvent s => Envelope.Create(
                                    MessageType.StatusReport, s.Status.DeviceId, new StatusReportPayload(s.Status)),
                                _ => null,
                            };
                            if (envelope is not null)
                                TcpServer.SendToPort(binding.Port, envelope);
                        }
                    }

                    sinceHeartbeat += tick;
                    if (sinceHeartbeat >= TimeSpan.FromSeconds(1))
                    {
                        TcpServer.BroadcastHeartbeat();
                        sinceHeartbeat = TimeSpan.Zero;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async Task WaitUntilAsync(Func<IServiceProvider, Task<bool>> predicate, TimeSpan? timeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
            while (DateTime.UtcNow < deadline)
            {
                using var scope = Services.CreateScope();
                if (await predicate(scope.ServiceProvider))
                    return;
                await Task.Delay(40);
            }
            throw new TimeoutException("端到端等待条件超时");
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.StopAsync(CancellationToken.None);
            _tickCts.Cancel();
            if (_tickLoop is not null)
                await _tickLoop;
            _tickCts.Dispose();
            await TcpServer.DisposeAsync();
            await Services.DisposeAsync();
        }

        private static SimulatorLayout ToSimulatorLayout(
            LayoutDraft draft,
            double chargeRatePerSecond,
            int failOnTaskNumber)
        {
            var cells = draft.Cells.Select(c => new GridCellSpec(
                c.Layer,
                c.Row,
                c.Column,
                c.Kind switch
                {
                    GridCellKind.Location => SimGridCellType.Location,
                    GridCellKind.Aisle => SimGridCellType.Aisle,
                    GridCellKind.ChargingStation => SimGridCellType.ChargingStation,
                    GridCellKind.Buffer => SimGridCellType.Buffer,
                    GridCellKind.HoistAccess => SimGridCellType.HoistAccess,
                    _ => SimGridCellType.Location,
                },
                ToSimDirections(c.Connectivity))).ToList();

            var devices = draft.Devices.Select(d => new DeviceSpec(
                d.DeviceId,
                d.Kind switch
                {
                    DeviceKind.Shuttle => DeviceType.Shuttle,
                    DeviceKind.Conveyor => DeviceType.Conveyor,
                    DeviceKind.Lift => DeviceType.Lift,
                    _ => DeviceType.Shuttle,
                },
                d.Port,
                d.Row,
                d.Column,
                d.Layer,
                d.InitialBattery ?? 100)).ToList();

            return new SimulatorLayout(
                1,
                new WarehouseSpec(draft.Rows, draft.Columns, draft.Layers),
                devices,
                [])
            {
                Grid = new GridSpec { Cells = cells },
                Simulation = new SimulationParameters
                {
                    TravelSecondsPerCell = 0.04,
                    ForkSecondsPerOperation = 0.04,
                    ConveyorSecondsPerSegment = 0.04,
                    LiftSecondsPerLayer = 0.04,
                    BatteryDrainPerCell = 0.2,
                    ForkBatteryDrain = 0.5,
                    ChargeRatePerSecond = chargeRatePerSecond,
                    TargetChargeLevel = 90,
                    StatusReportIntervalSeconds = 1,
                    FaultInjection = new FaultInjectionOptions
                    {
                        RandomFailureRate = 0,
                        FailOnTaskNumber = failOnTaskNumber,
                    },
                },
            };
        }

        private static IReadOnlyList<SimGridDirection> ToSimDirections(Domain.Layout.GridDirection dir)
        {
            var list = new List<SimGridDirection>();
            if (dir.HasFlag(Domain.Layout.GridDirection.North)) list.Add(SimGridDirection.North);
            if (dir.HasFlag(Domain.Layout.GridDirection.East)) list.Add(SimGridDirection.East);
            if (dir.HasFlag(Domain.Layout.GridDirection.South)) list.Add(SimGridDirection.South);
            if (dir.HasFlag(Domain.Layout.GridDirection.West)) list.Add(SimGridDirection.West);
            return list;
        }
    }

    private static int[] AllocateDistinctPorts(int count)
    {
        var listeners = new List<TcpListener>(count);
        var ports = new int[count];
        try
        {
            for (var i = 0; i < count; i++)
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                listeners.Add(l);
                ports[i] = ((IPEndPoint)l.LocalEndpoint).Port;
            }
        }
        finally
        {
            foreach (var l in listeners)
                l.Stop();
        }
        return ports;
    }

    private static LayoutDraft CreateStandardDraft(double shuttleBattery = 90)
    {
        var ports = AllocateDistinctPorts(4);
        var cells = new List<LayoutCellDraft>();
        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new LayoutCellDraft(layer, 1, 1, GridCellKind.HoistAccess, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 3, GridCellKind.ChargingStation, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 1, 4, GridCellKind.HoistAccess, Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 1, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South));
            cells.Add(new LayoutCellDraft(layer, 2, 2, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 3, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 2, 4, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.South | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 1, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East));
            cells.Add(new LayoutCellDraft(layer, 3, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 3, GridCellKind.Buffer, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West));
            cells.Add(new LayoutCellDraft(layer, 3, 4, GridCellKind.Aisle, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.West));
        }

        return new LayoutDraft(
            "E2E标准仓",
            3,
            4,
            2,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 2, 1, 1, shuttleBattery),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[1], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, ports[2], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-02", DeviceKind.Lift, ports[3], 1, 4, 1, null),
            ]);
    }

    private static LayoutDraft CreateBlindAlleyDraft()
    {
        var ports = AllocateDistinctPorts(3);
        var cells = new List<LayoutCellDraft>
        {
            new(1, 1, 1, GridCellKind.HoistAccess, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.South),
            new(1, 1, 2, GridCellKind.Aisle, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 1, 3, GridCellKind.ChargingStation, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 1, 4, GridCellKind.Buffer, Domain.Layout.GridDirection.West),
            new(1, 2, 1, GridCellKind.Location, Domain.Layout.GridDirection.North | Domain.Layout.GridDirection.East),
            new(1, 2, 2, GridCellKind.Location, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 2, 3, GridCellKind.Location, Domain.Layout.GridDirection.East | Domain.Layout.GridDirection.West),
            new(1, 2, 4, GridCellKind.Location, Domain.Layout.GridDirection.West),
        };

        return new LayoutDraft(
            "E2E盲巷仓",
            2,
            4,
            1,
            cells,
            [
                new LayoutDeviceDraft("SHUTTLE-01", DeviceKind.Shuttle, ports[0], 1, 2, 1, 90),
                new LayoutDeviceDraft("CONVEYOR-01", DeviceKind.Conveyor, ports[1], 1, 1, 1, null),
                new LayoutDeviceDraft("LIFT-01", DeviceKind.Lift, ports[2], 1, 1, 1, null),
            ]);
    }

    [Fact]
    public async Task InboundThenOutbound_CompletesFullLoopWithRealSimulator()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft());

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var inbound = scope.ServiceProvider.GetRequiredService<IInboundService>();
            var item = await items.CreateAsync("SKU-E2E-1", "端到端物料", "标准箱");
            await inbound.CreateAsync("IN-E2E-1", [new OrderLineInput(item.Id, 10)]);
            await inbound.ReceiveAsync("IN-E2E-1", "e2e");
        }
        harness.Engine.NotifyWakeup("inbound");

        await harness.WaitUntilAsync(async sp =>
        {
            var inbound = sp.GetRequiredService<IInboundService>();
            var order = await inbound.GetByNoAsync("IN-E2E-1");
            return order?.Status == InboundOrderStatus.Completed;
        });

        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var outbound = scope.ServiceProvider.GetRequiredService<IOutboundService>();
            var item = (await items.ListAsync()).Single();
            await outbound.CreateAsync("OUT-E2E-1", [new OrderLineInput(item.Id, 10)]);
            await outbound.AllocateAsync("OUT-E2E-1", "e2e");
            await outbound.StartPickingAsync("OUT-E2E-1", "e2e");
        }
        harness.Engine.NotifyWakeup("outbound");

        await harness.WaitUntilAsync(async sp =>
        {
            var outbound = sp.GetRequiredService<IOutboundService>();
            var containers = sp.GetRequiredService<IContainerRepository>();
            var order = await outbound.GetByNoAsync("OUT-E2E-1");
            var all = await containers.ListAllAsync();
            return order?.Status == OutboundOrderStatus.Completed
                && all.Single().Status == ContainerStatus.Outbound;
        });
    }

    [Fact]
    public async Task CrossLayerMove_RidesHoistAndUpdatesInventoryLocation()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft());

        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-MV", "跨层移库物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C04-L02"))!;
            src.Occupy();
            var ctn = new Container("CTN-CROSS-1", item.Id, 5, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
        }
        harness.Engine.NotifyWakeup("move");

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var order = await relocation.GetByNoAsync(orderNo);
            var dst = await locations.GetByCodeAsync("R2-C04-L02");
            return order?.Status == MoveOrderStatus.Completed && dst?.Status == LocationStatus.Occupied;
        });
    }

    [Fact]
    public async Task BlindAlleyClearance_AndLifoRestore_CompletesEndToEnd()
    {
        await using var harness = await E2EHarness.StartAsync(CreateBlindAlleyDraft());

        long c21Id;
        long c22Id;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-CLR", "清障物料", "标准箱");
            var loc21 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc22 = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            var loc23 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc21.Occupy();
            loc22.Occupy();
            var c21 = new Container("CTN-BLK-21", item.Id, 1, loc21.Id);
            var c22 = new Container("CTN-TGT-22", item.Id, 1, loc22.Id);
            await containers.AddAsync(c21);
            await containers.AddAsync(c22);
            await db.SaveChangesAsync();
            c21Id = c21.Id;
            c22Id = c22.Id;

            await relocation.CreateAndStartAsync(c22.Id, loc23.Id, "e2e");
        }
        harness.Engine.NotifyWakeup("clearance");

        await harness.WaitUntilAsync(async sp =>
        {
            var containers = sp.GetRequiredService<IContainerRepository>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var c21 = await containers.GetByIdAsync(c21Id);
            var c22 = await containers.GetByIdAsync(c22Id);
            var loc21 = await locations.GetByCodeAsync("R2-C01-L01");
            var loc23 = await locations.GetByCodeAsync("R2-C03-L01");
            return c21?.Status == ContainerStatus.InStock && c21.LocationId == loc21!.Id
                && c22?.Status == ContainerStatus.InStock && c22.LocationId == loc23!.Id;
        }, TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task FaultInjection_ClearFaultAndRequeue_RecoversAndCompletes()
    {
        await using var harness = await E2EHarness.StartAsync(CreateStandardDraft(), failOnTaskNumber: 1);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-FLT", "故障测试物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C02-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-FLT-1", item.Id, 2, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("fault-test");

        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var t = await tasks.GetByIdAsync(taskId);
            return t?.Status == TransferTaskStatus.Failed;
        });

        // 清除故障注入并人工复位清故障、重发任务
        harness.FaultInjector.Update(new FaultInjectionOptions { FailOnTaskNumber = 0, RandomFailureRate = 0 });
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var dev = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return dev.State == DeviceRunState.Idle;
        });

        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var order = await relocation.GetByNoAsync(orderNo);
            return order?.Status == MoveOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task LowBattery_AutoChargesToTargetAndLeavesCharger()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(shuttleBattery: 15),
            chargeRatePerSecond: 60);

        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var allTasks = await tasks.ListAllAsync();
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");

            var chargeDone = allTasks.Any(t => t.Type == TransferTaskType.Charge && t.Status == TransferTaskStatus.Completed);
            var leaveDone = allTasks.Any(t => t.Type == TransferTaskType.LeaveCharger && t.Status == TransferTaskStatus.Completed);
            return chargeDone && leaveDone && shuttle.State == DeviceRunState.Idle && shuttle.BatteryLevel >= 90;
        }, TimeSpan.FromSeconds(15));
    }
}
```

- [ ] **Step 2: 运行端到端测试验证全部通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --filter "FullyQualifiedName~WcsSimulatorEndToEndTests"
```
Expected: PASS（5 个真实 TCP 模拟器端到端用例全绿）。

- [ ] **Step 3: 提交 Task 8**

Run (PowerShell, `BypassSandbox: true`):
```powershell
git add WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs; if ($LASTEXITCODE -eq 0) { git commit -m "test: 补齐基于真实设备模拟器的 WCS 端到端闭环集成测试" }
```

---

### Task 9: 全量构建、测试回归、EF 无漂移校验与阶段收尾

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`

- [ ] **Step 1: 全量构建（沙箱内禁用共享编译与并行）**

Run (PowerShell):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Expected: Build succeeded，0 警告 0 错误。

- [ ] **Step 2: 全量回归测试（`BypassSandbox: true`）**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build
```
Expected: 7 个测试工程（`Contracts.Tests`、`Domain.Tests`、`Infrastructure.Tests`、`Wms.Tests`、`Wcs.Tests`、`WebApi.Tests`、`DeviceSimulator.Tests`）全部 PASS，0 失败。

- [ ] **Step 3: 校验 EF Core 模型无未迁移变更**

Run (PowerShell):
```powershell
dotnet ef migrations has-pending-model-changes --project WcsDemoSolution/src/WcsDemo.Infrastructure --startup-project WcsDemoSolution/src/WcsDemoWebApi --no-build
```
Expected: 退出码 0，无 pending model changes。

- [ ] **Step 4: 收尾同步文档并提交**

阶段全部审查修复并合并 `main` 后，更新 `WcsDemoSolution/docs/progress.md`（阶段 5 标记 `✅ 完成`、补充实际交付要点、最新测试数与关键裁决）及 `CLAUDE.md`（更新当前阶段为阶段 6 前端脚手架与建模器画布），并提交收尾文档变更：

```powershell
git add WcsDemoSolution/docs/progress.md CLAUDE.md; if ($LASTEXITCODE -eq 0) { git commit -m "docs: 阶段 5 收尾并同步项目进度与交接文档" }
```