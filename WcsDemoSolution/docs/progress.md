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
| 8 | 测试补齐 + Docker Compose + CI + README | ⬜ |

## 当前状态（2026年11月30日）

- 分支：`main`（阶段 7 已合并，`a0708cc`）
- **阶段 7 已完成**（2026年11月30日，前端 `typecheck`/`lint`/`build` 0 错误、30 个测试文件 130 个 Vitest 用例全绿；后端零改动、443 个 xUnit 用例全绿；总计 **573 个测试全绿**），交付要点：
  - **契约、API 层与通用工具**：引入 `echarts@^5.5.1`（兼容 Node 18.15.0）；`http.ts` 新增 `unwrapVoid` 适配 `clear-fault` / `query-status` 无 `data` 响应；新增 `wms.ts` / `wcs.ts` / `system.ts` 强类型 DTO 与 8 个模块化 API 客户端（`items` / `locations` / `inventory` / `orders` / `devices` / `tasks` / `settings` / `system`）；`formatters.ts` 统一枚举中文标签、坐标格式与 6 类空间预约资源键解析。
  - **实时状态与 2D 画布监控增强**：加固 `useRealtime`（登出/401 重置单例、`reconnecting` 重复 `connect()` 守卫、`epoch` 并发保护与构造异常恢复）并新增 `useDeviceStore`（设备快照、空间预约、告警流、detached `effectScope(true)` 状态同步、`subscribedClient` 重绑与跨会话 `reset()`）；增强 `WarehouseCanvas` 监控模式（平滑 `Konva.Tween` 坐标过渡与 jsdom 安全降级、提升机当前层徽标、缓冲位同层暂存角标、低电量/等待超时告警光圈、`Exclusive` 预约边框，并偿还阶段 6 三项防御优化）。
  - **11 个前端业务/监控/作业/系统视图与全量路由收口**：上线 `DashboardView`（KPI + ECharts 三图）、`LiveMonitorView`（复用 2D 画布、预约调试开关、同层缓冲位叠加、未发布布局 404 引导）、`InboundOrdersView`（含快捷新建物料）、`OutboundOrdersView`（整托分配/拣货、取消按钮对齐后端 `Created | Allocated` 领域规则）、`MoveOrdersView`（区分业务移库与清障/恢复）、`InventoryView`（容器/清障暂存/流水/库位启禁用/物料 CRUD）、`TasksView` + `TaskDetailDrawer`（父子清障/恢复聚合时间线与失败二次确认重发）、`DevicesView` + `ChargingPolicyDialog` + `SimulationSettingsDialog`（穿梭车电量/坐标/载货/在轿厢/清故障 + 充电策略与 13 项仿真参数弹窗）、`UsersView`、`RolesView`、`OperationLogsView`；删除 `PlaceholderView.vue` 与侧栏 `P7` 徽标，默认首页切换为 `/dashboard`。
  - **测试**：后端 Contracts 30 + Domain 144 + Infrastructure 38 + Wms 69 + Wcs 35 + WebApi 26 + DeviceSimulator 101 = 443；前端 Vitest 30 个文件 = **130**；总计 **573 个用例全绿**，0 失败。
