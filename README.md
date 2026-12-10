# WCSDemo — 四向穿梭车立库 WCS + WMS 一体化系统

> 基于 **.NET 10 + Vue 3 + TypeScript + MySQL 8 + SignalR** 构建的开源 **WCS（仓库控制系统）+ WMS（仓库管理系统）** 一体化密集立库项目。配套独立进程 **TCP 自定义协议设备模拟器**，零真实 PLC 硬件依赖，完整跑通「**2D 数字孪生建模 → 布局发布与模拟器热重载 → 出入库/移库下单 → 多车避碰与清障调度 → 实时监控大屏 → 库存落账**」全链路。

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Vue 3](https://img.shields.io/badge/Vue-3.5-4FC08D.svg)](https://vuejs.org/)
[![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED.svg)](docker-compose.yml)

---

## 目录

1. [项目简介与定位](#1-项目简介与定位)
2. [核心特性](#2-核心特性)
3. [系统架构](#3-系统架构)
4. [技术栈与解决方案目录](#4-技术栈与解决方案目录)
5. [一键启动（Docker Compose）](#5-一键启动docker-compose)
6. [本地开发运行指南](#6-本地开发运行指南)
7. [完整功能演示脚本](#7-完整功能演示脚本)
8. [核心 REST API 与 SignalR 事件速查](#8-核心-rest-api-与-signalr-事件速查)
9. [自动化测试与 CI](#9-自动化测试与-ci)
10. [演进方向与开源协议](#10-演进方向与开源协议)

---

## 1. 项目简介与定位

**WCSDemo** 面向工业自动化仓储演示与生产级架构实践，在一个模块化单体后端（`WcsDemoWebApi`）中严格隔离 **WMS 业务域**、**WCS 调度与驱动域** 与 **基础设施域**，并与独立进程 **设备模拟器（`WcsDemo.DeviceSimulator`）** 仅通过 TCP 自定义协议通信：

- **零硬件依赖**：四向穿梭车、多台提升机、多段输送线与充电桩均由独立 TCP 设备模拟器按物理耗时与耗电模型实时仿真，接入真实 PLC 时仅替换 WCS 侧设备驱动实现，上层业务与调度逻辑保持不变。
- **数字孪生闭环**：通过前端 Konva.js 2D 画布配置仓库网格（库位/过道/充电桩/缓冲位/井道口）、四向联通关系与设备部署，发布新版本后自动生成库位主数据，WCS 与设备模拟器同步热重载。
- **工程化完备**：内置 ASP.NET Core Identity + JWT Bearer 认证与 RBAC 授权（`Admin` / `Operator` / `Viewer`）、操作审计日志、Serilog 结构化日志、`/health` 健康检查、Docker Compose 一键编排、前后端自动化测试与 GitHub Actions CI。

---

## 2. 核心特性

- **四向穿梭车 2D 网格建模与热重载**
  - 支持在 2D 画布逐格绘制 `CellType`（领域层枚举 `GridCellKind`：库位 `Location`、过道 `Aisle`、充电桩 `ChargingStation`、缓冲位 `Buffer`、井道口 `HoistAccess`）与四向联通掩码（`N / E / S / W`）。
  - 发布前执行严格校验：联通双向对称、特殊格位于过道、每层恰好 1 个充电桩、井道口与提升机一一对应、空车可达性校验；仅空仓且无运行中任务与暂存容器时允许发布或回滚历史版本。
  - 模拟器按 5 秒周期轮询版本号并在任务空闲后自动热重载，无需重启进程。
- **多车 BFS 路径规划与 2 格前瞻空间预约**
  - 按四向联通图执行 BFS 寻路，载货车自动规避有货库位与有货缓冲位。
  - 逐格分段下发 `MoveTo`，`SpaceReservationManager` 原子维护「当前格 + 前方 2 格」预约窗口，**严格禁止相向驶入**、同向保持安全间距。
  - 车辆等待冲突资源超过阈值（默认 **60 秒**，可在仿真参数配置）自动释放未用预约并叠加实时占用重新 BFS 改道，推送 `TaskWaiting` / `TaskRerouted` 事件。
- **多提升机轿厢/井道原子预留**
  - 布局支持配置多台服务全层的提升机（默认 2 台），按「空闲优先 + 车到井道口 BFS 距离 + 轿厢层差」综合择优。
  - 跨层换层前原子预留「轿厢 `HoistCabin` + 目标层井道口 `HoistAccess`」，升降期间锁定整条井道 `HoistShaft`，杜绝多车抢占或出轿厢死锁。
- **载货可达性校验与自动清障 / LIFO 恢复**
  - 入库、出库与移库下发前自动执行载货可达性校验；若目标库位被同巷道货位阻挡，WMS 自动编排高优先级**清障移库任务**，按由近及远顺序将阻挡容器暂存至本层缓冲位。
  - 父任务完成后按 **LIFO（后移入先恢复）** 自动生成**恢复移库任务**归位并关闭缓冲位暂存；全程通过父子任务关联与 `TaskEvents` 时间线在任务中心可追溯。
- **穿梭车电量仿真与自动充放电 / 充满离桩**
  - 移动与叉取实时耗电（默认 `0.2%/格` + 叉取耗电），停靠充电桩按速率回血（默认 `0.5%/秒`）。
  - 电量低于低电量阈值（默认 `20%`）或紧急阈值（默认 `10%`）时自动拒接新单并调度至本层充电桩；达到目标电量（默认 `90%`）后置 `FullyCharged` 并由 WCS 自动下发**充满离桩**移动至缓冲位/待命格，释放桩位通道。
- **JWT + RBAC 权限与操作审计**
  - 基于 ASP.NET Core Identity + JWT Bearer（默认 `480` 分钟有效期），划分 `Admin`、`Operator`、`Viewer` 三级角色与前后端双重权限控制，关键操作自动写入 `OperationLogs`。
- **SignalR 实时推送与 ECharts 仪表盘**
  - 监控大屏与建模器复用同一套 Konva.js 网格渲染组件，通过 `/hubs/monitor` 实时驱动穿梭车四向动画、电量环、载货/轿厢状态、预约路径调试层与异常告警。
  - 仪表盘基于 ECharts 按需引入，实时展示库位占用率、今日出入库趋势、任务状态分布与设备运行概览。

---

## 3. 系统架构

系统采用**模块化单体后端 + 独立 TCP 设备模拟器 + 前后端分离**架构，模块间严格遵守单向依赖：`Domain` / `Contracts` 零外部依赖，`Infrastructure` / `Wms` 仅依赖 `Domain`，`Wcs` 依赖 `Domain + Contracts`，`DeviceSimulator` 仅依赖 `Contracts`。

```mermaid
flowchart LR
    Browser["浏览器 (Vue 3 + Konva + ECharts)"]
    Nginx["Nginx (web 容器 8080 映射 80)"]

    subgraph Backend["WcsDemoWebApi (.NET 10 模块化单体)"]
        API["REST API (/api/v1/*) + Auth (Identity/JWT) + /health"]
        Hub["SignalR Hub (/hubs/monitor)"]
        WMS["WMS 模块 (单据 / 库存 / 库位 / 清障编排)"]
        WCS["WCS 引擎 (调度 / BFS寻路 / 空间预约 / 提升机)"]
        Driver["Devices 驱动层 (心跳 / 重连 / 超时 / 关联)"]
        Infra["Infrastructure (EF Core 9 + Pomelo)"]
    end

    MySQL[("MySQL 8.0.36 (wcsdemo)")]

    subgraph Sim["WcsDemo.DeviceSimulator (独立进程)"]
        LayoutSync["布局源 (Api 轮询热重载 / File 模式)"]
        TcpServers["一机一端口 TCP 服务 (5101+ 车 / 5201+ 线 / 5301+ 提升机)"]
        SimEngine["物理仿真内核 (四向移动 / 电量充电 / 故障注入)"]
    end

    Browser -->|"HTTP REST + WebSocket"| Nginx
    Nginx -->|"/api/* & /health"| API
    Nginx -->|"/hubs/monitor (WebSocket)"| Hub
    API --> WMS
    API --> WCS
    WMS -->|"TransferTasks + 领域事件"| WCS
    WCS --> Driver
    WCS -->|"实时事件广播"| Hub
    WMS --> Infra
    WCS --> Infra
    Infra -->|"EF Core / Pomelo"| MySQL
    Driver <-->|"TCP 自定义协议 (4字节大端长度前缀 + UTF-8 JSON)"| TcpServers
    LayoutSync -->|"HTTP GET /api/v1/layouts/simulator (X-Simulator-Key)"| API
    TcpServers --> SimEngine
```

---

## 4. 技术栈与解决方案目录

### 技术栈总览

| 分层 | 技术选型 | 说明 |
|---|---|---|
| **后端运行时** | .NET 10 / ASP.NET Core Web API | 模块化单体，统一 ProblemDetails 异常处理与 OpenAPI |
| **数据访问** | EF Core 9.0.23 + Pomelo.EntityFrameworkCore.MySql 9.0.0 + MySQL 8.0.36 | 代码优先迁移（`InitialCreate`、`AddIdentityTables`），启动自动迁移 |
| **认证与安全** | ASP.NET Core Identity + JWT Bearer | 角色 `Admin / Operator / Viewer`，生产环境强签名密钥校验 |
| **实时通信** | ASP.NET Core SignalR + `@microsoft/signalr` 8 | Hub 端点 `/hubs/monitor`，Query `access_token` 鉴权，自动重连 |
| **可观测性** | Serilog（控制台 + 按日滚动文件）+ ASP.NET Core HealthChecks | `/health` 覆盖数据库与 WCS 引擎状态，内置 `--healthcheck` 探针 |
| **前端框架** | Vue 3.5 + TypeScript 5.6 + Vite 5.4（Node 18.15 / npm 9.5） | Element Plus 2.8、Pinia 2.2、Vue Router 4.4、Axios 1.7 |
| **可视化** | Konva.js 9.3（2D 网格建模与监控画布）+ ECharts 5.5（按需引入） | Vite `manualChunks` 独立拆包（`element-plus` / `echarts` / `konva` / `vue-vendor` / `network`） |
| **自动化测试** | xUnit + WebApplicationFactory + Testcontainers.MySql / Vitest 2.1 + Vue Test Utils | 后端 7 个测试项目 + 前端 30 个测试文件 |
| **容器与 CI** | Docker Compose + 多阶段 Dockerfile + Nginx + GitHub Actions | 自动执行后端 MySQL 8 实测、前端质检构建、Docker 镜像构建校验 |

### 解决方案目录结构

```text
.
├── .github/workflows/ci.yml              # GitHub Actions CI（后端 MySQL 实测 + 前端 + Docker 构建）
├── docker-compose.yml                    # 一键四服务编排（mysql / api / simulator / web）
├── .env.example                          # 容器部署环境变量模板（复制为 .env 后修改密钥）
├── LICENSE                               # MIT 开源许可证
├── README.md                             # 项目说明文档
└── WcsDemoSolution/
    ├── WcsDemoSolution.slnx              # .NET 10 解决方案文件（7 源码项目 + 7 测试项目）
    ├── docker/
    │   ├── api.Dockerfile                # WebApi 多阶段镜像（含健康探针）
    │   ├── simulator.Dockerfile          # DeviceSimulator 多阶段镜像
    │   ├── web.Dockerfile                # Vue 3 构建 + Nginx 托管镜像
    │   ├── nginx.conf                    # SPA History 兜底 + /api 与 /hubs WebSocket 反代
    │   └── mysql/init.sql                # MySQL 8 字符集初始化脚本
    ├── src/
    │   ├── WcsDemo.Contracts/            # 零依赖契约：TCP 协议信封、4 字节大端编解码、设备状态 DTO
    │   ├── WcsDemo.Domain/               # 零依赖领域层：实体、状态机、仓储接口、WCS 事件模型
    │   ├── WcsDemo.Infrastructure/       # EF Core DbContext、仓储、迁移、Identity 种子与自动迁移
    │   ├── WcsDemo.Wms/                  # WMS 业务：出入库、移库、库存、库位分配与清障编排
    │   ├── WcsDemo.Wcs/                  # WCS 引擎：BFS 寻路、空间预约、提升机调度、TCP 设备驱动
    │   ├── WcsDemoWebApi/                # 宿主：14 个 REST Controllers、MonitorHub、JWT、健康检查
    │   ├── WcsDemo.DeviceSimulator/      # 独立设备模拟器：四向穿梭车/提升机/输送线仿真与热重载
    │   └── WcsDemo.Web/                  # Vue 3 + TypeScript 前端工程（建模器/大屏/业务/系统管理）
    ├── tests/
    │   ├── WcsDemo.Contracts.Tests/      # 协议编解码、粘包/半包边界测试
    │   ├── WcsDemo.Domain.Tests/         # 领域实体、状态机、枚举与规则单测
    │   ├── WcsDemo.Infrastructure.Tests/ # 仓储、EF 模型、迁移一致性与真实 MySQL 8 集成测试
    │   ├── WcsDemo.Wms.Tests/            # 出入库/移库/可达性/清障与 LIFO 恢复测试
    │   ├── WcsDemo.Wcs.Tests/            # 寻路、空间预约、相向避让、改道、提升机、断线恢复测试
    │   ├── WcsDemoWebApi.Tests/          # API 集成、JWT/RBAC 鉴权、SignalR 与部署配置一致性测试
    │   └── WcsDemo.DeviceSimulator.Tests/# 设备状态机、电量充电、热重载与 TCP 协议集成测试
    └── docs/
        └── superpowers/specs/            # 系统设计文档（2026-11-23-wcs-wms-design.md 等）
```

---

## 5. 一键启动（Docker Compose）

适合快速体验与演示，仅需安装 Docker 与 Docker Compose 插件即可拉起完整环境（`mysql` + `api` + `simulator` + `web`）。

### 5.1 启动步骤

```bash
# 1. （可选）复制环境变量模板并按需修改密码/密钥；不创建 .env 也可直接使用演示默认值启动
cp .env.example .env

# 2. 构建并后台启动全部服务
docker compose up -d
```

- 首次启动时，`api` 容器会在 `mysql` 健康检查通过后自动执行 EF Core 数据库迁移，并幂等初始化默认角色与管理员账号；`simulator` 随后自动从 `api` 拉取布局并开启监听。
- `simulator` 容器默认将设备运行态（位置、电量、载货、轿厢绑定、充电与故障状态）原子持久化到命名卷 `simulator_state`（`/app/state/simulator-state.json`），执行 `docker compose restart simulator` 或 `docker compose down && docker compose up -d` 后自动恢复。
- 浏览器访问：**`http://localhost:8080`**（可通过 `.env` 中的 `WEB_PORT` 修改端口）。
- 健康检查地址：**`http://localhost:8080/health`**。
- 默认管理员账号：**`admin`** / **`Admin@123`**（角色：`Admin`）。

> **安全提示**：生产部署请务必在 `.env` 中替换 `MYSQL_ROOT_PASSWORD`、`MYSQL_PASSWORD`、`JWT_SIGNING_KEY`（至少 32 字节随机强密钥）与 `SIMULATOR_API_KEY`，且切勿将 `.env` 提交至版本库。

### 5.2 常用运维命令

```bash
# 查看各服务运行状态与健康状态
docker compose ps

# 实时跟踪后端与设备模拟器日志
docker compose logs -f api simulator

# 模拟设备模拟器意外断线（验证 WCS 9 秒心跳超时离线判定与断线重连）
docker compose stop simulator
# 观察大屏设备离线后，重新拉起模拟器验证自动恢复连接与状态重建
docker compose start simulator

# 重启模拟器（或执行 docker compose down && docker compose up -d 重建容器），设备运行态将从 simulator_state 卷自动恢复
docker compose restart simulator

# 停止并清理全部容器与持久化数据卷（同步清理 mysql_data 与 simulator_state 卷，将数据库与全部设备状态彻底重置为初始默认状态）
docker compose down -v
```

---

## 6. 本地开发运行指南

### 6.1 环境要求

- **.NET SDK**：`10.0.x`
- **Node.js / npm**：`Node 18.15+` / `npm 9.5+`（CI 锁定 Node 18）
- **MySQL**：`8.0.x`（本地安装或独立容器均可）

### 6.2 准备 MySQL 数据库

创建 `wcsdemo` 数据库与开发账号（或直接通过环境变量覆盖连接串）：

```sql
CREATE DATABASE IF NOT EXISTS wcsdemo
  CHARACTER SET utf8mb4
  COLLATE utf8mb4_unicode_ci;
```

仓库内 `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json` 保留了开发占位连接串（`server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs`）。本地开发建议通过环境变量或 `dotnet user-secrets` 覆盖真实凭据，切勿修改并提交真实密码：

```powershell
# PowerShell 示例（设置当前终端数据库连接串）
$env:ConnectionStrings__WcsDatabase = "server=localhost;port=3306;database=wcsdemo;user=root;password=<你的本地密码>"
```

### 6.3 启动后端 WebApi

```powershell
# 在仓库根目录执行，默认监听 http://localhost:5294（启动时自动执行 EF Core 迁移并种子化 admin / Admin@123）
dotnet run --project WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj --launch-profile http
```

- 开发环境下自动暴露 OpenAPI 文档端点，日志同时输出到控制台与 `WcsDemoSolution/src/WcsDemoWebApi/logs/wcs-YYYYMMDD.log`。
- `WcsDemoWebApi` 的 WCS 调度引擎默认连接 `127.0.0.1` 上由布局定义的设备端口（如穿梭车 `5101+`、输送线 `5201`、提升机 `5301/5302`）。

### 6.4 启动独立设备模拟器（`File` / `Api` 模式切换）

`WcsDemo.DeviceSimulator` 支持两种布局来源，均实现统一的 `ILayoutSource` 接口：

- **`File` 模式（默认，适合离线联调或单进程调试）**：读取 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/layout.json`。
  ```powershell
  dotnet run --project WcsDemoSolution/src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj
  ```
- **`Api` 模式（推荐，与 WebApi 联动并支持发布布局后 5 秒轮询热重载）**：
  ```powershell
  $env:Simulator__Layout__Type = "Api"
  $env:Simulator__Layout__EndpointUrl = "http://localhost:5294/api/v1/layouts/simulator"
  # 若 WebApi 配置了 SimulatorAuth__ApiKey，此处同步设置对应密钥
  $env:Simulator__Layout__ApiKey = ""
  dotnet run --project WcsDemoSolution/src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj
  ```

### 6.5 启动前端开发服务器

```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web
npm ci
npm run dev
```

- 前端开发服务监听 **`http://localhost:5173`**。
- `vite.config.ts` 已配置反向代理：将 `/api` 与 `/hubs`（开启 `ws: true` 支持 SignalR WebSocket）自动转发至环境变量 `VITE_API_TARGET`（默认 **`http://localhost:5294`**）。若后端端口不同，可设置 `$env:VITE_API_TARGET = "http://localhost:<端口>"` 后再启动。

---

## 7. 完整功能演示脚本

以下 8 步严格对齐系统设计文档，完整呈现从数字孪生建模到多车避碰、自动清障、充放电及异常恢复的全流程：

1. **空仓大屏巡检**
   - 使用 `admin` / `Admin@123` 登录系统，进入「实时监控大屏」与「仪表盘」，确认初始空仓状态、库位统计与在线设备面板。
2. **2D 网格建模发布与模拟器热重载**
   - 进入「仓库建模器」，使用画布绘制库位格、过道格及其四向联通关系（内置实时双向对称校验），部署 2–4 台四向穿梭车（可配置各自初始电量与端口）、2 台提升机、1 条多段输送线，以及每层 1 个充电桩和若干缓冲位。
   - 点击「发布布局」生成新版本与库位主数据；观察 `DeviceSimulator` 自动检测版本变化完成热重载，监控大屏实时刷新网格与设备上线状态。
3. **入库下单与多车避碰**
   - 在「库存查询 → 物料主数据」页签中维护 SKU（或在「入库单管理」新建弹窗中点击“快捷新建物料”），连续创建并收货确认多张「入库单」。
   - 切回「实时监控大屏」（可开启“预约路径”调试层），观察货物沿 `输送线 → 提升机 → 四向穿梭车` 入库；多车同层作业相遇时，通过 2 格前瞻空间预约与相向禁止规则自动等待并安全错车。
4. **同层 / 跨层移库**
   - 进入「移库单管理」，选取已有库存容器创建同层跨排或跨层移库单。
   - 观察穿梭车取货、原子预留提升机轿厢与目标层井道口完成换层、放货落位，并在「库存查询」中核对容器新库位与移库流水。
5. **盲巷阻挡自动清障与 LIFO 恢复**
   - 在同一巷道纵深位置预置两列阻挡货位，针对被挡深位库位发起出库或入库任务。
   - 进入「任务中心」与「实时监控大屏」，观察系统自动生成高优先级**清障移库任务**将阻挡货由近及远移入同层缓冲位 → 执行原父任务 → 按 **LIFO 顺序**自动生成**恢复移库任务**将阻挡货归位并清空缓冲位暂存，全程可在父任务时间线追溯。
6. **低电量自动充电与充满离桩**
   - 在建模时为某台穿梭车设置接近阈值的初始电量（或在「设备管理 → 充电策略 / 仿真参数」中调高耗电速率与低电量阈值）。
   - 观察车辆在电量低于 `20%` 时完成当前任务后自动驶入本层充电桩进入 `Charging` 状态；电量回升至 `90%` 后停止充电并由 WCS 自动下发**充满离桩**指令驶回待命位/缓冲位。
7. **故障注入、告警与清故障重发**
   - 在「设备管理 → 仿真与调度参数」中启用故障注入（如指定下次任务必故障），下发新任务。
   - 观察设备进入 `Fault` 状态、任务置为 `Failed` 并推送 `TaskFailed` 告警与操作日志；在设备页点击「清故障」（下发 `ClearFault` 复位），随后在任务中心对失败任务点击「重新下发」（退回 `Queued`）直至成功完成。
8. **通道占用超时改道（可选）**
   - 人为制造关键过道被长期占用（例如车辆停靠充电或并发任务占用必经通道）并等待超过配置阈值（默认 `60s`，可在仿真参数中调小便于演示）。
   - 观察等待车辆触发超时改道：释放未用预约、叠加当前占用重新 BFS 寻路并绕行，同时在任务事件时间线记录 `TaskWaiting` 与 `TaskRerouted` 事件。

---

## 8. 核心 REST API 与 SignalR 事件速查

全部业务接口统一采用 `/api/v1/...` 版本化前缀、camelCase JSON 序列化与枚举字符串化，异常统一返回 RFC 7807 `ProblemDetails`。

### 8.1 REST API 端点分组

| 分组 | 路由前缀 | 核心端点 |
|---|---|---|
| **认证鉴权** | `/api/v1/auth` | `POST /login`（签发 JWT）、`GET /me`（当前用户信息与角色） |
| **仓库建模** | `/api/v1/layouts` | `GET /current`、`GET /versions`、`GET /versions/{version}`、`POST /publish`、`POST /rollback/{version}`、`GET /simulator`（模拟器拉取，支持 `X-Simulator-Key`） |
| **物料与库位** | `/api/v1/items`<br>`/api/v1/locations` | 物料 `GET / POST / GET /{id} / PUT /{id}`；<br>库位 `GET / GET /{id} / POST /{id}/enable / POST /{id}/disable` |
| **库存与流水** | `/api/v1/inventory` | `GET /containers`、`GET /containers/{id}`、`GET /transactions`（入库/出库/移库/清障/恢复流水） |
| **WMS 单据** | `/api/v1/inbound-orders`<br>`/api/v1/outbound-orders`<br>`/api/v1/move-orders` | 入库单：`GET / POST / GET /{orderNo} / POST /{orderNo}/receive / POST /{orderNo}/cancel`；<br>出库单：`GET / POST / GET /{orderNo} / POST /{orderNo}/allocate / POST /{orderNo}/pick / POST /{orderNo}/cancel`；<br>移库单：`GET / POST / GET /{orderNo}` |
| **WCS 任务** | `/api/v1/tasks` | `GET`（分页筛选）、`GET /{taskNo}`、`GET /{id}/steps`、`GET /{id}/events`（时间线）、`POST /{id}/requeue`（失败重发） |
| **设备与配置** | `/api/v1/devices`<br>`/api/v1/settings` | 设备：`GET`、`GET /reservations`（实时空间预约快照）、`GET /{deviceId}`、`POST /{deviceId}/clear-fault`、`POST /{deviceId}/query-status`；<br>配置：`GET /charging-policies`、`PUT /charging-policy`、`PUT /charging-policies/{deviceId}`、`GET /simulation`、`PUT /simulation` |
| **系统与健康** | `/api/v1/users`<br>`/api/v1/roles`<br>`/api/v1/operation-logs`<br>`/health` | 用户管理（`GET / POST / PUT /{id} / PUT /{id}/roles / PUT /{id}/password`）、角色列表、操作审计日志、`/health`（匿名健康检查） |

### 8.2 SignalR 实时推送事件（`/hubs/monitor`）

客户端连接 `/hubs/monitor`（通过 Query 参数 `access_token=<JWT>` 鉴权，需 `Viewer` 及以上角色），服务端通过强类型 `IMonitorHubClient` 广播以下 **8 类实时事件**：

| 事件名 | 说明 |
|---|---|
| `DeviceStatusChanged` | 设备状态、实时坐标（排/列/层）、电量、充电状态、载货标识及是否在轿厢变化 |
| `TaskProgress` | 任务执行进度与子步骤状态推进 |
| `TaskCompleted` | 任务完成通知（驱动前端刷新大屏、单据与库存） |
| `TaskFailed` | 任务失败与故障码实时告警 |
| `LayoutPublished` | 新版仓库布局发布或回滚广播 |
| `TaskWaiting` | 车辆因路径或资源预约冲突进入等待状态 |
| `TaskRerouted` | 车辆等待超时后自动 BFS 改道成功及改道次数通知 |
| `RelocationCreated` | 载货不可达触发自动清障移库或父任务完成后生成 LIFO 恢复任务通知 |

---

## 9. 自动化测试与 CI

### 9.1 测试覆盖统计

| 模块 | 测试工程 / 框架 | 用例数 | 覆盖重点 |
|---|---|---:|---|
| 通信契约 | `WcsDemo.Contracts.Tests` (xUnit) | 30 | 4 字节大端帧编解码、粘包/半包边界、单帧 1 MB 上限、JSON 枚举规则 |
| 领域模型 | `WcsDemo.Domain.Tests` (xUnit) | 144 | 网格模型、四向联通、单据/任务状态机、电量与业务约束 |
| 基础设施 | `WcsDemo.Infrastructure.Tests` (xUnit) | 40 + 4 MySQL | EF Core 模型约束、迁移一致性（无悬空变更）、仓储实现 + 4 个真实 MySQL 8 集成测试 |
| WMS 业务 | `WcsDemo.Wms.Tests` (xUnit) | 69 | 库位分配策略、出入库与移库编排、载货可达性校验、清障与 LIFO 恢复 |
| WCS 调度 | `WcsDemo.Wcs.Tests` (xUnit) | 40 | BFS 寻路、2 格前瞻预约、相向禁止、超时改道、多提升机预留、断线恢复与快照保护 |
| Web API | `WcsDemoWebApi.Tests` (xUnit) | 34 | `WebApplicationFactory` 全链路接口、JWT/RBAC 鉴权、SignalR 推送、Docker/Nginx 配置一致性 |
| 设备模拟器 | `WcsDemo.DeviceSimulator.Tests` (xUnit) | 103 | 三类设备物理模型、电量/充放电、故障注入、热重载与真实 TCP 回环通信 |
| **后端合计** | **7 个测试项目** | **460 离线 / 464 含 MySQL** | — |
| **前端工程** | **`WcsDemo.Web` (Vitest + Vue Test Utils)** | **30 文件 / 130 用例** | 路由守卫、Pinia Store、Konva 画布渲染与几何、布局校验、核心业务视图与角色显隐 |
| **项目总计** | **前后端全量** | **590 离线 / 594 全量** | — |

### 9.2 本地运行命令

**后端全量编译与测试**：

```powershell
# 编译并运行全部 7 个后端测试项目（Windows 沙箱环境建议附加 -p:UseSharedCompilation=false -m:1）
dotnet build WcsDemoSolution/WcsDemoSolution.slnx
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build }
```

**触发真实 MySQL 8 集成测试（`Category=MySqlIntegration`）**：

`WcsDemo.Infrastructure.Tests` 内含 4 个真实 MySQL 8 集成测试（迁移与种子幂等性、工作单元事务回滚、外键约束、库位唯一索引约束）。触发优先级如下：

1. **指定已有 MySQL 8 实例（推荐，CI 同款方式）**：设置环境变量 `WCS_TEST_MYSQL_CONNECTION`（需具备 `CREATE DATABASE` / `DROP DATABASE` 权限，Fixture 会为测试类自动创建并清理独立隔离库）：
   ```powershell
   $env:WCS_TEST_MYSQL_CONNECTION = "server=127.0.0.1;port=3306;user=root;password=<你的密码>;"
   dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --filter "Category=MySqlIntegration"
   ```
2. **本机已运行 Docker Daemon**：无需配置环境变量，运行测试时自动通过 `Testcontainers.MySql` 拉起 `mysql:8.0.36` 临时容器执行并销毁。
3. **无 MySQL 且无 Docker 的离线环境**：4 个用例自动显式标记为 `Skipped`，其余 460 个后端用例全部运行通过。

**前端全量类型检查、代码规范、单元测试与生产构建**：

```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web
npm run typecheck
if ($LASTEXITCODE -eq 0) { npm run lint }
if ($LASTEXITCODE -eq 0) { npm run test:run }
if ($LASTEXITCODE -eq 0) { npm run build }
```

### 9.3 GitHub Actions CI 流水线

仓库配置了 [.github/workflows/ci.yml](.github/workflows/ci.yml)，在推送或 PR 到 `main` 分支时自动运行 3 个阶段：

1. **`backend`**：拉起 `mysql:8.0.36` 服务容器 → `.NET 10` Release 构建 → 运行全量后端测试 → 单独校验 `Category=MySqlIntegration` 真实 MySQL 集成测试执行通过。
2. **`frontend`**：Node 18 环境下执行 `npm ci` → `typecheck` → `lint` → `test:run` → `build`。
3. **`docker`**：在 `backend` 与 `frontend` 均通过后执行 `docker compose config -q` 语法校验与 `docker compose build` 全镜像构建校验。

---

## 10. 演进方向与开源协议

### 演进方向

当前版本以「模块化单体」平衡开发与演示复杂度；面向更大规模仓网与真实工业现场，系统已预留清晰的架构演进路径：

- **调度引擎服务化拆分**：将 `WcsDemo.Wcs` 从 WebApi 拆分为独立 Worker 服务，借助 Redis Stream / 消息队列解耦 WMS 下单与 WCS 调度执行，支持多仓分区水平扩展。
- **多设备并行调度与环路死锁检测**：在现有单循环串行派单 + 2 格前瞻预约 + 超时改道的基础上，演进为分区并行调度，并引入二维网格资源依赖图主动环检测。
- **3D 数字孪生可视化**：基于现有布局快照与 SignalR 实时坐标协议扩展 Three.js 3D 立库视图，与 2D 网格建模器共享同一数据源。
- **真实 PLC 驱动插件**：保留 `WcsDemo.Wcs` 上层编排与路径预约核心，以插件形式实现西门子 S7 / Modbus TCP / OPC UA 等真实工业协议驱动，平滑替换 TCP 设备模拟器。

### 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎学习、交流、二次开发与 Star 支持。
