# 项目进度与交接（Progress）

> 更新纪律：每个阶段收尾时更新本文件；新会话按「新会话启动清单」阅读。

## 阶段总览

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1 | 解决方案骨架 + 协议契约 | ✅ 完成（2026年11月23日，main `2ce6046`，已推送） |
| 2 | 设备模拟器基础（三类设备、电量/充电、故障注入、TCP 服务、布局拉取与热重载） | ✅ 完成（2026年11月24日，main `f417bea`） |
| 2.5 | 模拟器与协议扩展（四向网格移动、载货状态、多提升机轿厢/井道、进出提升机、桩位/缓冲位/井道口、分段移动、充满离桩） | ✅ 完成（2026年11月25日，main `92f2a69`，测试 Contracts 29 + DeviceSimulator 78 = 107） |
| 3 | Domain + Infrastructure + 数据库迁移（移库/清障任务模型、载货/暂存、父子任务、网格快照） | ✅ 完成（2026年11月25日，代码交付 main `7472d07`，最终审查修复 `ea3b9db`，测试 238） |
| 3.5 | 基础架构与模拟器缺陷修复（暂存/缓冲位分离、库位预留、建连状态推送与端口隔离、提升机互锁、充电任务/快照补齐、迁移重建） | ✅ 完成（2026年11月26日，测试 285 全绿） |
| 4 | WMS 模块 + REST API + 认证（移库业务、清障编排、可达性分配） | ✅ 完成（2026年11月27日，main `043b9b8`，测试 398 全绿） |
| 5 | WCS 引擎 + 路径预约 + 设备驱动 + SignalR | ✅ 完成（2026年11月30日，main `5768a70`，测试 443 全绿） |
| 6 | 前端脚手架 + 登录 + 仓库建模器画布（网格类型/联通绘制、特殊格、多提升机） | ✅ 完成（2026年11月30日，main `8abf6b3`，前端 65 + 后端 443 = 508 全绿） |
| 7 | 前端业务页面 + 监控大屏 + 设备管理（移库单、清障时间线、载货/轿厢） | ✅ 完成（2026年11月30日，main `a0708cc`，前端 130 + 后端 443 = 573 全绿） |
| 8 | 测试补齐 + Docker Compose + CI + README | ✅ 完成（2026年12月01日，main `c9d3e51`，离线 590 全绿 + 4 MySQL 集成测试 = 594） |
| 9 | 实测反馈修复与建模交互增强（第 1 层边界输送线出入口与提升机解耦、自动/手动搬离确认、醒目出库接货引导、单层多充电桩、画布拖拽平移） | ✅ 完成（2026年12月02日，main `df74ae0`，离线 712 全绿 + 4 MySQL 集成测试 = 716） |
| 10 | 人工介入恢复、提升机防坠机与三类任务异步节拍、冲突改道根治与建模器 JSON 导入导出（零数据库迁移） | ✅ 完成（2026年12月02日，main `3cc521f`，离线 783 全绿 + 4 MySQL 集成测试 = 787） |
| 10.5 | 提升机跨层独占占用（先占后走、出梯释放）、开始状态选车与路径冲突超时原子切梯（零数据库迁移） | ✅ 完成（2026年12月03日，main `6941731`，离线 791 全绿 + 4 MySQL 集成测试 = 795） |
| 10.6 | 跨层空闲充电桩选择、充满离桩防堵桩连通性评估与改道失败上限生效（零数据库迁移） | ✅ 完成（2026年12月07日，main `eb7634e`，离线 805 全绿 + 5 MySQL 集成测试 = 810） |
| 11 | 穿梭车待机耗电、统一 5s 周期上报修复、闲时补电与可打断充电三级选车、库存批次与出库 FIFO（第 4 个 EF 迁移） | ✅ 完成（2026年12月08日，main `5ed8196`，全量 **869 用例全绿**〔后端 689 + 前端 180〕） |

## 当前状态（2026年12月16日）

- 分支：`main`（全仓高信噪比中文注释补齐、规范建立与后端 XML 文档输出已合并，`85a9d52`）
- **全仓高信噪比中文注释补齐与 XML 文档输出已完成**（2026年12月16日，零数据库迁移、零业务逻辑变更，全量 **950 个用例全绿**〔后端 765 + 前端 185〕，后端编译 0 错误 0 警告，前端 `typecheck`/`lint`/`build` 全绿）：
  - **规范与工程底座**：新增 `.agents/rules/code-comments.md` 固化高信噪比中文注释规范（公开契约/类/接口/核心枚举补齐中文 XML 或 JSDoc，复杂算法/状态机/锁序/竞态/边界条件补齐“为什么”行内注释，严禁复述代码废话与虚构）；在 `WcsDemoSolution/src` 下全部 7 个后端 `.csproj` 开启 `<GenerateDocumentationFile>true</GenerateDocumentationFile>` 与 `<NoWarn>$(NoWarn);1591</NoWarn>`，使 IDE 智能提示与 .NET 10 `Microsoft.AspNetCore.OpenApi` 自动消费 XML 注释，并顺带修复 `DatabaseInitializer.cs` 既有的 `CS0419` 文档引用二义性警告。
  - **全仓 8 模块系统性补齐**：按依赖由内向外分 11 个 Task 覆盖 `WcsDemoSolution/src` 下全部 8 个模块（263 个源文件，静态扫描确认 `src` 下非注释改动为 **0 行**，不含测试与 EF Core 迁移）：全仓有效注释行数由 **1,016 行（2.5%）** 提升至 **3,245 行（7.7%）**（文档注释 `772 → 2,715` 行、行内“为什么”注释 `244 → 530` 行），其中 `WcsDemo.Contracts` `16.2% → 28.7%`、`WcsDemo.Domain` `6.2% → 15.6%`、`WcsDemo.Infrastructure` `1.2% → 17.0%`、`WcsDemo.DeviceSimulator` `4.6% → 10.2%`、`WcsDemo.Wms` `2.2% → 5.6%`、`WcsDemo.Wcs` `3.1% → 7.1%`（含 `WcsEngine.cs` 81 个方法与核心防撞/跨层/改道/让道分支全覆盖）、`WcsDemoWebApi` `4.6% → 9.7%`、`WcsDemo.Web` `0.6% → 4.7%`。
- **移库路径库位/缓冲位编码、关联父任务号及同源 `#数字` 展示修复已完成**（2026年12月15日，零数据库迁移，后端 **765 通过**〔新增 2 个仓储批量查询单测 + 3 个 WMS 库存/清障事件单测 + 1 个 WebApi 集成与布局重建回溯用例〕+ 前端 **185 通过**〔新增 3 个移库单/任务中心/库存回退 Vitest 用例并扩展实时告警断言〕= **950 全绿**；EF Core 无待生成迁移差异）：
  - **仓储批量查询**：`ILayoutRepository` 新增跨布局版本 `ListBufferPositionsByIdsAsync`（永久覆盖历史布局缓冲位）；`ITransferTaskRepository` 新增 `ListByIdsAsync` 与 `ListByOrderNosAsync`，杜绝 N+1 查询。
  - **后端向后兼容编码与任务号解析**：在 `MoveOrderLineResponse`（`SourceLocationCode`/`SourceBufferCode`/`TargetLocationCode`/`TargetBufferCode`）、`MoveOrderResponse`（`ParentTaskNo`）、`TransferTaskResponse`（`ParentTaskNo`）、`ContainerView`（`StagingBufferCode`/`OriginalLocationCode`/`StagedByTaskNo`）、`InventoryTransactionView`（`FromBufferCode`/`ToBufferCode`）与 `RelocationCreatedEvent`（`ParentTaskNo`）末尾追加可选 `= null` 字段；`MoveOrdersController` 与 `InventoryService` 对布局重发重建 `Locations` 后的历史移库/清障/恢复记录按唯一匹配单号安全回溯 `TransferTask` 编码；`TasksController` 复用当前结果集并批量补查筛选页外缺失父任务号；`RelocationService` 零额外查询透传 `parentTask.TaskNo`。
  - **前端真实编码展示与交互增强**：同步扩展 `wms.ts`/`wcs.ts`/`realtime.ts` 类型；`MoveOrdersView.vue`、`TasksView.vue`、`TaskDetailDrawer.vue`、`InventoryView.vue` 与 `stores/devices.ts` 告警流优先展示真实编码与父任务号（保留缺失字段兜底），放宽父任务号列宽，支持移库单点击父任务跳转任务中心与任务中心按 `parentTaskNo` 搜索/定位。
