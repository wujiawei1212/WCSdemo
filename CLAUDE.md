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
- 设备：四向穿梭车（网格四向移动，含电量与充电策略，每层 1 个充电桩）、输送线、提升机（默认 2 台）
- 仓库网格（库位/过道/特殊格及四向联通）由前端画布建模并发布版本，模拟器热重载
- 多车避碰：WCS 路径预约（BFS + 分段窗口 + 相向禁止 + 超时改道）；载货车不得经过有货库位；不可达时清障移库并恢复原位

## 设计文档（事实来源）

`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

修改任何代码前先读该文档，遵循其中的项目结构与依赖方向（Domain/Contracts 零依赖，依赖只指向内侧）。

## 当前阶段（2026年11月30日）

阶段 1（解决方案骨架 + 协议契约）、阶段 2（设备模拟器基础）、阶段 2.5（模拟器与协议扩展）、阶段 3（Domain + Infrastructure + 数据库迁移）、阶段 3.5（基础架构与模拟器缺陷修复）、阶段 4（WMS 模块 + REST API + 认证）与阶段 5（WCS 引擎 + 路径预约 + 设备驱动 + SignalR）已完成，443 个测试全绿。
阶段 5 交付：`WcsDemo.Domain` 监控通知接口 `IWcsMonitorNotifier`（8 个通知方法 / 7 个事件记录）与 `MoveOrder.Restart()`、`WcsDemo.Wms` `RelocationService` 实时通知钩子、`WcsDemo.Wcs` 全套模块（`WcsGridTopology`、`DeviceStateStore`、`SpaceReservationManager` 六类空间预约与滑动窗口/相向禁止/提升机轿厢井道互斥、`RoutePlanner` 载货避障 BFS、`HoistScheduler`、`TcpDeviceConnection` 每设备独立 TCP 长连接与 3s/9s 心跳重连、`TransferTaskOrchestrator` 7 类任务编排与重启恢复、`BatteryChargeScheduler`、`WcsEngine` 单调度循环与 60s 改道/30s 步骤超时、`WcsControlService`）、`WcsDemoWebApi` SignalR `/hubs/monitor`（JWT `?access_token=`）、`DevicesController`、失败任务重发 `/requeue`、`LayoutsController` 热重载与 `WcsHealthCheck`，以及基于真实 `DeviceSimulator` TCP 通信的 5 大端到端闭环测试。
下一步：生成阶段 6（前端脚手架 + 登录 + 仓库建模器画布）实施计划；当前约定暂不开始编码。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
