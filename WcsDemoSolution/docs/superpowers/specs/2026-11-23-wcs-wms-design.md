# WCS + WMS 一体系统设计文档

- 日期：2026年11月23日
- 状态：待审阅
- 定位：开源项目，用于求职演示，兼顾生产级能力

## 1. 背景与目标

构建一个 WCS（仓库控制系统）+ WMS（仓库管理系统）一体的立库仓库管理项目。

- 不控制真实设备，设备以**独立进程模拟器**实现，通过 TCP 自定义协议通信
- 设备类型：穿梭车、输送线、提升机
- 仓库几何、设备数量与位置通过**前端 2D 画布建模器**配置
- 穿梭车具备**电量与充电策略**仿真
- 目标：完整跑通「画布局 → 发布 → 下单 → 设备执行 → 库存落账」全链路，同时具备 JWT 认证、结构化日志、健康检查、Docker 一键部署、CI 等生产级要素

成功标准：

1. `docker compose up -d` 后，浏览器打开即可完成建模、出入库下单与实时监控演示
2. 设备模拟器与 WCS 之间只有 TCP 协议依赖，将来接真实 PLC 时 WCS 业务代码不变
3. 核心业务逻辑（协议编解码、库位分配、任务编排、电量与充电调度）有自动化测试覆盖

## 2. 技术选型

| 层 | 选型 | 备注 |
|---|---|---|
| 后端 | .NET 10 / ASP.NET Core Web API | 模块化单体 |
| 前端 | Vue 3 + Vite + TypeScript | 前后端分离 |
| UI / 状态 | Element Plus + Pinia + Vue Router + Axios | |
| 画布 | Konva.js（2D 网格画布） | 建模器与监控大屏复用渲染 |
| 图表 | ECharts | 仪表盘 |
| 实时推送 | SignalR（`@microsoft/signalr` 客户端） | |
| 数据库 | MySQL 8 + EF Core（Pomelo 提供程序） | 复杂报表查询可补 Dapper |
| 认证 | ASP.NET Core Identity + JWT Bearer | 角色：Admin / Operator / Viewer |
| 日志 | Serilog（控制台 + 滚动文件） | |
| 测试 | xUnit + WebApplicationFactory + Testcontainers(MySQL) | 前端 Vitest |
| 部署 | Docker Compose + Nginx + GitHub Actions | |

## 3. 总体架构

```
┌─────────────────┐     HTTP REST + SignalR      ┌──────────────────────────────┐
│  Vue 3 前端      │ ◄──────────────────────────► │  WcsDemoWebApi（1 个后端进程）  │
│  Vite + Nginx    │                              │  ├─ Wms 模块                   │
└─────────────────┘                              │  ├─ Wcs 模块（引擎常驻）        │
                                                 │  └─ Devices 驱动层              │
                                                 └──────────────┬───────────────┘
                                                                │ TCP 自定义协议（JSON + 长度前缀）
                                                 ┌──────────────▼───────────────┐
                                                 │  WcsDemo.DeviceSimulator      │
                                                 │  穿梭车 / 输送线 / 提升机 / 充电桩 │
                                                 └──────────────────────────────┘
```

架构决策：采用**方案 A 模块化单体**。API 与调度引擎同一进程，按 WMS / WCS / Devices 模块隔离；将来可演进为引擎独立 Worker 进程（记录于「演进方向」）。

### 解决方案目录

```
WcsDemoSolution/
├── WcsDemoSolution.slnx
├── src/
│   ├── WcsDemo.Contracts/          # 纯契约：TCP 协议 DTO、枚举、编解码（零依赖）
│   ├── WcsDemo.Domain/             # 领域实体、状态机、仓储接口（零依赖）
│   ├── WcsDemo.Infrastructure/     # EF Core DbContext、仓储实现、迁移（依赖 Domain）
│   ├── WcsDemo.Wms/                # WMS 业务（依赖 Domain）
│   ├── WcsDemo.Wcs/                # WCS 引擎与设备驱动（依赖 Domain + Contracts）
│   ├── WcsDemoWebApi/              # 宿主：Controllers、SignalR Hub、认证、DI（依赖以上全部）
│   ├── WcsDemo.DeviceSimulator/    # 设备模拟器进程（依赖 Contracts）
│   └── WcsDemo.Web/                # Vue 3 工程（替换原 WcsDemoWeb 的 MVC 模板内容）
├── tests/
│   ├── WcsDemo.Contracts.Tests/    # 协议编解码、粘包/半包边界
│   ├── WcsDemo.Wms.Tests/
│   ├── WcsDemo.Wcs.Tests/
│   └── WcsDemoWebApi.Tests/
├── docs/superpowers/specs/
├── docker/                         # 各服务 Dockerfile、mysql init.sql
├── docker-compose.yml
└── README.md
```