- **清障/恢复串行化、缓冲位精确绑定、出库自动驶离输送线与冲突即刻空闲让道改造已完成**（2026年12月14日，零数据库迁移，后端 **759 通过**〔新增 3 个 WMS 单测 + 10 个 `StandbyAndYieldEvaluator` 单测 + 1 个 `SpaceReservationManager` 单测 + 3 个编排器单测 + 16 个 `WcsEngine` 单测 + 3 个真实 TCP E2E 用例〕+ 前端 **182 通过**〔新增 2 个缓冲位 ID 精确绑定与标签单测〕= **941 全绿**）：
  - **缓冲位精确绑定**：`LayoutBufferDraft` 追加可选 `long? Id = null`，`LayoutService.PublishAsync` / `BuildPublishedView` 填充真实 `BufferPosition.Id`，前端 `toLayoutDraftDto` 剥离 `id`、`LiveMonitorView.vue` 按 `buffer.id === container.stagingBufferId` 精确 1:1 映射暂存徽标，彻底修复多缓冲位依次恢复时的徽标串扰并偿还阶段 7 技术债。
  - **清障/恢复串行派单**：`InboundService` / `OutboundService` / `RelocationService` 前置标记 `WaitingForClearance` 且事务内逐条保存保证子任务 `Id` 严格递增；`WcsEngine.DispatchQueuedTasksAsync` 强制同父任务同类型（`Clearance`/`Restore`）前序全部 `Completed` 后才出发下一车；`LoadBlockedCargoCellsAsync` 豁免未执行 `Queued` 恢复任务目标空库位防止外层预锁误拦里层恢复。
  - **出库自动驶离输送线**：新增 `TransferTaskType.LeaveConveyor` 与 `StandbyAndYieldEvaluator.SelectSafeConveyorStandbyCoord`；在自动确认与手动 `WaitingPickup` 两种模式下优先让位排队业务/恢复/低电量任务，否则自动驶离至保证本层全部输送线与充电桩可达的安全待命格；被高优先级任务抢占离格后自动取消陈旧 `LeaveConveyor`（`ALREADY_LEFT_CONVEYOR`）。
  - **冲突即刻空闲车让道**：新增 `TransferTaskType.Yield`（优先级 `100`）、`SpaceReservationManager.HasWindowReservation` 与 `StandbyAndYieldEvaluator.SelectSafeYieldCoord`；通道、目标格及提升机出梯格刚进入冲突等待时即刻探测同层空闲无载货无任务穿梭车，生成让道任务驶离至不阻断输送线、充电桩与提升机进出路线的同层安全格；冲突等待计时保持正常推进（不重置 `ResourceWaitSince`），目标格保护放行空闲车与让道失败车，异常或非空闲障碍仍按原改道超限失败转人工介入。
- **入库输送线格载货穿梭车防撞门禁修复已完成**（2026年12月11日，零数据库迁移，后端 **723 通过**〔新增 4 个模拟器防撞互锁单测 + 1 个预约持有者单测 + 5 个 WCS 双门禁单测 + 2 个真实 TCP E2E 用例〕+ 前端 **180 通过** = **903 全绿**）：`SimulationWorld` 登记穿梭车并提供锁安全的 `FindLoadedShuttleAt`，`ConveyorSimulator.TryPlan` 入库方向拦截载货非轿厢穿梭车（`CONVEYOR_BLOCKED_BY_LOADED_SHUTTLE`，放行空载车与出库）；`SpaceReservationManager` 新增 `TryGetCellHolder`；`WcsEngine` 新增 `HasLoadedShuttleAtConveyor` 并在 `DispatchQueuedTasksAsync`（选车前 + 抢占充电/`Start` 前保持 `Queued`）与 `ProcessCurrentStageAsync`（`TryAcquireConveyorPort` 之前拦截等待防死锁）落实双门禁，确保载货穿梭车离开输送线格后自动恢复入库派单。
- **设备模拟器 Docker 运行态持久化改造已完成**（2026年12月10日，零数据库迁移，后端 **711 通过**〔新增 15 个模拟器持久化/恢复/重启 E2E 用例 + 1 个 Docker 部署契约用例〕+ 前端 **180 通过** = **891 全绿**）：新增 `WcsDemo.DeviceSimulator.Persistence`（Schema v1 快照 DTO、排除仿真参数的 SHA-256 布局结构指纹 `LayoutFingerprintCalculator`、原子 `.tmp` + `Flush(flushToDisk: true)` + `File.Move` 的 `JsonFileSimulatorStateStore` 与空实现 `NullSimulatorStateStore`）；三类设备实现运行态采集与 `DeviceFactory.Create` 两阶段安全恢复（先提升机/输送线锁定平面坐标，后穿梭车重建 `SimulationWorld` 轿厢绑定，`Busy -> Idle` 规范化、`Fault` 与 `ChargingSuppressedAtStation` 保留、缺省字段/越界/井道格/冲突轿厢安全降级）；`SimulatorHostedService` 落地启动校验恢复、离散变化即存、纯电量 2s 节流、仅仿真参数热重载保留设备位置、布局换版重置覆写、端口冲突回滚保态及 `StopAsync` 停机终刷；`simulator.Dockerfile` 与 `docker-compose.yml` 预先为 `${APP_UID}` 建权 `/app/state` 并挂载 `simulator_state` 命名卷默认开启持久化（`docker compose down -v` 同步清卷重置）。
- **全系统统一中国北京时间（UTC+8）改造已完成**（2026年12月08日，零数据库迁移，后端 **695 通过** + 前端 **180 通过** = **875 全绿**）：新增 `WcsDemo.Domain.Common.BeijingTime`（固定 `+08:00` 偏移，墙钟 `DateTimeKind.Unspecified`），统一替换 Domain / Infrastructure / WMS / WCS / WebApi / Contracts 全部业务落库、单号/任务号与 SignalR 时间戳（WCS 内部计时器与 JWT `exp`/`nbf` 保持原单调/RFC 语义）；WebApi 控制器与 SignalR 注册 `BeijingDateTimeJsonConverter` / `BeijingDateTimeOffsetJsonConverter` 统一输出 `+08:00`；前端 `formatDateTime` / `formatBeijingDateTimeChinese` / `isBeijingToday` / `toBeijingIsoString` 强制按北京时间展示与判定今日，根治 MySQL `datetime(6)` 无时区读取与浏览器本地时区导致的 8 小时偏差。
- **阶段 11 已完成**（2026年12月08日，后端 `dotnet build` 0 警告 0 错误，后端 Contracts 33 + Domain 169 + Infrastructure 51〔含真实 MySQL 8 集成与回填测试〕+ Wms 116 + Wcs 129〔含真实 TCP E2E〕+ WebApi 40 + DeviceSimulator 151 = **689 通过**；EF Core `has-pending-model-changes --no-build` 通过；前端 `typecheck`/`lint`/`build` 0 错误、Vitest 31 文件 = **180 通过**；总计 **869 个用例全绿**，0 失败，0 跳过），交付要点：
  - **待机耗电与三类设备 5s 周期上报修复**：`SimulationSetting` / `SimulationParameters` / `layout.json` / WebApi / 前端新增 `StandbyBatteryDrainPerMinute`（默认 `1.0%/min`，仅空闲非充电桩非轿厢内扣减，`SimulationEquals` 纳入热重载比较）；将周期性 `StatusReport` 计时器统一上提至 `SimulatedDeviceBase.Tick` 覆盖穿梭车/输送线/提升机全状态并与同 tick 事件推送去重；`useDeviceStore` 改为状态跃迁触发故障与低电量告警防止 5s 周期刷屏。
  - **闲时补电（跨层等出梯）与充电中可打断三级选车**：`ChargingPolicy` 新增 `ChargeInterruptibleThreshold`（`50%`）、`IdleChargeTriggerThreshold`（`70%`）、`IdleChargeDelayMinutes`（`10 min`，允许 `0`）并强制 `0 <= Critical <= Low < Interruptible < IdleTrigger <= Target <= 100`；`TransferTaskType.IdleCharge` 与 `TransferTaskStatus.Cancelled` / `TransferTask.Cancel()` 复用既有 `varchar(32)` 列；协议与模拟器新增 `MessageType.StopCharging` 控制帧及离桩前续充抑制；`BatteryChargeScheduler` 两轮评估确保低电量与离桩优先于闲时补电（优先级 `10`）；`TransferTaskOrchestrator` 落地 Tier 0（纯空闲）> Tier 1（闲时补电途中，含单提升机 `InHoist` 延后评分）> Tier 2（充电中 `> ChargeInterruptibleThreshold`）三级选车；`WcsEngine` 维护 `_shuttleIdleSince`、安全抢占状态机（跨层已进入提升机提交阶段必须等待 `ExitHoist` 完成并待 `_stateStore` 刷新非忙离梯后再取消，避免 `TaskCompleted` 先于 `StatusReport` 抵达的并发锁竞争；立即取消延迟至 `BuildStagesForNewTask` 成功后；校验 `SendStopChargingAsync` 返回值；`ProcessHoistTransferStageAsync` 兼容 `Charging` 态防跨层接单卡死）。
  - **库存北京时间批次与出库 FIFO 策略**：`Container` 新增 UTC `InboundAt` 与按北京时间（固定 `+08:00` 偏移）切日的 `BatchNo`（`yyyyMMdd`，移库/清障/恢复保留原值）；单次原子迁移 `20261208034111_AddStandbyDrainIdleChargingAndContainerBatch` 合并全部 6 列与 2 索引并附带幂等 MySQL 历史容器回填 SQL；`InventoryService` / `InventoryController` / `InventoryView.vue` / `LiveMonitorView.vue` 支持批次展示与筛选（兼容 `20261208` / `2026-12-08`）；新增 `IOutboundAllocationStrategy` / `FifoOutboundAllocationStrategy` 按 `InboundAt` 升序优先出库早入库库位。
