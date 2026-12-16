# WCS + WMS 立库项目

> 仓库根：`D:\.net\WCSDemo`；解决方案：`WcsDemoSolution/`

## 项目定位

开源 WCS（仓库控制系统）+ WMS（仓库管理系统）一体立库项目，用于求职演示，兼顾生产级能力。所有设备由软件模拟，不接真实 PLC。

## 已确定的技术栈

- 后端：.NET 10 / ASP.NET Core Web API，模块化单体（WMS / WCS / Devices 模块隔离）
- 前端：Vue 3 + Vite + TypeScript + Element Plus + Pinia + Konva.js（2D 建模画布）
- 数据库：MySQL 8 + EF Core 9（9.0.23）+ Pomelo 9.0.0（因 Pomelo 尚未支持 EF Core 10），复杂查询补 Dapper
- 设备模拟：独立进程 `WcsDemo.DeviceSimulator`，TCP 自定义协议（4 字节长度前缀 + JSON 信封）
- 实时推送：SignalR；认证：ASP.NET Core Identity + JWT；日志：Serilog
- 设备：四向穿梭车（网格四向移动，含电量与充电策略，单层支持多个充电桩）、输送线（仅限第 1 层网格边界出入口特殊格，与提升机解耦）、提升机（默认 2 台）
- 仓库网格（库位/过道/特殊格及四向联通）由前端画布建模并发布版本，模拟器热重载；建模器与监控大屏均支持左键/抓手/`Space` 拖拽平移与锚点缩放
- 多车避碰：WCS 路径预约（BFS + 分段窗口 + 相向禁止 + 超时改道 + 输送线位独占锁）；载货车不得经过有货库位及有货输送线格；不可达时清障移库并恢复原位

## 设计文档（事实来源）

