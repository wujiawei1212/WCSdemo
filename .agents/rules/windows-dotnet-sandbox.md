---
trigger: always_on
---

# Windows / PowerShell 与 .NET 构建测试规范

1. **PowerShell 5.1 语法**：本机默认 Shell 为 Windows PowerShell 5.1，**不支持 `&&`**；串联多条命令时使用 `;` 配合 `if ($LASTEXITCODE -eq 0) { ... }` 检查退出码。
2. **沙箱内构建**：在标准沙箱运行 `dotnet build` 时附带 `-p:UseSharedCompilation=false -m:1`，避免 Roslyn 共享编译管道在沙箱中失败。
3. **测试执行**：`dotnet test`（涉及 `vstest` 进程间通信与 `DeviceSimulator` TCP 回环监听）在沙箱内会挂起或被阻断；按规则先评估后及时使用 `BypassSandbox: true` 运行测试。
4. **EF Core 迁移**：执行 `dotnet ef migrations add` 或 `has-pending-model-changes` 时，先完成一次全量 `dotnet build`，再附加 `--no-build` 参数；注意新增迁移后需重新编译才能通过 `has-pending-model-changes --no-build` 校验。
5. **Git 操作**：`git add` / `git commit`（`.git/index.lock` 写入权限）与 `git push`（远程网络访问）在需要越过沙箱限制时使用 `BypassSandbox: true`。