### 依赖方向

```
WcsDemoWebApi ──► Wms, Wcs, Infrastructure
Infrastructure ──► Domain
Wms ──► Domain
Wcs ──► Domain + Contracts
DeviceSimulator ──► Contracts
Domain / Contracts ──► （零依赖）
```

依赖只指向内侧。WCS 通过 Domain 中的仓储接口访问数据库，不依赖 EF Core。模拟器只依赖契约；接真实 PLC 时仅替换 WCS 侧驱动实现。

## 4. 后端模块设计

### 4.1 WMS 模块

| 服务 | 职责 |
|---|---|
| `InboundService` | 入库单收货、生成上架任务 |
| `OutboundService` | 出库单分配库存、生成下架任务 |
| `InventoryService` | 库存查询、锁定/扣减、库存流水 |
| `LocationService` | 库位状态维护、库位分配 |

- 库位分配采用策略模式 `ILocationAllocationStrategy`，默认策略：同 SKU 就近合并 + 空库位按排/列/层顺序分配
- 单据状态机：
  - 入库单：`Created → Receiving → Completed / Cancelled`
  - 出库单：`Created → Allocated → Picking → Completed / Cancelled`
- WMS 不下发设备指令，只生成 WCS 任务单（`Queued`）

### 4.2 WCS 模块

```
任务编排层  TransferTaskOrchestrator   # 入库/出库指令拆解为设备子任务序列
    ▲
调度引擎    WcsEngine : BackgroundService   # 取任务→检查设备→逐步下发→推进状态
    ▲
设备驱动层  DeviceClientManager             # 每类设备一个 TCP 连接：心跳/重连/超时/关联
```

**任务拆解示例**（入库：站台 → 库位 R2-C05-L03）：

1. 输送线：站台 → 提升机入口
2. 提升机：1 层 → 3 层
3. 穿梭车（第 2 排）：提机口取货 → 移动到 C5 列 → 放到 L3 层

每一步为一个 `TaskStep`，设备完成上报后推进下一步；任一步超时或故障则任务 `Failed` 并记录故障码。

**并发模型（有意简化）：**

- 每个设备连接一个独立异步读循环，设备上报进入 `Channel<DeviceMessage>` 队列
- `WcsEngine` 单调度循环串行执行，避免多任务抢同一设备；任务按优先级 + 先来先服务排队
- 设备状态存内存 `DeviceStateStore`（定期快照落库），变化经 SignalR 推送前端

### 4.3 WMS 与 WCS 边界

```
WMS 完成单据校验/分配 ──写入──► WCS 任务单（TransferTasks，Queued）
                                      │
WCS 引擎执行设备任务 ◄────────────────┘
        │ 完成后回调领域事件（进程内）
        ▼
WMS 更新库存/单据状态、记录库存流水
```

通过 Domain 层的任务实体 + 领域事件解耦；WMS 不直接引用 WCS 类库，由 WebApi 组装。

## 5. TCP 协议与设备模拟器

### 5.1 帧格式

**4 字节大端长度前缀 + UTF-8 JSON 信封**（解决粘包/半包，可抓包调试）。

```json
{
  "protocolVersion": 1,
  "messageId": "b3f1c2...",
  "correlationId": "step-0007",
  "deviceId": "SHUTTLE-01",
  "messageType": "TaskRequest",
  "timestamp": "2026-11-23T10:00:00+00:00",
  "payload": {
    "command": "Store",
    "args": { "column": 5, "layer": 3 }
  }
}
```

### 5.2 消息类型与交互时序

| 方向 | 消息 | 说明 |
|---|---|---|
| WCS → 设备 | `TaskRequest` | 下发子任务 |
| 设备 → WCS | `TaskAccepted` | 受理任务 |
| 设备 → WCS | `TaskCompleted` / `TaskFailed` | 执行结果（失败带故障码） |
| 设备 → WCS | `StatusReport` | 状态变化时主动上报（含电量、坐标） |
| 双向 | `Heartbeat` | 每 3 秒；9 秒未收到判掉线并自动重连 |
| WCS → 设备 | `ClearFault` | 清故障复位 |

子任务生命周期：`TaskRequest → TaskAccepted → (StatusReport...) → TaskCompleted`，按 `correlationId` 关联；超时（默认 30 秒，可配）判失败。

### 5.3 端口规划（配置化）