- **阶段 10.6 修复已完成**（2026年12月07日，后端 `dotnet build` 0 警告 0 错误，后端 Contracts 32 + Domain 156 + Infrastructure 50〔含 45 离线 + 5 真实 MySQL 集成测试〕+ Wms 109 + Wcs 112 + WebApi 38 + DeviceSimulator 136 = **633 通过**；前端 `npm run typecheck` 0 错误、Vitest 31 文件 = **177 通过**；总计 **805 离线全绿 / 810 全量通过**，0 失败，0 跳过，零数据库迁移），交付要点：
  - **跨层空闲可达充电桩选择**：`WcsGridTopology` 新增 `GetAllChargingStations()` 与 `GetCellsOnLayer(int layer)`；`BatteryChargeScheduler` 注入 `RoutePlanner` 与 `HoistScheduler`，在同层无可用充电桩时按「同层优先 → 跨层空闲可达」自动选桩，校验同层到达空闲提升机且目标层从井道等候格可达目标桩，并过滤物理占位阻挡。
  - **充满离桩防堵桩连通性评估**：新增独立无状态评估器 `ChargingStandbyEvaluator`，对离桩候选待命格校验「从充电桩可达」及「停驻后不阻断本层充电桩与提升机等候格/其余待命格连通（硬底线 + 三级偏好）」，由 `BatteryChargeScheduler.SelectAvailableStandbyCoord` 接入。
  - **改道失败上限生效与自动电池任务防刷保护**：`WcsOptions.FailTaskWhenRerouteLimitExceeded` 与 `WcsDemoWebApi/appsettings.json` 默认开启（`true`）；`TaskExecutionContext` 新增 `RerouteFailureCount`（仅计失败改道，不计成功改道），精确执行 `rerouteLimit > 0 && RerouteFailureCount >= rerouteLimit` 失败判定（`0` 表示不限）；`EvaluateBatteryPoliciesAsync` 仅查询活跃 `Queued`/`Executing` 任务并引入 `_suppressedAutoBatteryTasks` 防止失败后无限重刷且不抢占其他低电量车可用桩位，复位设备后解除抑制。
- **阶段 10.5 修复已完成**（2026年12月03日，后端离线 **614 通过** + 4 MySQL 集成测试 + 前端 **177 通过**，总计 **791 离线全绿 / 795 全量**，0 失败，零数据库迁移），交付要点：
  - **开始状态选车**：`WcsEngine.DispatchQueuedTasksAsync` 对源输送线被占/繁忙/有货/同 tick 已申领的新入库任务保持 `Queued` 状态，不提前选车；仅在任务真正可开始时选车并 `Start()`。
  - **提升机先占后走、出梯释放**：`HoistTransferSubState` 扩展为 6 态（新增首位 `WaitingHoistAcquire`）；进入跨层阶段先经 `HoistScheduler.SelectBestHoist(..., requireFreeAndIdle: true)` 选定空闲未占用提升机并 `TryAcquireHoistCabin` 独占锁，再进入 `ApproachingAndCallingLift` 异步移动穿梭车与空箱呼梯（无空闲梯时穿梭车原地等待不移动）；修复 `HandleStatusReportedAsync` 接近阶段持锁保护、`TryAcquireHoistShaft` 持锁者自身空箱呼梯校验与 `ReleaseHoistShaft(..., expectedTaskId)` 任务归属校验，全程持锁直至 `ExitingHoist` 完成后释放。
  - **路径冲突超时原子切梯**：`SpaceReservationManager` 新增原子 `TrySwitchHoistCabin` 与 `IsHoistShaftFree`；`HoistScheduler.SelectBestHoist` 新增 `requireConflictFreeApproach` 与 `extraDynamicAvoid`；`WcsEngine` 在等候格被占或中间过道路径冲突超时且无同梯绕行路径时，探测空闲未占用且无冲突可达的备用提升机并原子占用新梯、释放旧梯。
