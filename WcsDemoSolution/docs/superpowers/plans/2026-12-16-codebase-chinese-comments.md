# 全仓业务代码高信噪比中文注释补齐实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 为 `WcsDemoSolution/src` 下全部 8 个业务模块（262 个源文件）系统性补齐高信噪比中文文档注释与关键“为什么”行内注释，开启 7 个后端 `.csproj` 的 XML 文档文件生成供 IDE 与 .NET 10 OpenAPI 消费，并在 `.agents/rules/code-comments.md` 建立长期注释规范。

**Architecture:** 按依赖方向由内向外拆分为 11 个体量均衡（单 Task ≤ 5,900 行）的独立 Task，在独立 `git worktree` 分支上以子代理闭环逐批实施；每个 Task 均只做纯注释增补（Task 1 除外），经编译校验（零 XML 注释警告）与独立审查（零业务逻辑漂移 + 事实准确 + 高信噪比）后提交中文 commit，最终统一执行全量 950 测试回归并同步进度文档。

**Tech Stack:** .NET 10 / C# XML Documentation (`GenerateDocumentationFile`) / Microsoft.AspNetCore.OpenApi / Vue 3 + TypeScript + JSDoc + Konva.js / Windows PowerShell 5.1。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-12-16-code-comments-design.md`

## Global Constraints

- **语言与术语**：所有文档注释与行内注释使用简体中文；保留专有名词、技术术语与代码标识符英文原文（如 `WCS`、`WMS`、`BFS`、`FIFO`、`LIFO`、`TCP`、`SignalR`、`JWT`、`DTO`、`Konva`、`HoistAccess`、`WaitingPickup`）。
- **零业务逻辑变更**：Task 2–11 严禁修改任何可执行语句、类型/方法/属性签名、访问修饰符、默认值、字面量、JSON 字段、EF 映射或 Vue 模板绑定；只允许增删改注释及紧邻注释的必要空行。
- **高信噪比红线**：公开类型/接口/公开方法/核心枚举与关键内部协作类必须补齐中文 XML 或 JSDoc 文档注释；行内注释仅说明“为什么”、状态机跃迁条件、并发锁序、竞态防护与边界约束；严禁复述代码的废话注释，严禁对明显自解释的简单字段逐行灌水。
- **事实一致性**：每条注释必须严格对照当前源码真实行为编写，严禁编造未实现的逻辑或引用过期的行为描述。
- **Windows / PowerShell 5.1 构建规范**：所有命令遵循 `.agents/rules/windows-dotnet-sandbox.md`（使用 `;` + `$LASTEXITCODE` 检查，不用 `&&`；沙箱构建附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 与 `git` 写入按需使用 `BypassSandbox: true`）。
- **Git 提交规范**：遵循 `git-commit-chinese.md`，所有提交使用 Conventional Commits 英文前缀 + 简体中文主题与正文（如 `docs(wcs): 补齐 WcsEngine 调度状态机中文注释`）。

---

### Task 1: 建立注释规范规则与开启后端 XML 文档生成

**Files:**
- Create: `.agents/rules/code-comments.md`
- Modify: `WcsDemoSolution/src/WcsDemo.Contracts/WcsDemo.Contracts.csproj`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/WcsDemo.Domain.csproj`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj`
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/WcsDemo.Wms.csproj`
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/WcsDemo.Wcs.csproj`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj`

**Interfaces:**
- Consumes: 现有 7 个 `.csproj` 构建配置。
- Produces: `.agents/rules/code-comments.md` 全仓长期规则；7 个后端项目编译期输出 `.xml` 文档文件且强制校验 `CS1570`/`CS1572`/`CS1573` 语法合法性（同时通过 `<NoWarn>$(NoWarn);1591</NoWarn>` 屏蔽未注释简单成员的告警噪音）。

- [ ] **Step 1: 创建 `.agents/rules/code-comments.md`**

写入以下完整规范内容：

```markdown
# 中文代码注释规范

在本仓库中新增或修改业务源码（`WcsDemoSolution/src`）时，必须遵守高信噪比中文注释规范：

1. **语言与术语**：
   - 文档注释与行内注释统一使用简体中文；专有名词、技术术语与代码标识符保留英文原文（如 WCS、WMS、BFS、FIFO、LIFO、TCP、SignalR、JWT、DTO、EF Core、Konva 等）。
   - 注释必须与当前代码实现 100% 一致；修改业务逻辑时必须同步更新对应注释，严禁留下过期注释。

2. **C# 文档注释（`///` XML）**：
   - 所有 `public` 类型（类、结构体、记录、接口、枚举）、公开方法、接口方法、核心枚举项，以及承担重要算法/状态管理职责的 `internal` 类型与方法，均应具备简洁准确的 `/// <summary>`。
   - 参数或返回值存在单位、坐标系、空值约定或特殊哨兵值（如 `0` 表示不限制）时，补充 `<param>` / `<returns>`；涉及线程约束、单循环假设、锁序或事务边界时，补充 `<remarks>`。
   - 不必为明显自解释的简单 DTO 属性、常规自动属性或简单样板方法堆砌废话注释；但易混字段、单位字段、兼容回溯字段必须注明含义。
   - 严禁引入无效 XML 文档标签（必须保持 0 个 `CS1570` / `CS1572` / `CS1573` 警告）。

3. **TypeScript / Vue 3 注释（JSDoc 与组件说明）**：
   - 导出的函数、API 客户端方法、Pinia Store（含主要状态与导出 action）、Composable、核心类型定义及易混字段使用 `/** ... */` JSDoc 说明。
   - `.vue` 页面与复杂组件在 `<script setup lang="ts">` 顶部用简洁块注释说明职责、核心数据流与权限边界，并对非直观 Props/Emits 及复杂交互/画布渲染函数补充注释。

4. **行内“为什么”注释（`//`）**：
   - 聚焦解释**原因与不变量**：算法意图、状态机跃迁条件、并发竞态与防死锁/防撞策略、锁顺序、豁免规则、超时与防重刷机制、时区（UTC+8 北京时间）与历史数据兼容回溯。
   - 严禁写复述代码的翻译腔注释（如 `// 遍历列表`、`// 返回结果`、`// 判断是否为空`）。
