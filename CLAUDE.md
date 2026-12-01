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

## 当前阶段（2026年12月01日）

全部 8 个规划阶段（阶段 1 解决方案骨架与协议契约、阶段 2/2.5 设备模拟器、阶段 3/3.5 Domain + Infrastructure + 数据库迁移、阶段 4 WMS + REST API + 认证、阶段 5 WCS 引擎 + 路径预约 + 设备驱动 + SignalR、阶段 6 前端脚手架 + 仓库建模器 2D 画布、阶段 7 前端全量业务页面 + 监控大屏 + 设备管理、阶段 8 测试补齐 + Docker Compose + CI + README）已**全部完成并合并至 `main`**，离线全量 **590 个测试全绿**（后端 460 + 前端 130，另含 4 个真实 MySQL 8 集成测试在 CI / 本地 Docker 环境下运行，总计 **594 个用例**）。
阶段 8 交付：补齐 EF Core 迁移 Up/Down 脚本级校验、模型零漂移测试与 `TaskRepositoryTests` 父任务外键完整性；新增 `DatabaseInitializer` 启动自动迁移（仅关系型库 + 退避重试）、`RuntimeSecurityValidator` 生产占位 JWT 密钥 fail-fast 守卫与 `--healthcheck` 零外部依赖容器探针；引入 `Testcontainers.MySql` 4.17.0 + `WCS_TEST_MYSQL_CONNECTION` 双模式真实 MySQL 8 集成测试（自动迁移幂等性、事务回滚、外键/唯一索引约束）；补强 `WcsEngine` 重发任务重启快照保护与 `DeviceStateStore.HasEverReported` 防止断线/停机刷库覆盖持久化载货态，并新增真实 TCP 断线自动重连与跨 WCS 引擎重启恢复两项 E2E 测试；收口模拟器相对路径回退 `AppContext.BaseDirectory` 与 `FileLayoutSource` 端到端反序列化单测；前端 `EChartPanel` 按需引入 `echarts/core` 并配置 Vite `manualChunks` 独立 vendor 拆包；交付三服务多阶段 Dockerfile、`nginx.conf`（支持 `/api`、`/hubs` SignalR WebSocket 反代与 SPA 路由）、`mysql/init.sql`、仓库根 `docker-compose.yml` + `.env.example` + `.gitignore` `.env` 忽略规则及部署契约单测；交付 `.github/workflows/ci.yml`（.NET 10 + MySQL 8 服务容器、前端 Node 18、Docker 编排校验与构建）、MIT `LICENSE` 与完整中文 `README.md`。
后续方向：按需推送 `main` 触发 GitHub Actions CI 实测 MySQL 集成测试与 Docker 镜像构建；或推进演进路线（独立 Worker + Redis Stream、多设备并行调度、Three.js 3D 可视化、真实 PLC 驱动插件）。

**进度、延后技术债与关键裁决见 `WcsDemoSolution/docs/progress.md`（每个阶段收尾时更新）。**

## 约定

- 文档与代码注释使用中文
- 日期格式：YYYY年MM月DD日
- 前端工程将替换原 `WcsDemoWeb`（Razor MVC 模板），改名为 `src/WcsDemo.Web`
- 新阶段执行流程：先用 `writing-plans` 生成实施计划文档并交用户审阅确认，确认后再用 `subagent-driven-development` 执行与审查闭环（详见 `.agents/rules/phase-workflow.md`）