- **阶段 10 已完成**（2026年12月02日，后端 `dotnet build` 0 警告 0 错误、606 通过 + 4 个真实 MySQL 集成测试离线跳过 + 0 失败；前端 `typecheck`/`lint`/`build` 0 错误、31 文件 177 个 Vitest 用例全绿；离线 **783 个用例全绿**，含 CI MySQL 共 **787 个用例**），交付要点：
  - **仓库建模器 JSON 导入导出（阶段 10.1）**：新增 `layoutPortability.ts`（`wcs-demo-layout` v1 无损导出与 4 种格式兼容解析、严格维度/坐标/联通性校验、`Map` 防原型链穿透）与 `useLayoutStore().importDraft()`（支持 `Ctrl+Z` 撤销）；`ModelerToolbar.vue` / `LayoutModelerView.vue` 新增导出（全角色）与导入（仅 `Admin`，5 MB 上限，支持重复选同名文件）。
  - **穿梭车冲突改道与空间预约根治（阶段 10.2）**：`SpaceReservationManager` 新增 `RegisterPhysicalCell` 自动清理同车旧物理格、`GetPhysicalCellsByOthers`、`ReleaseChargingStationsExcept`、`ReleaseHoistAll`、`AdvanceMoveWindow(..., clearDirection)`；`RoutePlanner` 新增 `avoidGoalIfDynamicBlocked`；`WcsEngine` 根治 7 处预约与计时器缺陷（等待立即释放未用窗口、`RecordWaitingAsync` 换键不重置 60s 计时器、原路快检 + 目标格物理被占保护 + Tier 1/Tier 2 两级避障改道、`NeedAcquire` 井道争用回滚与延迟 `ClearWaiting`、相邻充电桩切桩释放）。
  - **提升机防坠机、三类任务异步节拍与同层排除（阶段 10.3）**：`ShuttleSimulator` 拒绝普通 `MoveTo`/`Fetch`/`Store` 进出 `HoistAccess`（`HOIST_ACCESS_FORBIDDEN`），`EnterHoist`/`ExitHoist` 升级为外侧非 `HoistAccess` 邻格 1 格进出，`LiftSimulator` 新增 `HasCargo`（`IsLoaded = HasCargo`）与 `SHUTTLE_BUSY_IN_HOIST` 互锁；WMS / 模拟器 / Web 三端采用 `(coord, canExitHorizontally)` 跨层可达性 BFS 排除同层借道 `HoistAccess` 并校验每个井道口至少联通 1 个外侧格；WCS 新增 `LiftTaskKind`（`EmptyMove` / `CarryShuttle` / 预留 `CarryCargo`）、`HoistTaskPolicy`、`TaskExecutionContext.InFlightSteps` 多在途并发模型与 5 态 `HoistTransferStage`（穿梭车趋近外侧格与提升机 `EmptyMove` 空箱呼梯真正并行，支持外侧格被占切换同梯外侧格/重选备用提升机、出梯备选格目标可达性校验及双等待不乒乓刷库）。
  - **人工介入恢复闭环（阶段 10.4）**：`Contracts` 与 `DeviceSimulator` 新增 `ResetDevice` / `SetConveyorState`（`LiftSimulator.ResetToDefault()` 经 `SimulationWorld.UnbindByHoist` + `ShuttleSimulator.ForceDetachFromHoist` + `_dirtyStatus/OnTick` 保持一机一端口隔离）；`Domain`/`WMS` 新增 `Location.SetStatusManually`、`Container.UpdateInfoManually`/`ClearFromLocationManually`、`InventoryTransactionType.ManualAdjust` 与 `LocationService.UpdateManuallyAsync`（活跃任务与暂存容器防护）；`WCS` 在 `WcsEngine` 单循环新增 `_resetDeviceQueue` 与 `_conveyorStateQueue`（提升机复位解绑已连接穿梭车置 `HasReported = false` 防止异步 TCP 竞态）；`WebApi` 新增 3 个 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]` 接口并落 `OperationLogs` 审计；前端 `DevicesView.vue` 与 `LiveMonitorView.vue` 落地三类设备二次确认「恢复默认」与选中库位/输送线站台编辑弹窗（`v-if="isOperatorOrAbove"`、数量 `:precision="0"`）。
  - **测试统计**：后端 Contracts 32 + Domain 156 + Infrastructure 45（+4 MySQL 集成）+ Wms 109 + Wcs 90（含真实 TCP E2E）+ WebApi 38 + DeviceSimulator 136 = **606 通过 / 610 总计**；前端 Vitest 31 文件 = **177 通过**；总计 **783 离线全绿 / 787 全量用例**，0 失败。
- **下一步**：可推送 `main` 触发 GitHub Actions CI 实测 MySQL 8 集成测试与 Docker 镜像构建，或按演进方向继续扩展。
- 阶段 2 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-24-wcs-wms-phase-2-device-simulator.md`
- 阶段 2.5 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-25-wcs-wms-phase-2-5-simulator-extension.md`（已完成）
- 阶段 3 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-25-wcs-wms-phase-3-domain-infrastructure.md`（已完成）
- 阶段 4 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-27-wcs-wms-phase-4-wms-webapi-auth.md`（已完成）
- 阶段 5 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-5-wcs-engine-devices-signalr.md`（已完成）
- 阶段 6 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-6-frontend-scaffold-auth-modeler.md`（已完成）
- 阶段 7 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-7-frontend-business-monitor-devices.md`（已完成）
- 阶段 8 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-01-wcs-wms-phase-8-testing-docker-ci-readme.md`（已完成）
- 阶段 9 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-01-wcs-wms-phase-9-conveyor-ports-multi-charger-canvas-pan.md`（已完成）
- 阶段 10 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-02-wcs-wms-phase-10-recovery-hoist-reroute-portability.md`（已完成）
- 阶段 10.5 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-03-hoist-exclusive-occupancy-and-dispatch-fix.md`（已完成）
- 阶段 10.6 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-07-charging-standby-and-reroute-limit-fix.md`（已完成）
- 阶段 11 计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-08-shuttle-battery-status-and-inventory-fifo.md`（已完成）
- 设备模拟器状态持久化计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-10-simulator-state-persistence.md`（已完成）
- 入库输送线载货穿梭车防撞门禁计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-11-inbound-conveyor-loaded-shuttle-guard.md`（已完成）
- 清障恢复串行化、缓冲位精确绑定、出库驶离输送线与冲突即刻空闲让道计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-14-clearance-ordering-buffer-binding-leave-conveyor-yield.md`（已完成）
- 移库路径编码、关联父任务号及同源 `#数字` 展示修复计划：`WcsDemoSolution/docs/superpowers/plans/2026-12-15-move-order-location-buffer-and-parent-task-code-display.md`（已完成）
- 全仓高信噪比中文注释补齐设计规范与实施计划：`WcsDemoSolution/docs/superpowers/specs/2026-12-16-code-comments-design.md`、`WcsDemoSolution/docs/superpowers/plans/2026-12-16-codebase-chinese-comments.md`（已完成）

## 待办 / 已延后的技术债（演进备忘）

- **阶段 2.5 遗留**：
  - 无提升机布局跳过可达性校验（零提升机配置未定义）
- **阶段 3 / 3.5 延后**：
  - EF Core 9.0.23 + Pomelo 9.0.0；Pomelo 支持 EF Core 10 后再升级（升级时同步重建迁移）
  - 未单列 `Hoists` 表（提升机由 `DeviceInstances` Kind=Lift + `GridCells` HoistAccess 表达，见阶段 3 裁决 2）；设计文档 4.x 的 Hoists 表描述以阶段 3 裁决 2 为准