- **下一步**：生成阶段 8（测试补齐 + Docker Compose + CI + README）实施计划；当前约定暂不开始编码
- 阶段 2 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-24-wcs-wms-phase-2-device-simulator.md`
- 阶段 2.5 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-25-wcs-wms-phase-2-5-simulator-extension.md`（已完成）
- 阶段 3 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-25-wcs-wms-phase-3-domain-infrastructure.md`（已完成）
- 阶段 4 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-27-wcs-wms-phase-4-wms-webapi-auth.md`（已完成）
- 阶段 5 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-5-wcs-engine-devices-signalr.md`（已完成）
- 阶段 6 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-6-frontend-scaffold-auth-modeler.md`（已完成）
- 阶段 7 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-30-wcs-wms-phase-7-frontend-business-monitor-devices.md`（已完成）

## 待办 / 已延后的技术债

- **阶段 2.5 遗留**：
  - 无提升机布局跳过可达性校验（零提升机配置未定义）
  - 帧/网格 JSON 经 `FileLayoutSource` 的端到端反序列化仅由端到端用例覆盖
  - 从仓库根运行模拟器找不到 `layout.json`（既有相对路径配置）
- **阶段 3 / 3.5 延后**：
  - EF Core 9.0.23 + Pomelo 9.0.0；Pomelo 支持 EF Core 10 后再升级（升级时同步重建迁移）
  - 仓储单测使用 EF Core InMemory，尚无 MySQL 真实集成测试（阶段 8 Docker）
  - 未单列 `Hoists` 表（提升机由 `DeviceInstances` Kind=Lift + `GridCells` HoistAccess 表达，见阶段 3 裁决 2）；设计文档 4.x 的 Hoists 表描述以阶段 3 裁决 2 为准
  - 迁移未在启动时自动执行（阶段 8 统一初始化）
  - `MigrationTests.CreateScript_ContainsAllTables` 基于当前模型生成脚本，不校验迁移文件本身；后续补基于迁移的断言
  - 仓储单测若干覆盖不足（TaskStep/TaskEvent 未插父任务）
- **阶段 5 评估与延后**：
  - 行版本/乐观锁：阶段 5 单调度循环串行读写 `TransferTasks`/`TaskSteps`，单体架构下暂无需引入 `RowVersion` 列（留待独立 Worker 多实例演进时补充）
  - `ContainerStatus.InTransit`：保持以 `LocationStatus.Reserved` 阻止出库/移库/清障期间重复分配，不破坏阶段 4 回调契约，留作未来在途精细态扩展
  - 同层多行订单共享前置阻挡时主任务间显式等待链、跨段联合缓冲位回溯留作后续增强
  - 已重发（`Queued` 且含历史 `TaskSteps`）但尚未下发的任务若在 WCS 进程重启且原穿梭车尚未实报状态时落入首轮调度，当前未从 `DeviceStateSnapshot` 回填 `IsLoaded`/`InHoist`（可在阶段 8 补强）；以及 TCP 断线自动重连独立 E2E 用例归入阶段 8
- **阶段 6 / 7 延后优化（阶段 8 顺带处理）**：
  - 阶段 6 的 `useRealtime` 登出断连/竞态与 `WarehouseCanvas` 3 项防御修复已在阶段 7 全部偿还。
  - 前端打包单 chunk > 500 kB（Element Plus 全量导入与 ECharts 整包引入），在阶段 8 生产构建配置 `manualChunks` 拆包优化。
  - `LiveMonitorView` 同层多缓冲位展示当前按缓冲位排序取模分配（因 `LayoutBufferDto` 未携带后端数值主键 ID），若需精确按单缓冲位 ID 映射可在后续扩展布局 DTO。
- **阶段 8**：
  - 迁移脚本级测试（列类型/索引/FK 删除行为、Up/Down），当前 `GenerateCreateScript` 只来自模型
  - `appsettings.json` 生产环境通过环境变量覆盖 `Jwt__SigningKey`、`SimulatorAuth__ApiKey` 与数据库连接串
  - 关系型 MySQL 事务回滚实测与启动自动迁移验证
  - TCP 断线重连与重发任务跨进程重启恢复的端到端测试补强
- **注意**：阶段 2 裁决 7（车自行跨层）与裁决 8（充满后停在桩位）已被 2026年11月25日设计修订取代；阶段 4 与阶段 5 原待办（Identity 表、仿真参数 API、`ApiLayoutSource`、`CorrelationId` 统一关联、每设备独立 TCP 连接、`ITaskCompletionCallback` 接入与 `TaskEvents` 排序断言）均已偿还。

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

## 新会话启动清单

1. `CLAUDE.md`（自动加载，含项目定位、技术栈、约定）
2. 设计文档：`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（方案事实来源；部署、CI 与测试补齐见 9、10、11）
3. 本文件：确认当前阶段、待办与裁决
4. 下一阶段计划文件（阶段 8 计划待生成）→ 生成后开始执行