`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

修改任何代码前先读该文档，遵循其中的项目结构与依赖方向（Domain/Contracts 零依赖，依赖只指向内侧）。

## 当前阶段（2026年12月16日）

阶段 1–11（含阶段 10.5、10.6 修复、全系统统一北京时间改造、设备模拟器 Docker 运行态持久化、入库输送线载货穿梭车防撞门禁修复、清障/恢复串行化与缓冲位精确绑定及出库离输送线与冲突即刻空闲让道改造、移库路径库位/缓冲位编码与父任务号真实编码展示修复，以及全仓业务代码高信噪比中文注释补齐与 XML 文档输出配置）已**全部完成并合并至 `main`**，全量 **950 个测试全绿**（后端 Contracts 33 + Domain 172 + Infrastructure 53〔含真实 MySQL 8 集成与回填测试〕+ Wms 122 + Wcs 170 + WebApi 45 + DeviceSimulator 170 = **765 通过**；前端 Vitest 31 文件 = **185 通过**；0 失败，0 跳过；EF Core 无未生成迁移差异）。
- **全仓高信噪比中文注释补齐与 XML 文档输出（2026年12月16日，零数据库迁移、零业务逻辑变更）**：新增 `.agents/rules/code-comments.md` 固化高信噪比中文注释规范；后端 7 个 `.csproj` 开启 `<GenerateDocumentationFile>true</GenerateDocumentationFile>` + `<NoWarn>$(NoWarn);1591</NoWarn>` 供 IDE 与 .NET 10 OpenAPI 自动消费 XML 注释并清零 `DatabaseInitializer.cs` 既有 `CS0419`；系统性覆盖 `WcsDemoSolution/src` 全量 8 个模块（263 文件，静态校验非注释改动 0 行），有效注释由 1,016 行（2.5%）提升至 3,245 行（7.7%）。
- **移库路径库位/缓冲位编码、父任务号及同源 `#数字` 展示修复（2026年12月15日，零数据库迁移）**：① **仓储跨版本批量查询**：`ILayoutRepository` 新增跨布局版本 `ListBufferPositionsByIdsAsync`，`ITransferTaskRepository` 新增 `ListByIdsAsync` 与 `ListByOrderNosAsync`，消除列表接口 N+1 查询；② **后端向后兼容 DTO 与历史库位回溯**：`MoveOrderLineResponse`、`MoveOrderResponse`、`TransferTaskResponse`、`ContainerView`、`InventoryTransactionView` 及实时事件 `RelocationCreatedEvent` 末尾追加可选编码/任务号字段（保留全部原 `Id` 字段），并在 `MoveOrdersController` 与 `InventoryService` 中对布局重建导致 `Locations` 主键失效的历史移库/清障/恢复记录按唯一匹配单号安全回溯 `TransferTask.SourceCode` / `TargetCode`，`TasksController` 补查当前筛选页外缺失的父任务号；③ **前端真实编码与交互**：`MoveOrdersView.vue`、`TasksView.vue`、`TaskDetailDrawer.vue`、`InventoryView.vue` 与 `devices.ts` 告警流全面改用真实库位/缓冲位编码与真实任务号（放宽任务号列宽、支持移库单点击父任务跳转任务中心及任务中心按父任务号搜索/定位）。
- **清障/恢复串行化、缓冲位精确绑定、出库离输送线与冲突即刻空闲让道（2026年12月14日，零数据库迁移）**：① **清障由外到里、恢复由里到外串行派单**：`RelocationService` 事务内有序落库并前置标记 `WaitingForClearance` 消除竞态，`WcsEngine.DispatchQueuedTasksAsync` 对同父任务同类型（`Clearance`/`Restore`）前序子任务强制校验全部 `Completed` 后才放行下一子任务，`LoadBlockedCargoCellsAsync` 豁免未启动 `Queued` 恢复任务目标空库位防止外层预锁拦截里层恢复；② **缓冲位主键精确映射**：`LayoutBufferDraft` 追加可选 `long? Id = null`，`LayoutService` 透传数据库真实 `BufferPosition.Id`，前端 `toLayoutDraftDto` 剥离 `id`、`LiveMonitorView.vue` 按 `buffer.id === container.stagingBufferId` 精确 1:1 渲染，偿还阶段 7 取模映射技术债；③ **出库自动驶离输送线**：新增 `TransferTaskType.LeaveConveyor`（零迁移复用 `varchar(32)`）与 `StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord`，兼容自动确认与手动 `WaitingPickup` 模式，无更优业务/恢复/低电量任务时自动驶离至保证本层全部输送线与充电桩可达的安全待命格，并在被高优先级任务抢占后自动取消陈旧任务；④ **冲突即刻空闲无载货车让道**：新增 `TransferTaskType.Yield`（优先级 `100`）、`SpaceReservationManager.HasWindowReservation` 与 `StandbyAndYieldEvaluator.SelectSafeYieldCoord`，在通道、目标格及提升机出梯格刚进入冲突等待时即刻识别同层空闲无载货无任务穿梭车并让道至不阻断输送线、充电桩及提升机进出路线的同层安全格，等待计时器保持正常推进并在让道异常或非空闲障碍重试达上限后按既有机制失败转人工介入。
- **入库输送线格载货穿梭车防撞门禁（2026年12月11日，零数据库迁移）**：三层纵深防护彻底消除入库托盘与输送线格上载货穿梭车的撞货风险——① 设备模拟器 `SimulationWorld` 登记 `ShuttleSimulator` 并新增无锁序反转的 `FindLoadedShuttleAt(Position)`，`ConveyorSimulator.TryPlan` 入库方向拒绝格上存在载货非轿厢穿梭车的请求（`CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE`，不误伤空载车与出库方向）；② `SpaceReservationManager` 新增 `TryGetCellHolder(GridCoord, out string?)`；③ `WcsEngine` 新增统一判定 `HasLoadedShuttleAtConveyor`（覆盖物理停留含 `Fault`/`Offline`、`Fetch` 完成先于 `StatusReport` 竞态窗口、载货移动会话与 `Cell` 预约），接入 `DispatchQueuedTasksAsync`（选车前与抢占闲时补电/`StopCharging`/`task.Start()` 前保持 `Queued`）和 `ProcessCurrentStageAsync`（`ConveyorTransferStage` 在 `TryAcquireConveyorPort` 之前拦截进入等待，杜绝与出库/离场载货车互锁死锁）。
- **设备模拟器 Docker 运行态持久化（2026年12月10日，零数据库迁移）**：保持 `WcsDemo.DeviceSimulator` 仅依赖 `WcsDemo.Contracts` 的架构隔离，新增 `Persistence` 命名空间（`SimulatorStateSnapshot` Schema v1、`DeviceRuntimeSnapshot`、排除仿真参数的 SHA-256 `LayoutFingerprintCalculator`、`ISimulatorStateStore` / `JsonFileSimulatorStateStore` 原子 `.tmp` 刷盘替换与坏文件降级）；三类设备实现运行态采集与 `DeviceFactory.Create` 两阶段安全恢复（Pass 1 恢复提升机/输送线并锁定布局平面坐标 → Pass 2 恢复穿梭车并重建 `SimulationWorld` 轿厢绑定，`Busy -> Idle` 规范化防重启卡死、保留 `Fault` 与 `ChargingSuppressedAtStation`、越界/冲突/井道格安全降级）；`SimulatorHostedService` 集成启动校验版本+指纹恢复、离散变化当拍即存、纯电量按 `SaveIntervalSeconds`（默认 2s）节流、仅仿真参数热重载保留内存设备状态、布局换版覆写、端口冲突回滚保态与 `StopAsync` 静默终刷（代码与 `appsettings.json` 默认关闭确保测试隔离）；`simulator.Dockerfile` 在 `USER ${APP_UID}` 前创建并赋权 `/app/state`，`docker-compose.yml` 挂载命名卷 `simulator_state:/app/state` 默认开启持久化（`docker compose restart`/`down && up` 保态，`down -v` 随 `mysql_data` 同步重置）。
- **全系统统一中国北京时间（UTC+8）**：新增零依赖 `BeijingTime` 工具（固定 `+08:00` 偏移），全部业务实体（库存流水、容器入库时间、入/出/移库单、搬运任务/步骤/事件、操作日志、布局版本、设备状态快照、用户及自动单号/任务号）均按北京时间记录；`WcsDemoWebApi` 为 REST 与 SignalR 注册 `BeijingDateTimeJsonConverter` / `BeijingDateTimeOffsetJsonConverter` 统一输出 `+08:00` ISO-8601（JWT `exp`/`nbf` 仍按 RFC 7519 保持 UTC 签发）；前端 `formatDateTime` / `formatBeijingDateTimeChinese` / `isBeijingToday` 强制按 UTC+8 格式化，彻底消除 MySQL `datetime(6)` 读取丢时区引发的 8 小时偏差。
阶段 11 交付（穿梭车待机耗电、三类设备统一 5s 周期上报修复、闲时补电与可打断充电三级选车、库存北京时间批次与出库 FIFO，含第 4 个 EF 迁移 `AddStandbyDrainIdleChargingAndContainerBatch`）：
- **待机耗电与 5s 周期上报修复**：`SimulationSetting` / 模拟器 / 前端新增 `StandbyBatteryDrainPerMinute`（默认 `1.0%/min`，仅空闲非充电桩非轿厢内扣减，接入 `SimulationEquals` 热重载）；将周期性 `StatusReport` 计时器统一上提至 `SimulatedDeviceBase.Tick` 覆盖三类设备与全状态并同 tick 去重，前端 `useDeviceStore` 对故障与低电量告警改为状态跃迁触发防刷屏。
- **闲时补电（跨层等出梯安全打断）与充电中可打断三级选车**：`ChargingPolicy` 新增 `ChargeInterruptibleThreshold`（默认 `50%`）、`IdleChargeTriggerThreshold`（默认 `70%`）、`IdleChargeDelayMinutes`（默认 `10 min`，允许 `0`）并强制严格序 `0 <= Critical <= Low < Interruptible < IdleTrigger <= Target <= 100`；`TransferTaskType` 新增 `IdleCharge`、`TransferTaskStatus` 新增 `Cancelled` 与 `TransferTask.Cancel()`；协议与模拟器新增 `MessageType.StopCharging` 控制帧；`TransferTaskOrchestrator` 落地 Tier 0（纯空闲）> Tier 1（闲时补电途中）> Tier 2（充电中 `> ChargeInterruptibleThreshold`）三级选车；`WcsEngine` 追踪 `_shuttleIdleSince` 与安全抢占状态机（已进入提升机跨层提交阶段时严格等待 `ExitHoist` 完成并同步 `_stateStore` 后再取消，且 `ProcessHoistTransferStageAsync` 兼容 `Charging` 态防跨层卡死）。
- **库存批次与出库 FIFO 策略**：`Container` 新增 UTC `InboundAt` 与按北京时间（UTC+8 固定偏移）切日的 `BatchNo`（`yyyyMMdd`，移库/清障/恢复保持不变），迁移附带幂等 MySQL 历史容器回填 SQL；在库容器接口与前端支持 `batchNo` 筛选（兼容 `20261208` / `2026-12-08`）与展示；新增 `IOutboundAllocationStrategy` / `FifoOutboundAllocationStrategy` 按 `InboundAt` 升序实现先进先出出库分配。
阶段 10.6 修复交付（跨层空闲充电桩选择、充满离桩防堵桩连通性评估与改道失败上限生效，零数据库迁移）：
- **跨层空闲可达充电桩选择**：`WcsGridTopology` 新增 `GetAllChargingStations()` 与 `GetCellsOnLayer(int layer)`；`BatteryChargeScheduler` 注入 `RoutePlanner` 与 `HoistScheduler`，在同层无可用充电桩时按「同层优先 → 跨层空闲可达」自动选桩（校验同层到达空闲提升机及目标层从井道等候格可达目标桩，并过滤物理占位阻挡）。
- **充满离桩防堵桩连通性评估**：新增 `ChargingStandbyEvaluator`，对离桩候选待命格校验「从充电桩可达」及「停驻后不阻断本层充电桩与提升机等候格连通性（硬底线 + 三级偏好）」，由 `BatteryChargeScheduler.SelectAvailableStandbyCoord` 接入。
- **改道失败上限生效与自动电池任务防刷保护**：`WcsOptions.FailTaskWhenRerouteLimitExceeded` 与 `WcsDemoWebApi/appsettings.json` 默认改为 `true`；`TaskExecutionContext` 分离 `RerouteFailureCount`（仅计改道失败），精确执行 `rerouteLimit > 0 && RerouteFailureCount >= rerouteLimit` 失败判定（`0 = 不限`）；`EvaluateBatteryPoliciesAsync` 仅查询活跃 `Queued`/`Executing` 任务并新增 `_suppressedAutoBatteryTasks` 防止自动充电/离桩失败后无限重刷且不饿死其他低电量穿梭车。
阶段 10.5 修复交付（提升机跨层独占占用与开始状态选车，零数据库迁移）：
- **开始状态选车与提升机先占后走、出梯释放**：`WcsEngine.DispatchQueuedTasksAsync` 对源输送线被占/繁忙/有货的新入库任务保持 `Queued` 不提前选车；`HoistTransferSubState` 新增首位 `WaitingHoistAcquire`，跨层前先经 `HoistScheduler.SelectBestHoist(..., requireFreeAndIdle: true)` 选定空闲未占用提升机并 `TryAcquireHoistCabin` 独占锁，无空闲梯时穿梭车原地等待不移动，全程持锁直至目标层 `ExitingHoist` 完成后释放；`ReleaseHoistShaft` 增加 `expectedTaskId` 防跨任务误释。
- **路径冲突超时原子切梯**：`SpaceReservationManager` 新增 `TrySwitchHoistCabin` 与 `IsHoistShaftFree`，`HoistScheduler.SelectBestHoist` 新增 `requireConflictFreeApproach`；路径冲突超时无同梯绕行路径时自动探测空闲未占用且无冲突可达的备用提升机，原子占用新梯并释放旧梯。
阶段 10 交付（人工介入恢复、提升机防坠机与三类任务异步节拍、冲突改道根治与建模器导入导出，零数据库迁移）：
- **仓库建模器 JSON 导入导出（10.1）**：新增 `layoutPortability.ts` 与 `useLayoutStore().importDraft()`（支持 `Ctrl+Z` 撤销），无损导出 `wcs-demo-layout` v1 并兼容导入 4 种 JSON 格式（v1 信封 / 草稿或已发布 DTO / `ApiResponse` / 模拟器 `layout.json`）与严格结构校验；权限隔离（导出全角色可用，导入仅 `Admin`）。
- **穿梭车冲突改道与预约泄漏根治（10.2）**：根治 7 处内存预约与计时器缺陷——`RegisterPhysicalCell` 原子清理同车旧物理格防幽灵墙；等待冲突前立即释放未用前瞻 `Window`；`RecordWaitingAsync` 变更冲突键不重置 60s 计时器；两级避障改道（全量占用 → 真实物理占位）+ 原路畅通快检 + 目标格被占保护；`HoistShaft` 申请失败回滚 `HoistTransfer` 与未用窗口；相邻充电桩切换自动释放旧桩锁。
- **提升机防坠机、三类任务异步节拍与同层排除（10.3）**：`ShuttleSimulator` 拒绝普通 `MoveTo`/`Fetch`/`Store` 进出 `HoistAccess`（`HOIST_ACCESS_FORBIDDEN`），`EnterHoist`/`ExitHoist` 升级为外侧非 `HoistAccess` 邻格 1 格进出，`LiftSimulator` 新增 `HasCargo`（`IsLoaded` 仅反映载货）与轿厢内穿梭车作业互锁；WMS / 模拟器 / 前端三端校验与同层寻路全面禁止借道 `HoistAccess`；WCS 新增 `LiftTaskKind`（`EmptyMove` / `CarryShuttle` / 预留 `CarryCargo`）与 `HoistTaskPolicy`，支持 `TaskExecutionContext.InFlightSteps` 同任务并发双设备下发（穿梭车驶向外侧等候格与提升机空箱升降异步并行），并在外侧等候格物理被占或提升机受阻超时后自动切换同梯外侧格或重选空闲提升机。
- **人工介入恢复能力（10.4）**：TCP 协议与模拟器新增 `ResetDevice` / `SetConveyorState`（提升机复位解绑轿厢穿梭车经 `_dirtyStatus + OnTick` 保持一机一端口隔离）；后端新增 `POST /api/v1/devices/{deviceId}/reset`、`PUT /api/v1/devices/{deviceId}/conveyor-state`、`PUT /api/v1/locations/{id}`，统一严格 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`（仅 `Admin` / `Operator`，`Viewer` 返回 403）、带活跃任务/待搬离防护、走 `WcsEngine` 单循环命令队列并写入 `OperationLogs` 审计与 `ManualAdjust` 库存流水；前端设备管理页支持三类设备二次确认「恢复默认」，监控大屏支持编辑选中库位信息/状态与选中输送线站台状态（`v-if="isOperatorOrAbove"`）。
后续方向：按需推送 `main` 触发 GitHub Actions CI 实测 MySQL 8 集成测试与 Docker 镜像构建；或推进演进路线（独立 Worker + Redis Stream、多设备并行调度、Three.js 3D 可视化、真实 PLC 驱动插件）。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文（详细规范见 `.agents/rules/code-comments.md`）
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
