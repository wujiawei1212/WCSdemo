# 全仓业务代码高信噪比中文注释补齐设计规范

> **日期**：2026年12月16日  
> **状态**：待审阅  
> **覆盖范围**：`WcsDemoSolution/src` 全部 8 个业务模块（共 262 个有效业务源文件，不含单元测试、EF Core Migrations 及构建产物）+ `.agents/rules/code-comments.md` + 7 个后端 `.csproj` XML 文档输出配置

---

## 1. 背景与现状

经对 `WcsDemoSolution/src` 源码扫描统计，项目当前 263 个业务源文件、约 40,042 行代码中仅有 1,016 行注释（整体注释占比约 2.5%）：

| 模块 | 文件数 | 总行数 | 文档注释行 | 行内注释行 | 注释占比 |
| --- | ---: | ---: | ---: | ---: | ---: |
| `WcsDemo.Web` | 63 | 14,455 | 40 | 45 | 0.6% |
| `WcsDemo.Infrastructure` | 25 | 1,407 | 17 | 0 | 1.2% |
| `WcsDemo.Wms` | 20 | 5,072 | 73 | 39 | 2.2% |
| `WcsDemo.Wcs` | 23 | 10,282 | 179 | 140 | 3.1% |
| `WcsDemo.DeviceSimulator` | 39 | 3,703 | 154 | 18 | 4.6% |
| `WcsDemoWebApi` | 29 | 2,333 | 107 | 1 | 4.6% |
| `WcsDemo.Domain` | 53 | 2,482 | 153 | 0 | 6.2% |
| `WcsDemo.Contracts` | 11 | 308 | 49 | 1 | 16.2% |

核心调度引擎（`WcsDemo.Wcs`）、仓储编排（`WcsDemo.Wms`）、设备模拟状态机（`WcsDemo.DeviceSimulator`）以及前端 Konva 建模画布与大屏交互（`WcsDemo.Web`）存在大量复杂算法、状态机流转、并发锁序与边界防护逻辑，但缺乏说明“职责边界”和“为什么这样写”的高质量中文注释；同时后端 7 个 `.csproj` 均未开启 `GenerateDocumentationFile`，导致 IDE 悬浮文档与 .NET 10 `Microsoft.AspNetCore.OpenApi` 无法消费 XML 注释。

---

## 2. 目标与非目标

### 2.1 目标
1. **建立长期规则**：在 `.agents/rules/code-comments.md` 固化高信噪比中文注释规范，约束后续所有新增与修改代码。
2. **开启 XML 文档生成**：在 `WcsDemoSolution/src` 下 7 个后端 `.csproj` 中统一开启 `<GenerateDocumentationFile>true</GenerateDocumentationFile>` 并配置 `<NoWarn>$(NoWarn);1591</NoWarn>`，使 IDE 智能提示与 .NET 10 OpenAPI 自动读取 XML 注释，同时让编译器严格拦截错误 XML 标签（CS1570 / CS1572 / CS1573）。
3. **全仓系统性补齐**：按依赖由内向外分模块补齐 `WcsDemoSolution/src` 下全部 8 个模块的中文文档注释与关键“为什么”行内注释。
4. **零业务逻辑变更**：严格保证不改变任何执行逻辑、公开方法签名、JSON 序列化字段、数据库映射、状态机行为与前端交互。

### 2.2 非目标
- 不修改单元测试项目（`WcsDemoSolution/tests` 与 `*.spec.ts` / `*.test.ts`）。
- 不修改自动生成的 EF Core `Migrations/` 与 `ModelSnapshot` 文件。
- 不借机做代码重构、变量重命名、方法拆分或格式大规模重写（仅允许与新增注释直接相邻的必要空行/排版微调）。
- 不强制开启 CS1591 缺失文档警告（避免被迫给明显自解释的简单 DTO 属性或普通字段写低价值废话注释）。

---

## 3. 高信噪比中文注释规范

### 3.1 语言与术语
- 所有文档注释与行内注释统一使用**简体中文**。
- 行业缩写、协议名、算法名、框架名与代码标识符保留英文原文，如：`WCS`、`WMS`、`BFS`、`FIFO`、`LIFO`、`TCP`、`SignalR`、`JWT`、`DTO`、`EF Core`、`Konva`、`HoistAccess`、`WaitingPickup`。
- 注释必须 **100% 忠于当前代码事实**，严禁猜测未实现的功能或照搬旧文档中的过期行为。

### 3.2 C#（后端 7 模块）注释标准
1. **文档注释（`///` XML）**：
   - **必写**：所有 `public` 与跨文件协作的核心 `internal` 类型（类、结构体、记录、接口、枚举）、公开方法/扩展方法、接口方法、核心枚举值（尤其是业务状态、任务类型、故障/事件类型、格类型与方向枚举）。
   - **按需补充标签**：
     - 参数含义不直观、有单位/坐标系/空值约定或特殊取值（如 `0` 表示不限制）时，补充 `<param name="...">`。
     - 返回值有特殊语义（如 `null` 表示无可用资源、返回元组各元素含义）时，补充 `<returns>`。
     - 涉及线程安全假设、单循环调用约束、事务边界、锁顺序或状态机不变量时，补充 `<remarks>`。
   - **禁止灌水**：对名字已完全自解释的简单记录字段/自动属性（如 `Id`、`Name`、`CreatedAt`）或 `ToString()` 等常规样板无需强行逐个堆砌废话注释；但带业务约束、单位、坐标系或兼容字段（如 `BatchNo`、`IsLoaded` 与 `HasCargo` 的差异、可选向后兼容字段）必须注明。
