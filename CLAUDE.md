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

## 当前阶段（2026年12月02日）

阶段 1–9 已**全部完成并合并至 `main`**，离线全量 **712 个测试全绿**（后端 556 + 前端 156，另含 4 个真实 MySQL 8 集成测试在 CI / 本地 Docker 环境下运行，总计 **716 个用例**）。
阶段 9 交付（实测反馈修复与建模交互增强）：
- **输送线边界出入口与提升机彻底解耦**：三端新增 `Conveyor` 特殊格（强制仅限第 1 层网格边界、与 `DeviceKind.Conveyor` 双向一对一绑定且非孤立联通）；设备模拟器 `ConveyorSimulator` / `ShuttleSimulator` / `SimulationWorld` 实现完整载货交接生命周期（入库输送落货 `IsLoaded=true` → 穿梭车取货清空 → 出库穿梭车放货 `IsLoaded=true` → 出库输送送出货物消失 `IsLoaded=false`，并通过 `OnTick` 保持端口隔离推送）；WMS 新增 `IConveyorAllocationStrategy`（默认策略按同层/负载/同井道跨层距离择优自动分流），入库单绑定 `SourceConveyorId`、出库单明细自动分配 `TargetConveyorId`，`ReachabilityService` 支持单层无提升机直达及跨层同井道 `(Row, Column)` 配对双段清障；WCS 编排器彻底解耦提升机（同层直出入库、跨层载货乘提升机），`SimulationSetting.AutoConfirmOutboundPickup`（默认 `true` 自动确认）支持切换手动确认搬离模式（任务持久化为 `WaitingPickup`、立即释放穿梭车空闲、保留 `ConveyorPort` 独占锁且跨断线与重启恢复），新增 `POST /api/v1/tasks/{id}/confirm-pickup` 与 `/api/v1/devices/{deviceId}/confirm-pickup`；前端出库单提供主表高对比接货口列、开始拣货 8 秒强提示通知、详情顶栏横幅与监控大屏置顶待搬离提醒卡片。
- **画布与仓库地图拖拽平移**：建模器与监控大屏共用 `WarehouseCanvas.vue` 支持左键拖拽平移（4px 点击阈值隔离）、`pan` 抓手工具、`Space + 拖拽`、中键/`Alt` 兼容、window 级拖拽捕获、O(1) `setViewport` 刷新与光标/中心锚点缩放。
- **单层多充电桩支持**：EF Core 迁移 `AddConveyorPortsAndMultiChargingStations` 将 `ChargingStations` 唯一索引由 `(LayoutVersionId, Layer)` 改为 `(LayoutVersionId, Layer, Row, Column)`；三端校验放宽为每层 `>= 1` 且默认编码升级为坐标级 `CHG-L{layer}-R{row}-C{col}`；WCS 预约键升级为 `ChargingStation(layer,row,col)`，`BatteryChargeScheduler` 支持同层多桩防同轮撞桩并发调度，监控大屏按精确坐标高亮预约。
后续方向：按需推送 `main` 触发 GitHub Actions CI 实测 MySQL 8 集成测试与 Docker 镜像构建；或推进演进路线（独立 Worker + Redis Stream、多设备并行调度、Three.js 3D 可视化、真实 PLC 驱动插件）。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
