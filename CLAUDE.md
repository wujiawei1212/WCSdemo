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

阶段 1（解决方案骨架 + 协议契约）、阶段 2（设备模拟器基础）、阶段 2.5（模拟器与协议扩展）、阶段 3（Domain + Infrastructure + 数据库迁移）、阶段 3.5（基础架构与模拟器缺陷修复）、阶段 4（WMS 模块 + REST API + 认证）、阶段 5（WCS 引擎 + 路径预约 + 设备驱动 + SignalR）与阶段 6（前端脚手架 + 登录 + 仓库建模器画布）已完成，后端 443 + 前端 65 = **508 个测试全绿**。
阶段 6 交付：`WcsDemoSolution/src/WcsDemo.Web` 完整 Vue 3 + Vite 5 + TypeScript + Element Plus + Pinia + Vue Router + Axios + Konva.js + SignalR + Vitest 前端工程（`/api` 与 `/hubs` 开发代理，适配 Node 18.15.0 / npm 9.5.0）、后端对齐契约类型与 `[Flags] GridDirection` 逗号字符串 ↔ 位掩码编解码、JWT/401/403/`ProblemDetails` HTTP 客户端与 RBAC 路由守卫（冷刷新 `/auth/me` 校验与开放重定向防护）、SignalR `/hubs/monitor` `useRealtime`、`AppShell`（5 组全量导航）与 `LoginView`、镜像 `WmsLayoutValidator.cs` 全 11 项规则的前端校验引擎与 3×4×2 演示模板/安全缩放、`useLayoutStore`（50 步撤销/重做、404 模板降级、多提升机跨层井道口联动）、建模/监控双模式复用的 2D Konva `WarehouseCanvas`（含阶段 7 实时叠加接口与 `inHoist`/电量环/载货/预约格渲染），以及完整 `LayoutModelerView` 建模工作台（5 类画笔/框选填充/橡皮擦/联通线/设备箱拖放/属性微调/实时校验定位/版本历史与回滚）。
下一步：生成阶段 7（前端业务页面 + 监控大屏 + 设备管理）实施计划；当前约定暂不开始编码。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
