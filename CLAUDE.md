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

## 当前阶段（2026年12月07日）

阶段 1–10 及阶段 10.5 已**全部完成并合并至 `main`**，阶段 10.6 修复已在分支 `fix/charging-standby-reroute` 完成全量验证：离线全量 **805 个测试全绿**（后端 628 + 前端 177），另含 5 个真实 MySQL 8 集成测试在本地 Docker / CI 环境下通过，总计 **810 个用例全绿**（0 失败，0 跳过）。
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

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