| 端口段 | 设备类型 | 默认分配 |
|---|---|---|
| 5101+ | 穿梭车 `SHUTTLE-xx` | 2 台（每排 1 台，5101、5102） |
| 5201+ | 输送线 `CONVEYOR-xx` | 1 条（6 段，5201） |
| 5301+ | 提升机 `LIFT-xx` | 1 台（5301） |

一台设备一个连接（每台设备独立端口），与真实设备一机一端口一致。端口在布局中按设备配置，布局校验要求全局唯一；WCS 驱动（阶段 5）按端口建立连接，消息按 `Envelope.DeviceId` 路由到设备。

充电桩不是独立通信设备，不监听端口；穿梭车停靠充电桩后的电量变化由穿梭车 `StatusReport` 上报。

### 5.4 设备任务模型

| 设备 | 状态 | 任务命令 | 模拟耗时模型 |
|---|---|---|---|
| 输送线 | 各段占用位图 | `Transfer(from, to)` | 段数 × 每段耗时（默认 1.5s） |
| 提升机 | 当前层、载货与否 | `MoveTo(layer)` | 层差 × 每层耗时（默认 4s） |
| 穿梭车 | 当前列/货叉层、电量 | `Fetch(c, l)` / `Store(c, l)` / `MoveTo(c, l)` | 移动距离 + 叉取耗时 |

设备状态机：`Idle → Busy → Idle`；异常进入 `Fault`（需 `ClearFault` 复位）。

### 5.5 穿梭车电量与充电

- 仅穿梭车有电量（0-100%）；输送线、提升机为固定接电
- 耗电：每移动单位距离消耗（默认 0.2%/格）+ 叉取固定消耗
- 充电：停靠充电桩时按速率恢复（默认 0.5%/秒），达到目标电量后停止充电；模拟器不模拟离桩位移，位置保持在桩位（阶段 2 裁决 8）
- 初始电量可在建模时逐台配置

**充电策略**（`ChargingPolicies` 全局默认策略，预留每车覆写字段）：

| 参数 | 默认值 | 含义 |
|---|---|---|
| `LowBatteryThreshold` | 20% | 低于此值：完成手头任务后自动去充电 |
| `CriticalBatteryThreshold` | 10% | 低于此值：不接新任务 |
| `TargetChargeLevel` | 90% | 充到此电量停止充电、恢复接单（位置保持在桩位） |
| `AllowChargeDuringTask` | false | 是否允许任务中途去充电 |
| `ChargeTaskPriority` | 高 | 充电任务调度优先级 |

调度规则：派单前检查目标穿梭车电量 ≥ 低电量阈值，否则跳过；全排车均低电量时任务等待并推送告警；低电量空闲车由引擎生成内部充电任务（不关联 WMS 单据）。

**充电桩**：独立实体，**每层只有 1 个**（默认 5 层 = 5 个），位于各层巷道端头的公共区域，各排穿梭车均可对接。建模画布可拖拽调整。充电流程：移动到桩位 → 状态 `Charging` → 电量回升 → 达到目标电量后停止充电、状态回 `Idle`、停在桩位（阶段 2 裁决 8）。

### 5.6 模拟器特性

- **故障注入**：随机故障概率（默认 1%，可配） + 「指定第 N 次任务必故障」，用于演示失败处理
- **断线模拟**：`docker stop simulator` 演示重连；重启后设备状态归零
- **配置来源**：启动时拉取布局与仿真参数（`simulation` 节）；之后每 5 秒轮询版本号，发布新布局后自动热重载（有运行中任务时等待空闲）；阶段 2 由本地 JSON 文件提供（`FileLayoutSource`），阶段 4 改为 API 拉取，接口 `ILayoutSource` 不变
- **可观测**：控制台逐条打印收发的报文

### 5.7 契约项目结构

```
WcsDemo.Contracts/
├── Protocol/
│   ├── Envelope.cs
│   ├── MessageType.cs
│   ├── ProtocolJson.cs      # 统一 JSON 选项（camelCase、枚举 PascalCase、拒绝整数）
│   ├── Messages/            # 各 Payload DTO
│   └── LengthPrefixCodec.cs # 编解码（粘包/半包处理，单帧上限 1 MB）
└── Devices/
    ├── Enums.cs             # DeviceType / DeviceState / ChargingState
    ├── DeviceStatus.cs      # 状态快照（含电量、坐标、充电状态）
    └── Position.cs          # 排/列/层
```

## 6. 仓库建模模块（数字孪生）

### 6.1 数据流

