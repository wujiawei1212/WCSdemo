# 项目进度与交接（Progress）

> 更新纪律：每个阶段收尾时更新本文件；新会话按「新会话启动清单」阅读。

## 阶段总览

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1 | 解决方案骨架 + 协议契约 | ✅ 完成（2026年11月23日，main `2ce6046`，已推送） |
| 2 | 设备模拟器（三类设备、电量/充电、故障注入、TCP 服务、布局拉取与热重载） | ✅ 完成（分支 `phase-2-device-simulator`，2026年11月24日；合并 `main` 后回填 hash） |
| 3 | Domain + Infrastructure + 数据库迁移 | ⬜ 下一步 |
| 4 | WMS 模块 + REST API + 认证 | ⬜ |
| 5 | WCS 引擎 + 设备驱动 + SignalR | ⬜ |
| 6 | 前端脚手架 + 登录 + 仓库建模器画布 | ⬜ |
| 7 | 前端业务页面 + 监控大屏 + 设备管理/充电策略 | ⬜ |
| 8 | 测试补齐 + Docker Compose + CI + README | ⬜ |

## 当前状态（2026年11月24日）

- 分支：`phase-2-device-simulator`（2026年11月24日；合并 `main` 后回填 hash）
- 阶段 2 交付：
  - **契约层加固**：信封必填字段校验、枚举拒绝整数值、截断帧抛 `EndOfStreamException`、`Encode(null)` 守卫、分片流读取测试
  - **设备模拟器**：穿梭车（电量与充电桩）、输送线、提升机三类状态机，固定 tick 推进的耗时/耗电模型，故障注入
  - **TCP 服务**：按设备端口监听（一机一端口），入站消息按 `DeviceId` 路由，状态与任务结果按端口广播，周期心跳；即时回执（TaskAccepted/TaskFailed、受理/清障后的 StatusReport）回给入站会话，Tick 产生的状态/结果按端口广播，一机一连接下二者等价
  - **布局与仿真参数**：本地 JSON 布局 + `simulation` 节，按 `version` 每 5 秒轮询热重载，端口集合变化时重启监听（启动失败回滚旧布局）
  - **示例布局**：4 台设备（SHUTTLE-01=5101、SHUTTLE-02=5102、CONVEYOR-01=5201、LIFT-01=5301）
  - **测试**：Contracts 27 + DeviceSimulator 58 = 85 个用例全绿（含 4 个 loopback 端到端用例，其中 2 个覆盖布局热重载与端口冲突回滚）
- 阶段 2 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-24-wcs-wms-phase-2-device-simulator.md`
- 下一步：生成阶段 3（Domain + Infrastructure + 数据库迁移）实施计划

## 待办 / 已延后的技术债

- **阶段 5 执行前确认**：驱动的关联键统一使用 `CorrelationId`、每台设备独立连接
- **阶段 4**：仿真参数改为 API 下发并由设备管理页编辑；新增 `SimulationSettings` 表
- **阶段 4**：接入 `ApiLayoutSource` 时，把布局 null 归一化下沉到 `DeviceFactory`/`LayoutValidator`；并考虑给布局 DTO 的 `deviceType` 等关键字段加必填校验（缺失当前会默认 `Shuttle`）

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
7. **穿梭车层间移动**按 `TravelSecondsPerCell` 计（列差 + 层差）；电量在任务完成时一次性扣减。
8. **充电结束**：达到 `TargetChargeLevel` 后停止充电、`State` 回 `Idle`、`ChargingState` 置 `FullyCharged`，位置保持在桩位（不模拟离桩位移）。
9. **消息广播**：状态上报与任务结果只发给设备所在**端口**的所有已连接会话；心跳广播给全部会话。
10. **端口规划**：按类型分段（穿梭车 5101+、输送线 5201+、提升机 5301+），每台设备独立端口，布局校验要求端口唯一。WCS 驱动（阶段 5）按**端口**建立连接，消息按 `Envelope.DeviceId` 路由到设备，因此一台车一个连接，与真实设备一机一端口一致。

## 新会话启动清单

1. `CLAUDE.md`（自动加载，含项目定位、技术栈、约定）
2. 设计文档：`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（方案事实来源）
3. 本文件：确认当前阶段、待办与裁决
4. 当前阶段计划文件（阶段 3 计划生成后）→ 开始执行
