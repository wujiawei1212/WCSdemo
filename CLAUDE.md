# WCS + WMS 立库项目

> 仓库根：`D:\.net\WCSDemo`；解决方案：`WcsDemoSolution/`

## 项目定位

开源 WCS（仓库控制系统）+ WMS（仓库管理系统）一体立库项目，用于求职演示，兼顾生产级能力。所有设备由软件模拟，不接真实 PLC。

## 已确定的技术栈

- 后端：.NET 10 / ASP.NET Core Web API，模块化单体（WMS / WCS / Devices 模块隔离）
- 前端：Vue 3 + Vite + TypeScript + Element Plus + Pinia + Konva.js（2D 建模画布）
- 数据库：MySQL 8 + EF Core（Pomelo 提供程序），复杂查询补 Dapper
- 设备模拟：独立进程 `WcsDemo.DeviceSimulator`，TCP 自定义协议（4 字节长度前缀 + JSON 信封）
- 实时推送：SignalR；认证：ASP.NET Core Identity + JWT；日志：Serilog
- 设备：四向穿梭车（网格四向移动，含电量与充电策略，每层 1 个充电桩）、输送线、提升机（默认 2 台）
- 仓库网格（库位/过道/特殊格及四向联通）由前端画布建模并发布版本，模拟器热重载
- 多车避碰：WCS 路径预约（BFS + 分段窗口 + 相向禁止 + 超时改道）；载货车不得经过有货库位；不可达时清障移库并恢复原位

## 设计文档（事实来源）

`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`

修改任何代码前先读该文档，遵循其中的项目结构与依赖方向（Domain/Contracts 零依赖，依赖只指向内侧）。

## 当前阶段（2026年11月25日）

阶段 1（解决方案骨架 + 协议契约）、阶段 2（设备模拟器基础）与阶段 2.5（模拟器与协议扩展）已完成并提交 `main`（阶段 2.5 提交点 `92f2a69`），107 个测试全绿。
阶段 2.5 交付：四向网格与 `GridMap`/布局校验、载货状态与命令拒绝、多提升机轿厢与受理时预留、事件按 `DeviceId` 路由、网格化示例布局与车乘提升机/分段移动端到端用例。
2026年11月25日完成设计修订：四向穿梭车网格模型、多车路径预约与碰撞避免（设计文档 5.8）、移库/清障、多提升机、充满离桩。
下一步：生成阶段 3（Domain + Infrastructure + 数据库迁移）实施计划；当前约定暂不开始编码。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