```

- [ ] **Step 2: 修改 7 个后端 `.csproj` 开启 XML 文档生成**

在以下 7 个 `.csproj` 文件的主 `<PropertyGroup>` 内追加两行：
```xml
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <NoWarn>$(NoWarn);1591</NoWarn>
```
覆盖文件：
1. `WcsDemoSolution/src/WcsDemo.Contracts/WcsDemo.Contracts.csproj`
2. `WcsDemoSolution/src/WcsDemo.Domain/WcsDemo.Domain.csproj`
3. `WcsDemoSolution/src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj`
4. `WcsDemoSolution/src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj`
5. `WcsDemoSolution/src/WcsDemo.Wms/WcsDemo.Wms.csproj`
6. `WcsDemoSolution/src/WcsDemo.Wcs/WcsDemo.Wcs.csproj`
7. `WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj`

- [ ] **Step 3: 编译解决方案验证 XML 文档输出且无 XML 注释语法警告**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，输出 0 错误，且无 `CS1570`、`CS1572`、`CS1573` 警告；各项目 `bin/Debug/net10.0/*.xml` 成功生成。

- [ ] **Step 4: 检查 `git status` / `git diff` 并提交**

```powershell
git add .agents/rules/code-comments.md WcsDemoSolution/src/*/*.csproj
git commit -m "chore: 建立中文代码注释规范并开启后端 XML 文档生成"
```

---

### Task 2: 补齐 `WcsDemo.Contracts` 与 `WcsDemo.Domain` 中文注释

**Files:**
- Modify (`WcsDemo.Contracts`, 11 文件 / 308 行):
  - `WcsDemoSolution/src/WcsDemo.Contracts/Devices/DeviceCommands.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Devices/DeviceStatus.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Devices/Enums.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Devices/Position.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Envelope.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/LengthPrefixCodec.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/MessageType.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/ProtocolJson.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/StatusMessages.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/SystemMessages.cs`
  - `WcsDemoSolution/src/WcsDemo.Contracts/Protocol/Messages/TaskMessages.cs`
- Modify (`WcsDemo.Domain`, 53 文件 / 2,482 行):
  - `Common/`: `BeijingTime.cs`, `DomainException.cs`, `Entity.cs`, `IUnitOfWork.cs`
  - `Layout/`: `BufferPosition.cs`, `ChargingPolicy.cs`, `ChargingPriority.cs`, `ChargingStation.cs`, `DeviceInstance.cs`, `DeviceKind.cs`, `GridCell.cs`, `GridCellKind.cs`, `GridDirection.cs`, `LayoutVersion.cs`, `SimulationSetting.cs`, `Warehouse.cs`
  - `Layout/Repositories/`: `ILayoutRepository.cs`, `ISettingsRepositories.cs`
  - `System/`: `OperationLog.cs`, `Repositories/IOperationLogRepository.cs`
  - `Wcs/`: `DeviceChargingState.cs`, `DeviceRunState.cs`, `DeviceStateSnapshot.cs`, `ITaskCompletionCallback.cs`, `IWcsMonitorNotifier.cs`, `TaskEvent.cs`, `TaskEventType.cs`, `TaskStep.cs`, `TaskStepStatus.cs`, `TransferTask.cs`, `TransferTaskStatus.cs`, `TransferTaskType.cs`
  - `Wcs/Repositories/`: `DeviceStateSnapshotRepository.cs`, `TaskRepositories.cs`
  - `Wms/`: `Container.cs`, `ContainerStatus.cs`, `InboundOrder.cs`, `InboundOrderLine.cs`, `InboundOrderStatus.cs`, `InventoryTransaction.cs`, `InventoryTransactionType.cs`, `Item.cs`, `Location.cs`, `LocationStatus.cs`, `MoveOrder.cs`, `MoveOrderLine.cs`, `MoveOrderStatus.cs`, `OutboundOrder.cs`, `OutboundOrderLine.cs`, `OutboundOrderStatus.cs`
  - `Wms/Repositories/`: `InventoryRepositories.cs`, `MoveOrderRepository.cs`, `OrderRepositories.cs`

**Interfaces:**
- Consumes: Task 1 的 `.agents/rules/code-comments.md` 与 XML 文档生成配置。
- Produces: 零依赖契约层与领域层完整的中文 XML 文档注释（含核心协议编解码、领域不变量、枚举语义与仓储契约），供所有上层模块 IDE 悬浮查看与 OpenAPI 复用。

- [ ] **Step 1: 逐文件精读并补齐 `WcsDemo.Contracts` 11 个文件的中文注释**

重点核查与标注：
- `LengthPrefixCodec.cs`：4 字节大端长度前缀帧格式、最大帧长防 OOM 边界、半包/拆包循环读取与流结束返回值语义。
- `Envelope.cs`、`MessageType.cs`、`ProtocolJson.cs`：协议版本、命令/应答/上报/系统控制帧分类（含 `StopCharging`、`ResetDevice`、`SetConveyorState`）、JSON 序列化选项约定。
- `DeviceCommands.cs`、`DeviceStatus.cs`、`Enums.cs`、`Position.cs`：三类设备指令常量、状态字段语义（区分 `IsLoaded` 与提升机 `HasCargo`）、坐标系 `(Row, Column, Layer)` 定义。

- [ ] **Step 2: 逐文件精读并补齐 `WcsDemo.Domain` 53 个文件的中文注释**

重点核查与标注：
- `Common/BeijingTime.cs`：全系统统一采用固定 UTC+8 北京时间偏移（避免跨平台时区 ID 差异与 MySQL `datetime(6)` 丢时区导致的 8 小时偏差），标注 `Now`/`Today`/`BatchNo` 计算语义。
- `Layout/ChargingPolicy.cs` 与 `SimulationSetting.cs`：电量阈值严格单调顺序不变量（`0 <= Critical <= Low < Interruptible < IdleTrigger <= Target <= 100`）、待机耗电与热重载判定字段语义。
- `Layout/GridDirection.cs` / `GridCellKind.cs` / `GridCell.cs` / `LayoutVersion.cs`：四向联通位掩码定义、`HoistAccess` / `ConveyorPort` / `ChargingStation` 特殊格约束与版本发布生命周期。
- `Wcs/TransferTask.cs` / `TaskStep.cs` / `TransferTaskType.cs` / `TransferTaskStatus.cs` / `IWcsMonitorNotifier.cs`：任务状态机合法跃迁（含 `Cancelled`、`WaitingForClearance`、清障/恢复/离输送线/让道/闲时补电等类型语义）、步骤生命周期与推送事件契约。
- `Wms/Container.cs` / `Location.cs` / `InboundOrder.cs` / `OutboundOrder.cs` / `MoveOrder.cs`：容器入库时间与北京时间切日批次号 `BatchNo` 不变性、库位锁定/占用状态跃迁、各类单据聚合根方法不变量；所有仓储接口的方法契约与跨版本查询语义。

- [ ] **Step 3: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.Domain/WcsDemo.Domain.csproj -p:UseSharedCompilation=false -m:1; if ($LASTEXITCODE -eq 0) { dotnet build WcsDemoSolution/src/WcsDemo.Contracts/WcsDemo.Contracts.csproj -p:UseSharedCompilation=false -m:1 }
```
Expected: 退出码 0，0 错误，无 `CS1570`/`CS1572`/`CS1573` 警告；检查 `git diff --stat` 与关键 diff 确认仅含注释变更。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Contracts WcsDemoSolution/src/WcsDemo.Domain
git commit -m "docs(domain): 补齐 Contracts 与 Domain 层中文代码注释"
```

---

### Task 3: 补齐 `WcsDemo.Infrastructure` 中文注释

**Files:**
- Modify (`WcsDemo.Infrastructure`, 25 文件 / 1,407 行):
  - `Identity/`: `ApplicationUser.cs`, `AppRoles.cs`, `IdentitySeeder.cs`
  - `InfrastructureServiceCollectionExtensions.cs`
  - `Persistence/`: `DatabaseInitializer.cs`, `WcsDbContext.cs`, `WcsDbContextFactory.cs`
  - `Persistence/Configurations/`: `ApplicationUserConfiguration.cs`, `DbTypes.cs`, `DeviceStateSnapshotConfiguration.cs`, `InventoryConfigurations.cs`, `LayoutConfigurations.cs`, `MoveOrderConfiguration.cs`, `OperationLogConfiguration.cs`, `OrderConfigurations.cs`, `SettingsConfigurations.cs`, `TaskConfigurations.cs`
  - `Persistence/Repositories/`: `DeviceStateSnapshotRepository.cs`, `InventoryRepositories.cs`, `LayoutRepository.cs`, `MoveOrderRepository.cs`, `OperationLogRepository.cs`, `OrderRepositories.cs`, `SettingsRepositories.cs`, `TaskRepositories.cs`

**Interfaces:**
- Consumes: `WcsDemo.Domain` 实体与仓储契约。
- Produces: 持久化层、EF Core 配置、仓储实现与身份初始化的完整中文文档与关键约束说明。

- [ ] **Step 1: 补齐 `Persistence/WcsDbContext.cs`、`DatabaseInitializer.cs`、`Identity/` 及 DI 注册注释**

重点核查与标注：
- `WcsDbContext.cs`：`IUnitOfWork` 事务包装策略（嵌套/外部事务协调、保存变更与异常回滚）与各 `DbSet` 分组。
- `DatabaseInitializer.cs` 与 `IdentitySeeder.cs`：启动自动迁移、默认角色/管理员种子幂等性及安全密码策略。
- `WcsDbContextFactory.cs`：仅限 `dotnet ef` 设计时工具使用及默认连接串回退规则。

- [ ] **Step 2: 补齐 10 个 `Persistence/Configurations/*.cs` 与 8 个 `Persistence/Repositories/*.cs` 注释**

重点核查与标注：
- `Configurations/*.cs`：解释关键唯一索引、复合索引、`varchar(32)` 枚举字符串持久化（支持无迁移追加新枚举值）、`DeleteBehavior` 外键级联/限制设计原因。
- `Repositories/*.cs`：说明 `AsNoTracking` 读写边界、跨布局版本批量查询（`ListBufferPositionsByIdsAsync`、`ListByIdsAsync`、`ListByOrderNosAsync`）消除 N+1 的设计意图、以及排序/分页查询语义。

- [ ] **Step 3: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Infrastructure
git commit -m "docs(infra): 补齐 Infrastructure 持久化与身份模块中文注释"
```

---

### Task 4: 补齐 `WcsDemo.DeviceSimulator` 中文注释

**Files:**
- Modify (`WcsDemo.DeviceSimulator`, 39 文件 / 3,703 行):
  - 根文件：`Program.cs`, `SimulationParameters.cs`, `SimulatorHostedService.cs`, `SimulatorOptions.cs`, `SimulatorServiceCollectionExtensions.cs`
  - `Devices/`: `BatteryModel.cs`, `CommandRejectedException.cs`, `ConveyorSimulator.cs`, `DeviceBinding.cs`, `DeviceCommandPlan.cs`, `DeviceCommandResult.cs`, `DeviceEvent.cs`, `DeviceFactory.cs`, `DeviceRegistry.cs`, `FaultInjector.cs`, `IDeviceRegistry.cs`, `ISimulatedDevice.cs`, `LiftSimulator.cs`, `ShuttleSimulator.cs`, `SimulatedDeviceBase.cs`, `SimulationWorld.cs`
  - `Layout/`: `ApiLayoutSource.cs`, `ChargingStationSpec.cs`, `DeviceSpec.cs`, `FileLayoutSource.cs`, `GridCell.cs`, `GridCellType.cs`, `GridMap.cs`, `GridMapBuilder.cs`, `GridSpec.cs`, `ILayoutSource.cs`, `LayoutJson.cs`, `LayoutValidator.cs`, `SimulatorLayout.cs`
  - `Networking/`: `ClientSession.cs`, `DeviceTcpServer.cs`
  - `Persistence/`: `ISimulatorStateStore.cs`, `JsonFileSimulatorStateStore.cs`, `SimulatorStateSnapshot.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts` 协议帧、枚举与指令定义。
- Produces: 设备模拟器全模块中文注释，清晰呈现仿真主循环、一机一端口网络模型、三类设备物理互锁与运行态持久化恢复机制。

- [ ] **Step 1: 补齐 `Devices/`（16 文件）核心仿真模型注释**

重点核查与标注：
- `SimulatedDeviceBase.cs`：统一状态机框架、5 秒周期 `StatusReport` 上报计时器与同 tick 去重机制、故障注入与指令执行生命周期。
- `ShuttleSimulator.cs`：四向移动与耗时模拟、拒绝普通指令进出 `HoistAccess`（`HOIST_ACCESS_FORBIDDEN`）防坠机规则、`EnterHoist`/`ExitHoist` 1 格进出轿厢校验、待机/行驶/搬运耗电与充电逻辑、`StopCharging` 抑制标记 `ChargingSuppressedAtStation` 与恢复策略。
- `LiftSimulator.cs`：`HasCargo` 与 `IsLoaded` 分离语义、轿厢内穿梭车绑定与互锁保护、复位解绑经 `_dirtyStatus` 维持一机一端口隔离。
- `ConveyorSimulator.cs`：入库方向检测格上载货非轿厢穿梭车并拒绝（`CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE`）的防撞门禁，以及不误伤空载车与出库方向的设计意图。
- `SimulationWorld.cs` & `DeviceFactory.cs`：无锁序反转的 `FindLoadedShuttleAt` 查询设计、轿厢绑定维护以及 `DeviceFactory.Create` 两阶段安全恢复（Pass 1 恢复提升机/输送线 → Pass 2 恢复穿梭车与轿厢绑定、`Busy -> Idle` 规范化、越界/井道格降级）。

- [ ] **Step 2: 补齐 `Layout/`（13 文件）、`Networking/`（2 文件）、`Persistence/`（3 文件）及宿主服务（5 文件）注释**

重点核查与标注：
- `GridMap.cs`、`GridMapBuilder.cs`、`LayoutValidator.cs`：四向联通图构建、严禁借道 `HoistAccess` 的路径/拓扑校验、布局来源（API 拉取与本地 JSON 文件回退）。
- `DeviceTcpServer.cs` & `ClientSession.cs`：一机一端口 TCP 监听、半包拆包循环、心跳超时、单连接接管与异步帧发送并发控制。
- `SimulatorStateSnapshot.cs` & `JsonFileSimulatorStateStore.cs`：Schema v1 快照结构、排除仿真参数的 SHA-256 布局指纹（使纯仿真参数热重载不触发状态作废）、原子 `.tmp` 替换刷盘与坏文件降级。
- `SimulatorHostedService.cs`：tick 驱动、布局热重载（区分纯参数热重载保态 vs 布局换版覆写）、离散变更即存与电量节流保存、端口冲突回滚保态及停机终刷。

- [ ] **Step 3: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator
git commit -m "docs(simulator): 补齐 DeviceSimulator 仿真器与持久化模块中文注释"
```

---

### Task 5: 补齐 `WcsDemo.Wms` 中文注释

**Files:**
- Modify (`WcsDemo.Wms`, 20 文件 / 5,072 行):
  - `WmsServiceCollectionExtensions.cs`
  - `Grid/WmsGridGraph.cs`
  - `Services/`: `DefaultConveyorAllocationStrategy.cs`, `DefaultLocationAllocationStrategy.cs`, `FifoOutboundAllocationStrategy.cs`, `IConveyorAllocationStrategy.cs`, `ILocationAllocationStrategy.cs`, `IOutboundAllocationStrategy.cs`, `InboundService.cs`, `InventoryService.cs`, `ItemService.cs`, `LayoutModels.cs`, `LayoutService.cs`, `LocationService.cs`, `OutboundService.cs`, `ReachabilityService.cs`, `RelocationService.cs`, `SettingsService.cs`, `WmsLayoutValidator.cs`, `WmsTaskCompletionCallback.cs`

**Interfaces:**
- Consumes: `WcsDemo.Domain` 聚合根与仓储契约。
- Produces: WMS 业务编排层的完整中文文档与算法/事务边界注释。

- [ ] **Step 1: 补齐网格与布局模块（`WmsGridGraph.cs`、`LayoutModels.cs`、`LayoutService.cs`、`WmsLayoutValidator.cs`）注释**

重点核查与标注：
- `WmsGridGraph.cs`：WMS 侧可达性建图（同层四向联通、禁止借道 `HoistAccess`、与 WCS 拓扑的职责区分）。
- `WmsLayoutValidator.cs`：入出入口输送线限第 1 层边界、提升机井道贯通与外侧邻格约束、多充电桩与过道连通性等校验规则原因。
- `LayoutService.cs` & `LayoutModels.cs`：草稿校验、版本发布与库位/缓冲位/设备实例全量重建、透传真实 `BufferPosition.Id` 的语义。

- [ ] **Step 2: 补齐分配策略、可达性/清障/恢复与单据回调服务（其余 16 文件）注释**

重点核查与标注：
- `ReachabilityService.cs` & `RelocationService.cs`：障碍物探测逻辑、清障由外到里顺序规划与 LIFO 由里到外恢复顺序、事务内前置标记 `WaitingForClearance` 消除派单竞态的原因、移库与清障优先级偏移。
- `DefaultLocationAllocationStrategy.cs`、`DefaultConveyorAllocationStrategy.cs`、`FifoOutboundAllocationStrategy.cs`：入库货位/输送线优选规则与按 `InboundAt` 升序的 FIFO 出库分配策略。
- `InboundService.cs`、`OutboundService.cs`、`InventoryService.cs`、`LocationService.cs`、`WmsTaskCompletionCallback.cs`：入库/出库/移库事务边界、任务完成回调中的库存流水/容器/库位状态原子更新、布局重建后历史移库记录安全回溯 `TransferTask.SourceCode`/`TargetCode` 的逻辑。
- `SettingsService.cs` & `ItemService.cs`：充电策略阈值校验、仿真参数配置与热重载通知。

- [ ] **Step 3: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.Wms/WcsDemo.Wms.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wms
git commit -m "docs(wms): 补齐 Wms 仓储编排与可达性清障模块中文注释"
```

---

### Task 6: 补齐 `WcsDemo.Wcs`（除 `WcsEngine.cs` 外 22 文件）中文注释

**Files:**
- Modify (`WcsDemo.Wcs`, 22 文件 / 5,895 行):
  - 根文件：`WcsOptions.cs`, `WcsServiceCollectionExtensions.cs`
  - `Drivers/`: `DeviceChannelEvent.cs`, `DeviceClientManager.cs`, `IDeviceClientManager.cs`, `TcpDeviceConnection.cs`
  - `State/`: `DeviceStateStore.cs`
  - `Topology/`: `WcsGridTopology.cs`
  - `Routing/`: `ChargingStandbyEvaluator.cs`, `HoistScheduler.cs`, `HoistTaskPolicy.cs`, `LiftTaskKind.cs`, `ReservationResourceKey.cs`, `RoutePlanner.cs`, `SpaceReservationManager.cs`, `StandbyAndYieldEvaluator.cs`
  - `Engine/`: `BatteryChargeScheduler.cs`, `ExecutionStage.cs`, `IWcsControlService.cs`, `IWcsEngineControl.cs`, `TransferTaskOrchestrator.cs`, `WcsControlService.cs`

**Interfaces:**
- Consumes: `WcsDemo.Contracts`、`WcsDemo.Domain` 契约与 `WcsEngine` 单调度循环协作约定。
- Produces: WCS 驱动、状态存储、拓扑寻路、空间预约、提升机/电池/让道评估与任务编排层的完整中文注释。

- [ ] **Step 1: 补齐 `Drivers/`、`State/`、`Topology/` 与根配置（8 文件）注释**

重点核查与标注：
- `TcpDeviceConnection.cs` & `DeviceClientManager.cs`：每设备独立长连接、重连退避、读写分离、统一将设备事件汇入单 `Channel` 供 `WcsEngine` 串行消费的无锁架构意图。
- `DeviceStateStore.cs`：内存实时状态快照读写、与数据库异步落盘分离原因、故障/离线/充电状态更新约定。
- `WcsGridTopology.cs`：四向联通邻接表、同层寻路排除 `HoistAccess` 防坠机约束、多充电桩与提升机外侧等候格索引。

- [ ] **Step 2: 补齐 `Routing/`（8 文件）核心算法与预约锁注释**

重点核查与标注：
- `RoutePlanner.cs`：同层 BFS 最短路径、载货状态禁经有货库位/有货输送线格的过滤规则、避障改道两级阻挡集合意图。
- `SpaceReservationManager.cs` & `ReservationResourceKey.cs`：各类资源键（`Cell`、分段前瞻 `Window`、`HoistShaft`、`ConveyorPort`、`ChargingStation`）的独占语义、`RegisterPhysicalCell` 原子清理旧物理格防幽灵墙、`TrySwitchHoistCabin` 原子切梯、`ReleaseHoistShaft` 校验 `expectedTaskId` 防跨任务误释、`TryGetCellHolder` 与 `HasWindowReservation` 用途。
- `HoistScheduler.cs`、`HoistTaskPolicy.cs`、`LiftTaskKind.cs`：空闲未占用提升机优选、无冲突进梯路径检查、三类提升机任务节拍与并行下发规则。
- `ChargingStandbyEvaluator.cs` & `StandbyAndYieldEvaluator.cs`：充满离桩防堵桩硬底线+三级偏好、出库离输送线安全待命格筛选（保证本层全部输送线与充电桩可达）、冲突即刻让道安全格筛选（不阻断输送线/充电桩/提升机进出路线）。

- [ ] **Step 3: 补齐 `Engine/` 非 `WcsEngine.cs` 的 6 个文件注释**

重点核查与标注：
- `ExecutionStage.cs`：各任务阶段与 `HoistTransferSubState`（含 `WaitingHoistAcquire`）、`TaskExecutionContext` 中 `InFlightSteps` 并发双设备跟踪与 `RerouteFailureCount` 独立计数原因。
- `TransferTaskOrchestrator.cs`：任务阶段序列编排与 Tier 0（纯空闲）> Tier 1（闲时补电途中）> Tier 2（充电中大于可打断阈值）三级选车评分逻辑。
- `BatteryChargeScheduler.cs`：低电量与闲时补电判定、同层优先→跨层空闲可达选桩规则、防刷抑制与离桩触发条件。
- `WcsControlService.cs`、`IWcsControlService.cs`、`IWcsEngineControl.cs`：外部控制 API（重发、人工确认取货、复位设备、修改输送线状态、热重载）如何安全桥接到引擎单循环。

- [ ] **Step 4: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.Wcs/WcsDemo.Wcs.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告，diff 仅含注释修改。

- [ ] **Step 5: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs
git commit -m "docs(wcs): 补齐 Wcs 拓扑寻路、空间预约与调度组件中文注释"
```

---

### Task 7: 专项补齐 `WcsDemo.Wcs/Engine/WcsEngine.cs` 中文注释

**Files:**
- Modify (`WcsDemo.Wcs`, 1 超大核心文件 / 4,387 行):
  - `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs`

**Interfaces:**
- Consumes: Task 6 中已补齐注释的全部 `Routing/`、`Drivers/`、`State/`、`Topology/` 与 `Engine/` 协作者。
- Produces: 全仓最核心单调度循环引擎的清晰、准确、高信噪比中文方法级文档与关键状态机/竞态防护行内注释。

- [ ] **Step 1: 分段精读 `WcsEngine.cs` 并补齐核心生命周期、字段与命令队列注释（约 L1–L1100）**

重点标注：
- 内部状态字段字典/集合的职责与线程归属（全部由单主循环串行访问，仅 `ConcurrentQueue` 与 `_snapshotFlushGate` 跨线程交互）。
- 常量优先级设计（`LeaveConveyorTaskPriority = 65`、`YieldTaskPriority = 100`、`MaxYieldTriggersPerTask = 3`、`YieldProbeCooldown = 1s`）的业务含义。
- `ExecuteAsync` 主循环节奏、启动恢复（`RecoverInFlightTasksAsync`、`WaitingPickup` 输送线锁重建）、布局热重载与人工介入命令队列（确认取货/复位设备/修改输送线状态）的串行处理边界。

- [ ] **Step 2: 补齐任务派发、清障串行门禁、载货防撞门禁与闲时补电安全抢占注释（约 L1101–L2400）**

重点标注：
- `DispatchQueuedTasksAsync`：源输送线被占保持 `Queued` 不提前选车；同父任务同类型（`Clearance`/`Restore`）前序子任务未全部 `Completed` 前阻塞派单；`HasLoadedShuttleAtConveyor` 四维防撞门禁；抢占闲时补电与跨层提交阶段严格等 `ExitHoist` 完成再取消的安全状态机。
- `LoadBlockedCargoCellsAsync`：为何豁免未启动 `Queued` 恢复任务目标空库位（防止外层预锁拦截里层恢复）。
- 电池策略、闲时补电与出库自动离输送线评估（`_suppressedAutoBatteryTasks`、`_suppressedAutoLeaveConveyorShuttles` 防无限重刷机制）。

- [ ] **Step 3: 补齐各执行阶段状态机、跨层独占切梯、冲突改道与空闲车即刻让道注释（约 L2401–L4387）**

重点标注：
- `ProcessCurrentStageAsync` 与各子阶段（`ConveyorTransferStage` 在申请端口锁前先查载货穿梭车防互锁死锁；`HoistTransferStage` 先占梯再移动、支持 `Charging` 态防跨层卡死、同任务双设备异步并行下发、出梯释放锁）。
- 路径分段推进、释放未用前瞻 `Window`、`RecordWaitingAsync` 冲突键变更不重置 60 秒计时器、两级避障改道 + 原路畅通快检 + 目标格被占保护 + 超时原子切梯、以及 `RerouteFailureCount >= rerouteLimit` 失败转人工介入。
- 通道/目标格/提升机出梯格刚进入冲突等待时的空闲无载货穿梭车即刻让道（`Yield`）触发、冷却与上限控制。
- 设备事件回调（`HandleDeviceEventAsync`）、步骤超时（30s）与任务收尾清理全部锁/回调 WMS 逻辑。

- [ ] **Step 4: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemo.Wcs/WcsDemo.Wcs.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告；重点抽查 `git diff WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` 确认无任何代码逻辑变更。

- [ ] **Step 5: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs
git commit -m "docs(wcs): 补齐 WcsEngine 单循环调度引擎核心状态机与防撞逻辑注释"
```

---

### Task 8: 补齐 `WcsDemoWebApi` 中文注释（供 OpenAPI 自动消费）

**Files:**
- Modify (`WcsDemoWebApi`, 29 文件 / 2,333 行):
  - `Program.cs`
  - `Auth/`: `AuthPolicies.cs`, `JwtOptions.cs`, `JwtTokenService.cs`, `SimulatorApiKeyOptions.cs`
  - `Common/`: `ApiResponse.cs`, `BeijingDateTimeJsonConverter.cs`, `DatabaseHealthCheck.cs`, `GlobalExceptionHandler.cs`, `HealthCheckProbe.cs`, `RuntimeSecurityValidator.cs`, `WcsHealthCheck.cs`
  - `Hubs/`: `IMonitorHubClient.cs`, `MonitorHub.cs`, `SignalRMonitorNotifier.cs`
  - `Controllers/`: `AuthController.cs`, `DevicesController.cs`, `InboundOrdersController.cs`, `InventoryController.cs`, `ItemsController.cs`, `LayoutsController.cs`, `LocationsController.cs`, `MoveOrdersController.cs`, `OperationLogsController.cs`, `OutboundOrdersController.cs`, `RolesController.cs`, `SettingsController.cs`, `TasksController.cs`, `UsersController.cs`

**Interfaces:**
- Consumes: `WcsDemo.Domain`、`WcsDemo.Wms`、`WcsDemo.Wcs`、`WcsDemo.Infrastructure` 与 Task 1 开启的 `GenerateDocumentationFile`。
- Produces: Web API 全层高信噪比 XML 文档注释，可直接被 .NET 10 `Microsoft.AspNetCore.OpenApi` 渲染为中文接口说明。

- [ ] **Step 1: 补齐 `Program.cs`、`Auth/`、`Common/` 与 `Hubs/`（15 文件）注释**

重点核查与标注：
- `Program.cs`：中间件管线顺序、REST 与 SignalR 统一北京时间序列化与字符串枚举策略、SignalR 查询参数 `access_token` 鉴权原因、JWT 仍按 RFC 7519 保持 UTC `exp`/`nbf` 签发的原因。
- `Auth/`：RBAC 策略层次（`ViewerOrAbove` / `OperatorOrAbove` / `AdminOnly`）、模拟器 `X-Simulator-Api-Key` 认证边界。
- `Common/`：`BeijingDateTimeJsonConverter` 与 `BeijingDateTimeOffsetJsonConverter` 的无时区 `DateTime` 补 `+08:00` 处理逻辑、`GlobalExceptionHandler` 异常类型到 HTTP 状态码映射、`RuntimeSecurityValidator` 启动密钥校验、`HealthCheckProbe` 容器探针命令入口。
- `Hubs/`：强类型实时事件客户端接口与异步广播容错逻辑。

- [ ] **Step 2: 补齐 14 个 `Controllers/*.cs` 接口文档注释**

重点核查与标注：
- 每个 Controller 类与所有公开 Action 均具备准确的中文 `/// <summary>`（说明接口用途、关键筛选参数语义与权限要求），便于 OpenAPI 消费。
- 重点标注带特殊业务边界的接口：
  - `DevicesController`：人工介入「恢复默认」与「修改输送线状态」的权限门禁与活跃任务防护。
  - `MoveOrdersController` & `TasksController`：向后兼容可选编码/父任务号字段、布局重建后按唯一单号安全回溯 `TransferTask.SourceCode`/`TargetCode`、跨筛选页补查父任务号逻辑。
  - `InventoryController`：`batchNo` 兼容 `yyyyMMdd` / `yyyy-MM-dd` 筛选语义。
  - `LayoutsController`：草稿保存、发布触发热重载及模拟器拉取接口的 API Key 鉴权。

- [ ] **Step 3: 编译校验与零逻辑变更检查**

Run (PowerShell 5.1):
```powershell
dotnet build WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj -p:UseSharedCompilation=false -m:1
```
Expected: 退出码 0，0 错误，无 XML 文档语法警告，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemoWebApi
git commit -m "docs(api): 补齐 WebApi 控制器、鉴权与 SignalR 模块中文注释"
```

---

### Task 9: 补齐 `WcsDemo.Web` 逻辑与画布渲染引擎层（36 个 `.ts` 文件）中文注释

**Files:**
- Modify (`WcsDemo.Web` TypeScript 逻辑层, 36 文件 / 5,541 行):
  - 构建与入口：`vite.config.ts`, `vitest.config.ts`, `src/main.ts`
  - `src/api/`（11 文件）：`auth.ts`, `devices.ts`, `http.ts`, `inventory.ts`, `items.ts`, `layouts.ts`, `locations.ts`, `orders.ts`, `settings.ts`, `system.ts`, `tasks.ts`
  - `src/composables/`（2 文件）：`useAuth.ts`, `useRealtime.ts`
  - `src/router/`（2 文件）：`guards.ts`, `index.ts`
  - `src/stores/`（3 文件）：`auth.ts`, `devices.ts`, `layout.ts`
  - `src/types/`（7 文件）：`api.ts`, `auth.ts`, `layout.ts`, `realtime.ts`, `system.ts`, `wcs.ts`, `wms.ts`
  - `src/utils/`（5 文件）：`connectivityCodec.ts`, `formatters.ts`, `layoutPortability.ts`, `layoutTemplates.ts`, `layoutValidator.ts`
  - `src/components/warehouse-canvas/`（3 个核心 `.ts` 文件）：`geometry.ts`, `renderer.ts`, `types.ts`

**Interfaces:**
- Consumes: 后端 REST API 与 SignalR 事件契约。
- Produces: 前端 API 客户端、状态管理、实时连接、业务工具与 Konva 2D 渲染引擎的完整中文 JSDoc 与关键“为什么”行内注释。

- [ ] **Step 1: 补齐 `src/api/`、`src/types/`、`src/router/`、`src/main.ts` 及 Vite 配置（23 文件）注释**

重点核查与标注：
- `src/api/http.ts`：Axios 实例拦截器、JWT 注入、统一解包 `ApiResponse<T>` 及 401 登出跳转逻辑。
- `src/api/*.ts`：各模块接口函数职责与关键查询参数（如 `batchNo`、筛选枚举）。
- `src/types/*.ts`：与后端 DTO 对应的核心模型及易混字段说明（如 `buffer.id`、`stagingBufferId`、`isLoaded` vs `hasCargo`、可选向后兼容编码字段）。
- `src/router/index.ts` & `guards.ts`：路由元信息权限门禁、登录恢复与无权限跳转 `/403` 流程。

- [ ] **Step 2: 补齐 `src/stores/`、`src/composables/`、`src/utils/` 与 `warehouse-canvas/*.ts`（13 文件）注释**

重点核查与标注：
- `src/composables/useRealtime.ts`：SignalR 单例连接管理、引用计数生命周期、断线重连策略与事件订阅解绑。
- `src/stores/auth.ts`、`devices.ts`、`layout.ts`：
  - `devices.ts`：订阅计数防重复注册、故障与低电量告警改为**状态跃迁触发**（避免 5s 周期上报刷屏）、实时事件告警流展示真实编码/任务号。
  - `layout.ts`：画布草稿状态、撤销/重做历史栈、`toLayoutDraftDto` 剥离持久化主键 `id` 的原因、导入草稿与 `Ctrl+Z` 兼容机制。
- `src/utils/`:
  - `connectivityCodec.ts`：四向联通位掩码编解码约定。
  - `formatters.ts`：强制按 UTC+8 北京时间格式化的 `formatDateTime` / `formatBeijingDateTimeChinese` / `isBeijingToday` 原因。
  - `layoutPortability.ts`：无损导出 `wcs-demo-layout` v1 与兼容识别 4 种 JSON 导入格式（v1 信封 / 草稿或发布 DTO / `ApiResponse` / 模拟器 `layout.json`）及严格校验逻辑。
  - `layoutValidator.ts` & `layoutTemplates.ts`：前端实时布局规则校验（与后端/模拟器一致的 `HoistAccess` / 输送线第 1 层边界约束）与预设模板构造。
- `src/components/warehouse-canvas/geometry.ts`、`renderer.ts`、`types.ts`：逻辑网格坐标与画布像素坐标互转、分层渲染（网格/联通线/库位/缓冲位/充电桩/提升机/输送线/穿梭车/路径预约高亮）、`buffer.id === container.stagingBufferId` 精确 1:1 映射渲染规则。

- [ ] **Step 3: 执行前端类型检查、ESLint 与构建验证**

Run (PowerShell 5.1):
```powershell
Push-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }; $code = $LASTEXITCODE; Pop-Location; exit $code
```
Expected: 退出码 0，`vue-tsc`、`eslint`、`vite build` 全部无错，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web
git commit -m "docs(web): 补齐前端 API、Store、工具与画布渲染引擎中文注释"
```

---

### Task 10: 补齐 `WcsDemo.Web` 可复用组件层（12 个 `.vue` 文件）中文注释

**Files:**
- Modify (`WcsDemo.Web` 组件层, 12 文件 / 3,480 行):
  - `WcsDemoSolution/src/WcsDemo.Web/src/App.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/ChargingPolicyDialog.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/devices/SimulationSettingsDialog.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/DevicePalette.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/PropertyInspector.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ValidationPanel.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/VersionHistoryDrawer.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue`

**Interfaces:**
- Consumes: Task 9 中已注释的 Store、API、Utils 与 `warehouse-canvas` 渲染器。
- Produces: 全部公共组件、建模器子组件、设备配置弹窗、任务详情抽屉及 Konva 画布组件的完整中文组件级与关键交互注释。

- [ ] **Step 1: 重点补齐 `WarehouseCanvas.vue` 与建模器/业务组件（12 文件）注释**

重点核查与标注：
- `WarehouseCanvas.vue`（785 行）：编辑模式与只读监控模式的双模式复用设计、左键拖拽/抓手工具/`Space` 临时平移与以指针为锚点的滚轮缩放数学计算、框选/绘制/点选事件防冲突机制、Konva Stage 尺寸监听与重绘节流。
- `PropertyInspector.vue`、`ModelerToolbar.vue`、`DevicePalette.vue`、`ValidationPanel.vue`、`VersionHistoryDrawer.vue`：属性面板的格类型/联通方向/设备属性双向同步、导入导出权限隔离（导出全角色、导入仅 `Admin`）、校验错误定位与版本历史切换。
- `ChargingPolicyDialog.vue` & `SimulationSettingsDialog.vue`：充电阈值严格单调约束前端校验、待机耗电与热重载配置表单逻辑。
- `TaskDetailDrawer.vue`：任务步骤时间线、事件流、真实父任务号展示与跳转交互。
- `AppShell.vue`、`EChartPanel.vue`、`App.vue`：主导航菜单按角色过滤、侧边折叠与 ECharts 实例 ResizeObserver 销毁防内存泄漏逻辑。

- [ ] **Step 2: 执行前端类型检查、ESLint 与构建验证**

Run (PowerShell 5.1):
```powershell
Push-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }; $code = $LASTEXITCODE; Pop-Location; exit $code
```
Expected: 退出码 0，diff 仅含注释修改。

- [ ] **Step 3: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/App.vue WcsDemoSolution/src/WcsDemo.Web/src/components
git commit -m "docs(web): 补齐前端画布与业务可复用组件中文注释"
```

---

### Task 11: 补齐 `WcsDemo.Web` 页面视图层（14 个 `views/*.vue` 文件）中文注释

**Files:**
- Modify (`WcsDemo.Web` 页面视图层, 14 文件 / 5,433 行):
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/DevicesView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/InboundOrdersView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/LiveMonitorView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/LoginView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/OperationLogsView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/OutboundOrdersView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/RolesView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue`
  - `WcsDemoSolution/src/WcsDemo.Web/src/views/UsersView.vue`

**Interfaces:**
- Consumes: Task 9–10 的 Store、API 与全部组件。
- Produces: 全站 14 个业务页面清晰完整的职责说明、核心交互与权限门禁注释。

- [ ] **Step 1: 重点补齐 `LiveMonitorView.vue`（1,322 行）与 `LayoutModelerView.vue`（394 行）注释**

重点核查与标注：
- `LiveMonitorView.vue`：实时监控大屏的布局加载、SignalR 实时状态与告警订阅生命周期、按 `buffer.id === container.stagingBufferId` 精确渲染暂存区托盘、选中库位信息/状态编辑与选中输送线站台状态人工介入（`isOperatorOrAbove` 权限门禁）、以及多楼层切换与路径预约叠加逻辑。
- `LayoutModelerView.vue`：键盘快捷键（`Ctrl+Z`/`Ctrl+Y`/`Space`）、草稿加载/保存/校验/发布流程、JSON 导入导出入口与未保存离开提示。

- [ ] **Step 2: 补齐其余 12 个业务与管理视图文件注释**

重点核查与标注：
- `DevicesView.vue`：三类设备实时监控、故障注入/清除、二次确认「恢复默认」人工介入及充电/仿真参数入口。
- `TasksView.vue` & `MoveOrdersView.vue`：任务中心按状态/类型/父任务号筛选与定位、失败任务重发、人工确认取货、移库单展示真实库位/缓冲位编码及点击父任务号联动跳转任务中心。
- `InventoryView.vue`、`InboundOrdersView.vue`、`OutboundOrdersView.vue`：在库容器 `batchNo` 北京时间批次筛选、库存流水回溯编码展示、入/出库单创建与明细校验。
- `DashboardView.vue`、`UsersView.vue`、`RolesView.vue`、`OperationLogsView.vue`、`LoginView.vue`、`ForbiddenView.vue`：统计图表按北京时间“今日”聚合、RBAC 角色与用户管理边界、操作审计日志查询及登录重定向。

- [ ] **Step 3: 执行前端类型检查、ESLint 与构建验证**

Run (PowerShell 5.1):
```powershell
Push-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }; $code = $LASTEXITCODE; Pop-Location; exit $code
```
Expected: 退出码 0，diff 仅含注释修改。

- [ ] **Step 4: 提交变更**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views
git commit -m "docs(web): 补齐前端全部业务页面视图中文注释"
```

---

### Final Verification & Sync（整分支终审与文档同步）

- [ ] **Step 1: 全量后端构建与测试验证（765 个后端测试全绿）**

Run (PowerShell 5.1，测试阶段按规则使用 `BypassSandbox: true`):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build
```
Expected: 全量编译 0 错误、无 `CS1570`/`CS1572`/`CS1573` XML 文档警告；765 个后端测试全部通过（0 失败，0 跳过）。

- [ ] **Step 2: 全量前端构建、Lint 与 Vitest 验证（185 个前端测试全绿）**

Run (PowerShell 5.1):
```powershell
Push-Location WcsDemoSolution/src/WcsDemo.Web; npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }; if ($LASTEXITCODE -eq 0) { npm run build }; $code = $LASTEXITCODE; Pop-Location; exit $code
```
Expected: `typecheck`、`lint`、`build` 全绿，31 个测试文件 185 个前端测试全部通过（0 失败，0 跳过）。

- [ ] **Step 3: 零业务逻辑变更终检与注释覆盖统计对比**

Run (PowerShell 5.1):
```powershell
$root = 'WcsDemoSolution/src'; Get-ChildItem -Path $root -Directory | ForEach-Object { $proj = $_.Name; $files = Get-ChildItem -Path $_.FullName -Recurse -File -Include *.cs,*.ts,*.vue | Where-Object { $_.FullName -notmatch '\\(bin|obj|node_modules|Migrations|dist)\\' -and $_.Name -notmatch '\.(spec|test)\.(ts|js)$' }; $totalLines = 0; $xmlComments = 0; $lineComments = 0; foreach ($f in $files) { $lines = Get-Content -LiteralPath $f.FullName; $totalLines += $lines.Count; foreach ($l in $lines) { $t = $l.Trim(); if ($t.StartsWith('///') -or $t.StartsWith('/**') -or $t.StartsWith('* ')) { $xmlComments++ } elseif ($t.StartsWith('//') -or $t.StartsWith('<!--')) { $lineComments++ } } }; [PSCustomObject]@{ Module = $proj; Files = $files.Count; Lines = $totalLines; DocComments = $xmlComments; InlineComments = $lineComments; Ratio = if ($totalLines -gt 0) { [math]::Round(($xmlComments + $lineComments) * 100.0 / $totalLines, 1) } else { 0 } } } | Format-Table -AutoSize
```
核验各模块注释密度明显提升，并复核整分支 `git diff main...HEAD` 确认仅包含规则文件、7 个 `.csproj` 文档输出项、业务源码纯注释及进度文档同步。

- [ ] **Step 4: 合并分支并同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`**

按照 `.agents/rules/phase-workflow.md` 合并至 `main` 后，记录本次全仓高信噪比中文注释补齐、XML 文档输出与 `.agents/rules/code-comments.md` 规范建立的完整结果与前后统计对比。