- **阶段 5 评估与延后**：
  - 行版本/乐观锁：单体单调度循环下暂无需 `RowVersion` 列（留待独立 Worker 多实例演进时补充）
  - `ContainerStatus.InTransit`：保持以 `LocationStatus.Reserved` 阻止出库/移库/清障期间重复分配，留作未来在途精细态扩展
  - 同层多行订单共享前置阻挡时主任务间显式等待链、跨段联合缓冲位回溯留作后续增强
- **阶段 7 延后（已偿还）**：
  - ~~`LiveMonitorView` 同层多缓冲位展示当前按缓冲位排序取模分配（因 `LayoutBufferDto` 未携带后端数值主键 ID）~~ — 已于 2026年12月14日由 `LayoutBufferDraft.Id` + `LiveMonitorView.vue` 按 ID 精确映射偿还
- **阶段 8 实测与可选微调**：
  - 本机未安装 Docker CLI，4 个 `MySqlIntegrationTests` 与三服务 Docker 镜像构建由 GitHub Actions CI（`.github/workflows/ci.yml`）在推送后自动实测验证
  - 其余低优先级微调项（`Program.cs` 迁移传入 `ApplicationStopping`、`MySqlIntegrationTests` 细化 `MySqlErrorCode` 断言、CI MySQL 过滤步断言非零通过）记录为可选演进项
- **已偿还**：阶段 1–8 全部原定待办（迁移脚本 Up/Down 校验、`TaskRepositoryTests` 父任务、启动自动迁移、真实 MySQL 事务/约束集成测试、WCS 重发重启快照保护与断线重连 E2E、模拟器相对路径回退与 `FileLayoutSource` 反序列化单测、前端 ECharts 按需引入与 `manualChunks` 拆包、Docker Compose + Nginx 反代 + 环境变量覆盖与 CI/README）均已偿还。

阶段 1 技术债 1–5 与 6 的文档漂移已偿还（6 的阶段 1 计划 `Encode` 示例未改）。

## 关键裁决记录（阶段 1）

- 任务 3：计划测试断言 `Payload.GetProperty("column")` 改为 `Payload.GetProperty("args").GetProperty("column")`（DTO 嵌套结构所致）
- 任务 4：按设计文档「单帧上限 1 MB」约束，为 `Encode` 补发送侧长度校验
- 最终审查：入站信封校验不阻塞合并，延后到阶段 2 首个任务

## 关键裁决记录（阶段 2）

1. **布局来源**：阶段 2 用本地 JSON 文件（`ILayoutSource` 抽象 + `FileLayoutSource`，每 5 秒轮询，比较 `version` 字段判断变化）。阶段 4 接入 API 时新增 `ApiLayoutSource`，其余代码不变。
2. **仿真参数与布局同源**：耗时、耗电、充电、故障注入等参数写在布局 JSON 的 `simulation` 节，与设备清单共用 `version` 热重载；阶段 4 改由前端设备管理页编辑、API 返回。进程级参数（监听地址、tick 间隔、心跳/轮询间隔）仍留在 appsettings。
3. **参数粒度**：阶段 2 为全局参数；每设备覆写（如单台车速度不同）留到后续需要时扩展 `DeviceSpec`，不提前实现。
4. **任务关联键**：TaskAccepted/TaskCompleted/TaskFailed 的 `StepId` = 请求信封的 `CorrelationId`，为空时回退 `MessageId`（为解决阶段 1 技术债 7：阶段 5 驱动必须使用 `CorrelationId`）。
5. **心跳信封**：模拟器发出的心跳 `deviceId` 固定为 `"SIMULATOR"`，WCS 侧按连接而非 DeviceId 校验心跳。
6. **热重载语义**：应用新布局时重建全部设备实例（电量回到布局初始值），仅在无运行中任务时执行；端口集合变化时重启监听器；故障注入计数随新布局重置。
7. ~~**穿梭车层间移动**按 `TravelSecondsPerCell` 计（列差 + 层差）；电量在任务完成时一次性扣减。~~ **已被 2026年11月25日设计修订取代**：车只在网格内四向移动，跨层必须乘提升机。
8. ~~**充电结束**：达到 `TargetChargeLevel` 后停止充电、`State` 回 `Idle`、`ChargingState` 置 `FullyCharged`，位置保持在桩位。~~ **已被 2026年11月25日设计修订取代**：充满后由 WCS 下发离桩移动至缓冲位/待命格。
9. **消息广播**：状态上报与任务结果只发给设备所在**端口**的所有已连接会话；心跳广播给全部会话。
10. **端口规划**：按类型分段（穿梭车 5101+、输送线 5201+、提升机 5301+），每台设备独立端口，布局校验要求端口唯一。WCS 驱动（阶段 5）按**端口**建立连接，消息按 `Envelope.DeviceId` 路由到设备，因此一台车一个连接，与真实设备一机一端口一致。

## 关键裁决记录（2026年11月25日设计修订）

1. **四向穿梭车网格模型**：每层为 `Rows × Columns` 网格；车四向移动；跨层必须乘提升机（推翻原「固定层」与「每排巷道 + 端头走廊」方案）。
2. **网格可绘制性**：每格的 `CellType`（库位/过道/桩位/缓冲位/井道口）与四向 `Connectivity` 均由前端逐格绘制；默认库位左右通、过道四向通；联通必须双向对称；只有库位格生成库存库位。
3. **载货约束**：载货车不得经过有货库位/有货缓冲位；空车不受限；`IsLoaded` 随 `Fetch`/`Store` 切换。
4. **路径与预约**：BFS 寻路；按格分段下发；窗口 = 当前格 + 前方 2 格；禁止相向；优先无冲突路径；等待 60 秒后改道一次，无路告警（任务挂起，失败阈值可配）。
5. **提升机**：默认 2 台，位置由布局配置，服务所有层；车请求换层时原子预留「轿厢 + 目标层井道口」；升降期间锁全井道。
6. **清障与恢复**：入库/出库/移库前做载货可达性 BFS；不可达则把阻挡货移入同层缓冲位（按入口→目标方向），父任务完成后按 LIFO 恢复；缓冲位不足或仍不可达则失败告警；不再使用固定清障链深。
7. **移库业务**：新增同层/跨层移库与内转；业务移库与清障移库统一为移库任务对象，清障任务关联父任务。
8. **充满离桩**：模拟器只上报 `FullyCharged`，由 WCS 下发离桩移动（修订阶段 2 裁决 8）。

## 关键裁决记录（阶段 2.5）

- **R1 任务顺序修正**：`SimulationWorld` 提前到穿梭车任务创建，先有共享世界再有车，避免车依赖尚未构造的世界对象。
- **R3 井道口与提升机校验**：井道口格与提升机必须双向一一对应（每台提升机每层都有井道口格，每个井道口格都归属某台提升机）；示例布局 R3-C4 由井道口改为 `Aisle`。
- **R5 故障注入不翻转终态**：故障任务只上报失败，不翻转载货/轿厢状态；`OnCommandFinished(events, succeeded)` 显式区分成功与失败，提升机故障时不把轿厢内穿梭车同步到目标层。
- **R6 受理时原子预留轿厢**：穿梭车受理 `EnterHoist` 时即预留轿厢（`TryReserve`），失败立即释放；绑定成功后转为已载，避免多车争抢同一轿厢。
- **R7 故障任务不结算目标位置**：任务失败时设备位置保持在失败前，不推进到目标格（车与提升机同理），避免与轿厢/绑定关系位置矛盾。
- **计划原文修正**：
  - 兼容模式（无 `grid` 的旧布局）需要钳制边界联通，去掉指向网格外的方向。
  - `GridConnection` 方向掩码映射改为显式逐位转换；计划代码中的 `HasFlag(GridDirection)` 不合法（`GridDirection` 是单值枚举，不是位标志）。