```
前端建模器画布 ──保存──► /api/v1/layouts ──► DB（布局主数据 + 版本号）
                                                │
                    ┌───────────────────────────┴──────────────┐
                    ▼                                          ▼
          WCS 设备驱动层                              DeviceSimulator
   按布局实例化连接与编排                          启动/版本变化时拉取并热重载
```

- 布局为系统主数据；WCS 的设备清单、端口、穿梭车↔排对应关系、提升机可达层均由布局驱动
- `Locations` 库位按布局自动生成
- 约束：有库存或运行中任务时禁止发布新布局（空仓才可改）

### 6.2 画布建模器（2D）

- 网格画布（Konva.js），设备面板可拖拽：穿梭车、提升机、输送线、充电桩
- 货架按排绘制（一排是一个「列 × 层」的二维区域），吸附网格
- 选中设备后属性面板精确微调（编号、初始电量、端口等）
- 建模器与实时监控大屏**复用同一套渲染组件**：建模时为空货架 + 设备图标，运行时叠加库位占用色块、设备动画与电量环

### 6.3 数据模型

| 表 | 关键字段 |
|---|---|
| `Warehouses` | 名称、排数/列数/层数、当前版本号 |
| `Racks` | 排号、起始坐标 |
| `DeviceInstances` | 类型、编号、所在排/坐标、端口、初始电量 |
| `LayoutVersions` | 快照 JSON、版本号、发布时间（可回滚） |
| `ChargingStations` | 桩编号、所在层、列位置（每层 1 个） |
| `ChargingPolicies` | 低/紧急电量阈值、目标电量、充电优先级等（全局默认，预留每车覆写） |
| `SimulationSettings` | 耗时（每格/叉取/每段/每层）、耗电（每格/叉取）、充电速率、目标电量、上报间隔、故障注入（全局默认，可随布局版本发布） |

## 7. 业务流程与数据模型

### 7.1 入库

```
创建入库单(Created) → 收货确认(Receiving) → 分配空库位并锁定
   → 生成 WCS 任务（输送线 → 提升机 → 穿梭车）
   → 执行完成回调 → 库存落账、库位占用、写流水 → 单据完成(Completed)
```

### 7.2 出库

```
创建出库单(Created) → 按 SKU 分配库存并锁定(Allocated)
   → 确定出库库位 → 生成 WCS 任务（穿梭车 → 提升机 → 输送线）
   → 执行完成回调 → 库存扣减、库位释放、写流水 → 单据完成(Completed)
```

### 7.3 任务状态机

```
TransferTask:  Queued ──► Executing ──► Completed
                              │
                              └──► Failed ──(人工清障后重新下发)──► Queued

TaskStep:  Pending ──► Dispatching ──► Accepted ──► Running ──► Completed
                                                        └──► Failed / TimedOut
```

失败处理：设备故障或超时 → 子任务失败 → 任务失败并记录故障码 → 前端告警 + 操作日志 → 清障（`ClearFault`）后「重新下发」退回 `Queued`。

### 7.4 数据表

**WMS 域**

| 表 | 关键字段 |
|---|---|
| `Items` | SKU、名称、规格 |
| `Locations` | 库位编码（R1-C05-L03）、排/列/层、状态：空闲/占用/锁定/禁用 |
| `Containers` | 托盘/料箱条码、SKU、数量、所在库位、状态 |
| `InboundOrders` / `InboundOrderLines` | 单号、状态、明细 |
| `OutboundOrders` / `OutboundOrderLines` | 单号、状态、明细 |
| `InventoryTransactions` | 类型、SKU、数量、库位、时间 |

**WCS 域**

| 表 | 关键字段 |
|---|---|
| `TransferTasks` | 任务号、类型、优先级、状态、源/目标、关联单据号 |
| `TaskSteps` | 所属任务、设备编号、命令、参数 JSON、状态、开始/结束时间、故障码 |
| `DeviceStateSnapshots` | 设备号、状态、电量、坐标、心跳时间 |

**系统域**：Identity 用户/角色表、`OperationLogs`（操作审计）。

**库存以「容器（托盘）」为最小单位**：一个库位最多一个容器，库存挂在容器上。

## 8. 前端设计

### 8.1 页面结构

| 分组 | 页面 |
|---|---|
| 概览 | 登录页、仪表盘（库位占用率、今日出入库、任务统计、设备状态） |
| 仓库 | 仓库建模器（画布）、实时监控大屏（复用渲染 + 动画 + 库位色块） |
| 业务 | 入库单管理、出库单管理、库存查询（容器/流水） |
| 作业 | 任务中心（列表/详情/失败重发）、设备管理（状态、电量、坐标、清故障、充电策略配置） |
| 系统 | 用户管理、角色权限、操作日志 |