2. **行内注释（`//`）**：
   - 仅解释 **Why（为什么）** 和 **非显而易见的不变量**：状态机跃迁前提、并发竞态与防死锁策略、锁获取/释放顺序、BFS 阻挡集合豁免理由、超时重试与防无限刷任务策略、北京时间 UTC+8 约定、历史数据向后兼容回溯等。
   - **禁止**复述代码的“翻译腔”注释（例如 `// 遍历列表`、`// 设置状态为 true`、`// 返回结果`）。

### 3.3 TypeScript / Vue 3（`WcsDemo.Web`）注释标准
1. **文档注释（`/** ... */` JSDoc）**：
   - **必写**：所有 `export` 的函数、Pinia Store（`useXxxStore` 及其主要 state 职责和 exported actions）、Composables、API 客户端模块及导出函数、核心领域/协议 TypeScript 类型与关键易混字段、画布几何与渲染核心函数。
   - **`.vue` 组件与页面**：在 `<script setup lang="ts">` 顶部用简洁多行注释说明页面/组件的核心职责、主要状态流与权限门禁；对 `defineProps` / `defineEmits` 中非直观属性及复杂渲染/交互/表单提交函数补齐 JSDoc 或关键“为什么”行内注释。
2. **行内注释（`//`）**：
   - 重点标注 Konva 坐标系/缩放锚点/抓手平移手势交互、SignalR 断线重连与状态跃迁去重、草稿快照撤销栈、布局导出/导入兼容 4 种 JSON 格式的识别规则、权限显隐与后端策略的对应关系。

### 3.4 零语义变更与合规审查清单
每个模块完成后必须通过四项门禁：
1. **编译零错误与零 XML 标签警告**：后端 `dotnet build -p:UseSharedCompilation=false -m:1` 必须 0 错误且无 `CS1570` / `CS1572` / `CS1573` 警告；前端 `npm run typecheck`、`npm run lint`、`npm run build` 全部通过。
2. **纯注释 Diff 核查**：除 Task 1 的 `.csproj` 与规则文件外，其余任务的 `git diff` 不得修改可执行语句、类型签名、条件分支、字面量或模板绑定。
3. **准确性与信噪比复核**：独立审查子代理抽检并核对注释与代码实现完全一致，剔除“复述代码”的低价值注释。
4. **全量测试回归**：全部 11 个 Task 完成后执行全量 950 个前后端测试（后端 765 + 前端 185）全部通过，并同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`。

---

## 4. 模块划分与执行顺序（11 个均衡 Task）

按依赖由内向外拆分，同时将超大单文件与超大前端工程拆分为均衡体量（单 Task 均控制在 ≤ 5,900 行以内，防止上下文压缩失真）：

| Task | 模块 / 范围 | 文件数 | 约略行数 | 核心注释重点 |
| :---: | --- | ---: | ---: | --- |
| 1 | `.agents/rules/code-comments.md` + 7 个后端 `.csproj` | 8 | 配置 | 固化全仓注释规范与 XML 文档编译配置 |
| 2 | `WcsDemo.Contracts` + `WcsDemo.Domain` | 64 | 2,790 | TCP 协议信封/消息、领域聚合根不变量、北京时间工具与仓储契约 |
| 3 | `WcsDemo.Infrastructure` | 25 | 1,407 | `DbContext`、EF Fluent API 索引与外键约束理由、仓储批量查询与工作单元 |
| 4 | `WcsDemo.DeviceSimulator` | 39 | 3,703 | 帧编解码、一机一端口服务器、三类设备状态机与互锁、持久化两阶段恢复 |
| 5 | `WcsDemo.Wms` | 20 | 5,072 | 网格图、布局校验发布、可达性与清障/LIFO 恢复、FIFO 出库与入出移库事务 |
| 6 | `WcsDemo.Wcs`（除 `WcsEngine.cs`） | 22 | 5,895 | 网格拓扑、BFS 寻路、分段空间预约与独占锁、提升机/电池/让道评估器与驱动 |
| 7 | `WcsDemo.Wcs/Engine/WcsEngine.cs` | 1 | 4,387 | 单调度循环架构、命令队列、阶段状态机、跨层切梯与冲突改道、载货防撞门禁、闲时补电抢占与重启恢复 |
| 8 | `WcsDemoWebApi` | 29 | 2,333 | REST 控制器（OpenAPI 消费）、SignalR Hub、JWT/API Key 鉴权与全局异常处理 |
| 9 | `WcsDemo.Web` 逻辑与画布引擎层（`.ts`） | 36 | 5,541 | API 客户端、Pinia Store、SignalR Composable、路由守卫、格式化/校验/导入导出与 Konva 渲染器 |
| 10 | `WcsDemo.Web` 可复用组件层（`App.vue` + `components/**/*.vue`） | 12 | 3,480 | Konva 画布组件、建模器属性检查器/工具栏/校验面板、设备参数与充电策略弹窗、任务详情抽屉 |
| 11 | `WcsDemo.Web` 页面视图层（`views/*.vue`） | 14 | 5,433 | 实时监控大屏、仓库建模器、仪表盘、入出移库单、在库容器、任务中心、设备与权限管理页 |

> 注：`WcsDemo.Web/src/env.d.ts`（仅 1 行 Vite 客户端类型引用）保持原样，不计入修改目标。