## 关键裁决记录（阶段 3）

1. **EF Core 版本回退**：采用 EF Core 9.0.23 + Pomelo 9.0.0（Pomelo 尚不支持 EF Core 10），在 net10.0 上运行。
2. **Hoists 表合并**：不单列 `Hoists` 表；提升机由 `DeviceInstances`（Kind=Lift）+ `GridCells`（HoistAccess）表达。
3. **枚举字符串存储**：枚举统一存为字符串、长度 `varchar(32)`（计划正文 Task 8/9 代码块曾写 16，执行时按 Global Constraints 统一为 32）。
4. **`GridDirection` 例外**：`[Flags]` 位掩码以 `int` 存储，不转字符串。
5. **`DeviceKind` 与 `DeviceType` 分离**：`WcsDemo.Domain.Layout.DeviceKind` 与 TCP 契约的 `DeviceType` 是两套类型；R-D1：`DeviceKind` 在 Task 5 提前创建。
6. **跨聚合松散引用**：`Container.LocationId/StagingLocationId/OriginalLocationId/StagedByTaskId`、`MoveOrderLine.ContainerId/SourceLocationId/TargetLocationId`、`OutboundOrderLine.SourceLocationId`、`InventoryTransaction.*LocationId` 仅有索引，无数据库外键；引用完整性由业务层保证（后续阶段评估是否补 FK）。
7. **设备状态快照并发**：`DeviceStateSnapshot.UpsertAsync` 为“先查后改”，同一设备并发写入无重试（本阶段不加乐观锁）。
8. **计划缺陷修正**：`TaskStep` 构造参数 `argsJson` 的空字符串也视为非法（测试要求），实现由 `is null` 改为 `IsNullOrWhiteSpace`。

## 关键裁决记录（阶段 3.5）

1. **库位与缓冲位主键作用域分离**：暂存期间 `Container.LocationId = null`，由 `StagingBufferId` 指向 `BufferPositions.Id`；`MoveOrderLine`（`AddLine` / `AddClearanceLine` / `AddRestoreLine`）与 `InventoryTransaction` 均显式区分 `*LocationId` 与 `*BufferId` 且互斥校验，避免跨表自增 ID 碰撞。
2. **有货库位预留状态**：`LocationStatus` 新增 `Reserved`，`Occupy()` 保持仅对空闲/锁定库位生效，`Reserve()` / `CancelReservation()` 专门用于出库/移库/清障锁定有货源库位。
3. **模拟器建连推状态与端口隔离**：`DeviceTcpServer` 在新会话接受后立即推送绑定该端口设备的当前 `StatusReport`；新增 `MessageType.StatusQuery` 支持主动查询；`ClientSession` 严格校验 `Envelope.DeviceId` 所属端口（不匹配返回 `PORT_MISMATCH`）。
4. **车与提升机双向互锁**：穿梭车在 `EnterHoist` 预留期间提升机拒绝 `MoveTo`（`HOIST_RESERVED`）；提升机运行期间穿梭车拒绝 `ExitHoist`（`HOIST_BUSY`）；`LiftSimulator` 拒绝越界层（`INVALID_LAYER`）；`ShuttleSimulator` 拒绝重复 `Fetch`（`ALREADY_LOADED`）与空车 `Store`（`NOT_LOADED`）。
5. **充电任务与状态快照补齐**：`TransferTaskType` 新增 `Charge` 与 `LeaveCharger`；`DeviceStateSnapshot` 新增 `ChargingState`（`DeviceChargingState`）以承接协议层的 `ChargingState`；`TaskStep.Timeout()` 允许从 `Dispatching` 超时。
6. **目标电量单一事实来源**：`ChargingPolicy.TargetChargeLevel` 明确为业务层与模拟器目标电量的唯一事实来源，阶段 4 下发仿真配置给模拟器时以此为准同步；并预留 `ChargingPolicy.DeviceId` 单车覆写（唯一索引，允许多个空值）。

## 关键裁决记录（阶段 4）

