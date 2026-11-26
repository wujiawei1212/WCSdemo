---
trigger: always_on
---

# 阶段开发工作流规范

推进任何新阶段（如阶段 4～8）时，必须严格遵守以下三步闭环：

1. **先规划后编码**：使用 `writing-plans` 技能在 `WcsDemoSolution/docs/superpowers/plans/` 下生成阶段实施计划文档；在用户审阅并明确确认计划之前，**严禁**直接编写或修改业务代码。
2. **人工审阅确认**：将生成的计划文档路径与核心要点提交给用户审阅，等待明确批准后再进入执行。
3. **子代理闭环执行**：计划确认后，使用 `subagent-driven-development` 技能执行完整闭环（独立 `git worktree` 工作区 → 子代理逐 Task 实现与单测 → 独立代码审查与修复循环 → 整分支终审）。
4. **收尾同步**：阶段完成并合并后，同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`。
