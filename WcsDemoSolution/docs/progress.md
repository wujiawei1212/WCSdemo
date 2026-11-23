# 项目进度与交接（Progress）

> 更新纪律：每个阶段收尾时更新本文件；新会话按「新会话启动清单」阅读。

## 阶段总览

| 阶段 | 内容 | 状态 |
|---|---|---|
| 1 | 解决方案骨架 + 协议契约 | ✅ 完成（2026年11月23日，main `2ce6046`，已推送） |
| 2 | 设备模拟器（三类设备、电量/充电、故障注入、TCP 服务、布局拉取与热重载） | ⬜ 待规划 |
| 3 | Domain + Infrastructure + 数据库迁移 | ⬜ |
| 4 | WMS 模块 + REST API + 认证 | ⬜ |
| 5 | WCS 引擎 + 设备驱动 + SignalR | ⬜ |
| 6 | 前端脚手架 + 登录 + 仓库建模器画布 | ⬜ |
| 7 | 前端业务页面 + 监控大屏 + 设备管理/充电策略 | ⬜ |
| 8 | 测试补齐 + Docker Compose + CI + README | ⬜ |

## 当前状态（2026年11月23日）

- 分支：`main`（HEAD `2ce6046`，已推送 GitHub）
- 阶段 1 交付：`src/` 7 个 .NET 项目 + `tests/` 4 个测试项目；Contracts 协议层（信封、7 种消息、长度前缀编解码）；16 个测试全绿
- 阶段 1 计划：`WcsDemoSolution/docs/superpowers/plans/2026-11-23-wcs-wms-phase-1-foundation.md`
- 下一步：生成阶段 2 实施计划（设备模拟器），经确认后执行

## 待办 / 已延后的技术债（自阶段 2 起处理）

来自阶段 1 最终审查 triage：

1. **入站信封校验（Important）**：`Envelope` 缺字段会被默认值掩盖（缺 `messageType` → `Heartbeat`，缺 `payload` → `Undefined`）。建议 `[JsonRequired]` 或解码后 `Validate()`，与模拟器测试一并落地
2. 枚举反序列化接受整数：改用 `new JsonStringEnumConverter(allowIntegerValues: false)`（勿设命名策略，保持 PascalCase）
3. `LengthPrefixCodec.ReadAsync` 截断帧头被当作干净 EOF，建议抛 `EndOfStreamException`
4. `Encode(null)` 缺 `ArgumentNullException` 守卫
5. 补分片 Stream 测试（每次只返回 1 字节），覆盖 `ReadExactAsync` 循环与正文截断路径
6. 文档漂移：设计文档 5.7 文件布局（`DeviceType.cs`/`DeviceState.cs` vs 实现的 `Enums.cs`）、时间戳格式（`Z` vs `+00:00`）、阶段 1 计划第 697 行 `Encode` 示例无 1MB 守卫
7. 明确任务关联唯一键：`Envelope.CorrelationId` vs payload `StepId`（阶段 5 写驱动前决定）

## 关键裁决记录（阶段 1）

- 任务 3：计划测试断言 `Payload.GetProperty("column")` 改为 `Payload.GetProperty("args").GetProperty("column")`（DTO 嵌套结构所致）
- 任务 4：按设计文档「单帧上限 1 MB」约束，为 `Encode` 补发送侧长度校验
- 最终审查：入站信封校验不阻塞合并，延后到阶段 2 首个任务

## 新会话启动清单

1. `CLAUDE.md`（自动加载，含项目定位、技术栈、约定）
2. 设计文档：`WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（方案事实来源）
3. 本文件：确认当前阶段、待办与裁决
4. 当前阶段计划文件（如阶段 2 计划生成后）→ 开始执行