1. **Identity 9.0.23 与扩展分离**：`WcsDemo.Infrastructure` 锁定引入 `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 9.0.23；`AddWcsIdentity()` 返回 `IdentityBuilder` 避免污染类库，`WcsDemoWebApi` 链式调用 `.AddDefaultTokenProviders()` 并实现轻量 `DatabaseHealthCheck : IHealthCheck`；`WcsWebApiFactory` 清理 `DbContextOptions<WcsDbContext>` 与 `IDbContextOptionsConfiguration<WcsDbContext>` 后切至 InMemory。
2. **工作单元事务封装**：`IUnitOfWork` 新增 `ExecuteInTransactionAsync`，在 `WcsDbContext` 中对关系型数据库开启显式事务，对非关系型 InMemory 安全透传；`LayoutService`、`InboundService`、`OutboundService`、`RelocationService` 与 `WmsTaskCompletionCallback` 的多步持久化均纳入事务并延迟修改 `Warehouse` 尺寸/当前版本号。
3. **清障与 LIFO 恢复**：`ReachabilityService` 通过 `PlanBatchForInboundOrOutboundAsync` 跨行累加缓冲位占用与已清障状态；`RelocationService.TryTriggerRestoreAsync` 按父任务实际 `Clearance` 子任务完成顺序（`FinishedAt ?? CreatedAt`、同秒按 `TransferTask.Id` 降序）逆序恢复（无清障记录时回退 `Container.Id` 降序）；`WmsTaskCompletionCallback` 在入库回调中通过 `ITransferTaskRepository.ListByOrderNoAsync` 判定全部 `Inbound` 任务完成后闭环单据。
4. **认证与模拟器接口安全**：`JwtBearerEvents.OnTokenValidated` 实时校验用户存在与 `IsActive`（停用即 401）；`/api/v1/layouts/simulator` 匿名返回裸 `SimulatorLayoutExportDto` JSON，配置 `SimulatorAuth:ApiKey` 时使用 `SHA256 + CryptographicOperations.FixedTimeEquals` 校验 `X-Simulator-Key`。
5. **模拟器热重载值比较**：`SimulatorHostedService` 使用字段级值比较 `SimulationEquals`（含 `FaultInjectionOptions` 字段）替代 record 默认引用比较，避免每 5 秒误触发热重载。

## 关键裁决记录（阶段 5）

1. **单调度循环与作用域隔离**：`WcsEngine : BackgroundService` 串行消费统一 `Channel<DeviceChannelEvent>`，所有持久化经由 `IServiceScopeFactory` 独立作用域访问数据库，避免并发抢占设备与 `WcsDbContext` 线程冲突；`WcsEngine` 通过 `SemaphoreSlim _snapshotFlushGate` + `_finalFlushDone` 串行化停机全量刷库与定期批刷。
2. **充电任务与状态语义**：`Charge` 任务到达充电桩即完成，后续充电期间由 `SpaceReservationManager` 持有 `ChargingStation` 独占锁，收到 `FullyCharged` 后由 `BatteryChargeScheduler` 生成 `LeaveCharger` 离桩；`Charge`/`LeaveCharger` 通过 `TransferTask.OrderNo` 存放所属穿梭车编号，不改动数据库表结构与 EF Core 迁移。
3. **提升机互斥与故障重发恢复**：`SpaceReservationManager.TryAcquireHoistShaft` 增加 `allowedShuttleInCabin` 校验，`LiftMoveStage` 传 `null` 防止在穿梭车进出或停驻轿厢期间被他任务抢占提升机；穿梭车处于 `InHoist` 时即使 `Fault`/`Offline` 也保留 `HoistCabin` 占位；`DispatchQueuedTasksAsync` 对存在历史 `TaskSteps` 的重发任务按 `BuildStagesForRecovery` 从实报载货/轿厢态恢复并延续 `NextSegmentIndex`；`RecoverExecutingTasksIfReadyAsync` 强制等待关联穿梭车 `IsConnected && HasReported` 后再规划。
4. **SignalR 与测试隔离**：`Program.cs` 使用 `services.Replace(ServiceDescriptor.Singleton<IWcsMonitorNotifier, SignalRMonitorNotifier>())` 覆盖默认空通知，`/hubs/monitor` 支持 JWT `?access_token=`；`WcsWebApiFactory` 保持唯一公开无参构造（默认 `Wcs:Enabled = false`）并将带参构造设为 `internal` 以兼容 xUnit `IClassFixture`；`WcsDemoWebApi.Tests` 升级 `Microsoft.AspNetCore.SignalR.Client` 至 `10.0.13` 消除 `NU1903` 告警。

## 关键裁决记录（阶段 6）

1. **Node 18.15.0 / npm 9.5.0 依赖锁定与直接封装 Konva**：前端采用 `npm` 管理依赖并锁定 Node 18 兼容版本（Vite 5.4 / Vitest 2.1 / ESLint 8.57）；不引入 `vue-konva`，直接封装 `konva` 为纯几何（`geometry.ts`）+ 四层渲染器（`renderer.ts`）+ Vue 包装组件（`WarehouseCanvas.vue`），并在 `vitest.config.ts` 将 `konva` 指向浏览器入口 `konva/lib/index.js` 以免 jsdom 触发原生 `node-canvas` 依赖。
2. **`[Flags] GridDirection` 边缘编解码**：严格对齐后端 `JsonStringEnumConverter(allowIntegerValues: false)`，通过 `connectivityCodec.ts` 在 API 边界将位掩码（1/2/4/8）与逗号分隔 PascalCase 字符串（`"None"` / `"North, East, ..."`）互转。
3. **冷刷新会话校验与 `START_LOCATION` 保护**：路由守卫在 `!authStore.sessionVerified` 时统一调用 `/api/v1/auth/me` 校验账号激活态与最新角色（避免 `localStorage` 缓存 `user` 绕过校验）；`main.ts` 的 `onUnauthorized` 仅在 `router.currentRoute.value.matched.length > 0` 时主动跳转，避免与冷刷新首跳守卫竞态覆盖深链 `redirect`。
4. **画布拖拽隔离与受控表单草稿**：`WarehouseKonvaRenderer` 在非 `select` 工具下关闭 `deviceLayer.listening(false)`，设备节点阻断原生 `mousedown` 冒泡并由 `hasDeviceAt()` 纵深防御，避免重绘销毁拖拽节点；同格微拖自动回弹居中；`PropertyInspector.vue` 为 Element Plus `<el-input>` / `<el-slider>` 维护带实体标识的本地草稿 `ref`，并将全部数值提交抽取为空安全 helper 防止点击画布先清空选中态引发空引用。

## 关键裁决记录（阶段 7）

1. **`unwrapVoid` 适配无 data 成功响应**：`POST /api/v1/devices/{id}/clear-fault` 与 `query-status` 返回 `ApiResponse<object?>.Ok(null, message)`，在 `src/api/http.ts` 新增 `unwrapVoid` 仅校验 `body?.success === true` 并返回提示文案，避免复用 `unwrapData` 误判 `data: null` 为错误。
2. **跨会话实时状态隔离与重绑**：登出（`useAuth.ts`）与 401（`main.ts`）均同步调用 `disconnectRealtime()` 与 `useDeviceStore().reset()`；`useDeviceStore.startRealtime()` 使用 detached `effectScope(true)` 同步连接状态并追踪 `subscribedClient`，在单例切换时自动销毁旧订阅并重绑；4 个实时视图在初始拉取后校验 `!authStore.isAuthenticated` 防止 401 竞态重连。
3. **`Konva.Tween` jsdom 降级与同层缓冲位叠加**：`renderer.ts` 监控动画校验 `requestAnimationFrame` 并包裹 `try/catch` 回退，在重绘与 `destroy()` 清理全部旧 Tween；`LiveMonitorView` 通过 `ContainerViewDto.originalLocationId` 映射所属楼层，确保清障暂存角标严格隔离在对应楼层不跨层污染。
4. **Element Plus 2.8 弹窗单测策略**：单测 `ElDialog` / `ElDrawer` + `ElSelect` 时使用 `attachTo: document.body` 并在 `afterEach` 统一 `unmount()` 与清理 DOM，规避 `stubs: { teleport: true }` 触发的 `ElSelect` 递归更新。

## 关键裁决记录（阶段 8）

1. **启动自动迁移与容器零依赖探针**：`DatabaseInitializer.MigrateAsync` 仅在 `db.Database.IsRelational()` 为真时执行带指数退避重试的 `MigrateAsync`，兼容 InMemory 测试与容器冷启动；`WcsDemoWebApi` 入口提前拦截 `--healthcheck` 探针，使 `aspnet:10.0` 容器无需安装 `curl`/`wget` 即可稳定探测 `/health`（空仓 `Degraded` 亦返回 HTTP 200）。
2. **非开发环境 JWT 密钥 fail-fast 与部署默认值分离**：`RuntimeSecurityValidator` 在 `Program.cs` 启动期立即拒绝非 `Development`/`Testing` 环境使用 `appsettings.json` 的默认占位密钥；`docker-compose.yml` 通过 `${JWT_SIGNING_KEY:-...}` 注入独立于占位的 52 字节演示默认值，兼顾开箱即用与生产安全守卫。
3. **真实 MySQL 双模式集成测试与依赖漏洞治理**：`Testcontainers.MySql` 升级至 `4.17.0`（配合 `new MySqlBuilder("mysql:8.0.36")`）消除 `4.3.0` 传递依赖 `SSH.NET` 的 `NU1903` 漏洞告警与 `CS0618` 过时告警；`MySqlTestFixture` 支持 `WCS_TEST_MYSQL_CONNECTION`（CI MySQL 8 服务容器）与本地 Docker 双模式，并在无环境时通过 `[MySqlIntegrationFact]` 显式跳过。
4. **未实报设备快照防覆盖保护**：`DeviceStateStore` 新增 `HasEverReported` 标记与 `TakeEverReportedSnapshots()`，确保重启后尚未实报的穿梭车发生断线或再次停机全量刷库时不会用 `IsLoaded = false` 占位覆盖数据库中的持久化载货/在轿厢快照，从而使 `WcsEngine.DispatchQueuedTasksAsync` 的快照回查保护在经历定期刷库后持续有效。
5. **通用 `init.sql` 与安全部署默认**：`docker/mysql/init.sql` 省略硬编码库名以兼容自定义 `MYSQL_DATABASE`；`docker-compose.yml` 置于仓库根目录，MySQL 健康检查改用 `MYSQL_PWD` 避免明文密码告警，根 `.gitignore` 忽略 `.env` 并保留 `!.env.example`。

## 关键裁决记录（阶段 9）

1. **输送线仅限第 1 层边界特殊格与提升机解耦**：三端新增 `Conveyor` 特殊格（`GridCellKind.Conveyor` / `GridCellType.Conveyor` / `'Conveyor'`），强制仅能位于 `Layer == 1` 的网格边界（`Row == 1 || Row == Rows || Column == 1 || Column == Columns`），与 `DeviceKind.Conveyor` 双向一对一绑定且非孤立联通；提升机仅负责穿梭车跨层搬运，不再与出入口绑定；单层无提升机仓库可直接经第 1 层输送线完成出入库与清障。
2. **模拟器输送线载货交接零协议破坏**：复用既有 `DeviceStatus.IsLoaded` 表达输送线格货物状态（与真实 PLC 光电传感信号同构），穿梭车在输送线格 `Fetch`/`Store` 成功后翻转 `ConveyorSimulator.IsLoaded` 并置脏标志，由 `ConveyorSimulator.OnTick` 在输送线专属 TCP 端口推送 `StatusReport`，保持一机一端口隔离。
3. **出库自动分配策略与手动/自动搬离确认**：新增 `IConveyorAllocationStrategy`（默认策略按同层优先 → 活跃负载最少 → 同井道 `(Row, Column)` 跨层综合距离最近 → 编号字典序分流）；`SimulationSetting.AutoConfirmOutboundPickup`（默认 `true`，EF 配置 `.HasDefaultValue(true).ValueGeneratedNever()` 防止显式 `false` 插入被数据库默认值覆盖）控制自动/手动模式；手动模式下输送线动作完成后立即释放穿梭车空闲、仅保留 `ConveyorPort` 独占锁并将任务持久化为 `TransferTaskStatus.WaitingPickup`（断线不误清、重启自动恢复锁定），人工确认经 `WcsEngine` 单循环通道安全闭环。
4. **单层多充电桩与精确坐标预约**：单次迁移 `AddConveyorPortsAndMultiChargingStations` 将 `ChargingStations` 唯一索引由 `(LayoutVersionId, Layer)` 改为 `(LayoutVersionId, Layer, Row, Column)`；校验放宽为每层 `>= 1`，坐标默认编码 `CHG-L{layer}-R{row}-C{col}`；WCS 预约键升级为 `ChargingStation(layer,row,col)`（前端解析器向下兼容 `ChargingStation(layer)`），`BatteryChargeScheduler` 支持同层多桩防同轮撞桩与防撞待命格并发调度。
5. **画布平移与出库醒目接货引导**：建模器与监控大屏共用 `WarehouseCanvas.vue` 实现 4px 阈值左键拖拽平移、`pan` 工具、`Space + 拖拽`、O(1) `setViewport` 刷新与光标/中心锚点缩放；出库单页与监控大屏提供高对比接货口标签、开始拣货 8 秒强提醒、详情顶栏高亮横幅与置顶待搬离提醒卡片。

## 关键裁决记录（阶段 10）

1. **建模器 JSON 导入导出与权限隔离**：导出采用 `wcs-demo-layout` v1 信封（全登录角色可用），导入仅限 `Admin`（5 MB 上限、支持 `Ctrl+Z` 撤销），兼容 v1 信封 / `LayoutDraftDto` / `ApiResponse` / 模拟器 `layout.json` 四种格式，联通方向白名单采用 `Map` 杜绝原型链键名穿透。
2. **空间预约零幽灵格与稳定等待计时**：`RegisterPhysicalCell` 在锁内原子清除同车残留旧 `Physical` 格且在已拥有时保留 `Direction`/`TaskId`；冲突等待前必须 `ReleaseUnusedWindow`；`RecordWaitingAsync` 变更冲突键时不重置 `ResourceWaitSince`，并采用两级避障改道（全量占用 → 物理占位）+ 原路畅通快检 + 目标格物理被占保护。
3. **提升机防坠机与三类任务异步节拍**：模拟器与 WCS 双层禁止普通 `MoveTo`/`Fetch`/`Store` 进出或借道 `HoistAccess`，`EnterHoist`/`ExitHoist` 统一为外侧非 `HoistAccess` 邻格 1 格进出；`LiftSimulator.IsLoaded` 语义明确为独立载货 `HasCargo`（零协议破坏）；WCS 以 `InFlightSteps` 支持穿梭车驶向外侧等候格与提升机 `EmptyMove` 空箱升降并行，并在外侧格物理被占或提升机受阻超时后切换同梯外侧格/重选空闲提升机，出梯备选格同步校验到下阶段目标的同层可达性。
4. **人工介入恢复的权限红线与跨端口异步一致性**：设备复位、输送线站台状态覆写、库位信息/状态手动编辑三大写接口统一强制 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`（`Viewer` 返回 403）并写入 `OperationLogs` 审计与 `ManualAdjust` 流水（零 EF 迁移）；提升机复位解绑已连接穿梭车时，模拟器经 `ShuttleSimulator._dirtyStatus + OnTick` 保持一机一端口隔离，WCS 同步置该穿梭车 `HasReported = false` 且不在 `HoistAccess` 登记物理格，直至实报外侧坐标到达后再恢复派单。