### 8.2 目录约定

`src/api`（按模块）、`src/stores`（认证/设备状态/布局）、`src/views`、`src/components`（`warehouse-canvas` 两处复用）、`src/composables`（`useRealtime`、`useAuth`）、`src/types`（可由 OpenAPI 生成）。

### 8.3 实时推送

- Hub 端点 `/hubs/monitor`，`useRealtime` 封装自动重连
- 事件：`DeviceStatusChanged`（含电量/坐标）、`TaskProgress`、`TaskCompleted/Failed`、`LayoutPublished`

### 8.4 设备管理页

- 穿梭车卡片：状态徽标、电量进度条、实时坐标（如 `R1-C03-L2`）、充电状态
- 「充电策略」配置弹窗（全局策略）
- 「仿真参数」配置弹窗：分组展示移动耗时、耗电、充电、故障注入，保存后发布新布局版本，模拟器热重载
- 监控大屏：穿梭车电量环、充电桩充电动画、低电量告警高亮

## 9. 非功能设计

| 方面 | 方案 |
|---|---|
| 认证授权 | ASP.NET Core Identity + JWT Bearer；角色 Admin / Operator / Viewer，策略授权 |
| 前端权限 | 路由守卫 + Axios 拦截器（401 登出、403 提示） |
| API 规范 | 版本化 `/api/v1/...`、统一响应包装、全局异常中间件（ProblemDetails）、Swagger/Scalar |
| 日志 | Serilog（控制台 + 滚动文件），请求日志、设备报文日志、操作审计 |
| 可观测 | `/health` 健康检查（MySQL、模拟器连接状态） |
| 测试 | 后端 xUnit + WebApplicationFactory + Testcontainers(MySQL)；重点覆盖协议编解码、库位分配、任务状态机、充电调度；前端 Vitest |
| 部署 | Docker Compose：`mysql`、`api`、`web`(Nginx 反代 `/api` 与 `/hubs` WebSocket)、`simulator`；启动自动执行 EF 迁移 |
| CI | GitHub Actions：后端 build + test、前端 lint + build |
| 开源配套 | MIT 许可证、README（架构图、一键启动、演示 GIF）、ADR（可选） |

### 一键启动

```bash
docker compose up -d
# 前端 http://localhost:8080  账号 admin / Admin@123
# 进入「仓库建模器」画布绘制仓库 → 发布 → 创建入库单 → 大屏看设备动起来
```

## 10. 演示脚本

1. 打开大屏，展示空仓库布局
2. 进入建模器，绘制 2 排 × 10 列 × 5 层货架，拖入 2 台穿梭车（设置初始电量）、1 台提升机、输送线，调整每层 1 个充电桩的位置 → 发布 → 模拟器热重载
3. 创建入库单并收货 → 大屏观察货物沿 输送线 → 提升机 → 穿梭车 移动入库
4. 等待一台穿梭车电量低于阈值 → 观察自动充电任务
5. 打开故障注入（指定下次任务故障）→ 演示任务失败、告警、清障、重新下发
6. 创建出库单 → 观察出库反向流转与库存流水

## 11. 实施阶段建议（供实施计划参考）

1. 解决方案骨架重构（src/tests/docs 布局）+ Contracts 协议与编解码测试
2. 设备模拟器：三类设备 + 电量/充电 + 故障注入 + TCP 服务 + 布局拉取与热重载
3. Domain + Infrastructure + 数据库迁移
4. WMS 模块与 REST API + 认证
5. WCS 引擎、设备驱动、任务编排、SignalR
6. 前端脚手架 + 登录 + 仓库建模器画布
7. 前端业务页面 + 监控大屏 + 设备管理/充电策略
8. 测试补齐、Docker Compose、CI、README 与演示素材

## 12. 风险与演进方向

| 风险 | 缓解 |
|---|---|
| Pomelo 对 EF Core 10 的版本支持 | 开工前确认；若不支持，暂用 EF Core 9 + .NET 10（或切 PostgreSQL + Npgsql，官方跟进更快） |
| Konva 画布开发量 | 第一版只做网格 + 拖拽 + 属性面板；复杂交互后置 |
| 模拟器热重载与运行中任务并发 | 有运行中任务时延迟重载；布局发布限制在空仓状态 |
| Nginx 反代 SignalR WebSocket | 配置 `proxy_set_header Upgrade/Connection`，测试覆盖 |

**演进方向**（写入 README，不实现）：API 与调度引擎拆分为独立 Worker + Redis Stream；多设备并行调度；3D 可视化（Three.js）；对接真实 PLC 的驱动插件。