## 关键裁决记录（阶段 11）

1. **全系统业务时间统一采用中国北京时间（UTC+8）**：新增 `BeijingTime` 以固定 `+08:00` 偏移、`DateTimeKind.Unspecified` 墙钟值落库（MySQL `datetime(6)` 直查即北京时间），WebApi 与 SignalR 经 `BeijingDateTimeJsonConverter`/`BeijingDateTimeOffsetJsonConverter` 输出显式 `+08:00` 偏移，前端统一按 UTC+8 格式化；WCS 内部耗时差值（`TimeProvider.GetUtcNow()`）与 JWT `exp`/`nbf`（RFC 7519）保持原语义不受影响。
2. **库存批次按北京时间（UTC+8）切日**：`Container.InboundAt` 与 `BatchNo` 均按北京时间（固定 `TimeSpan.FromHours(8)`）记录与切日，查询筛选经 `Container.NormalizeBatchNo` 同时兼容 `20261208` 与 `2026-12-08`。
2. **闲时补电空闲时长允许配置 `0`**：`ChargingPolicy.IdleChargeDelayMinutes` 默认 `10` 分钟，校验 `>= 0`（`0` 表示空闲后即可触发，方便演示与联调）。
3. **无污染抢占与真实 TCP 乱序防护**：被打断的 `IdleCharge` 置为 `TransferTaskStatus.Cancelled`（`PREEMPTED_BY_TASK`）并复用 `NotifyTaskCompletedAsync` 通知，不触发故障告警与自动充电抑制；`CanCancelIdleChargeNow` 同步校验 `_stateStore`（`!InHoist && State != Busy`），根治 `TaskCompleted` 先于 `StatusReport` 抵达导致的物理格/轿厢锁竞态。

## 新会话启动清单

1. `CLAUDE.md`（自动加载，含项目定位、技术栈、约定与全阶段完成状态）
2. 设计文档：`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（方案事实来源）
3. 本文件：确认全部 8 阶段交付摘要、关键裁决与后续演进备忘
4. `README.md`：项目架构、一键启动、演示脚本与演进方向
