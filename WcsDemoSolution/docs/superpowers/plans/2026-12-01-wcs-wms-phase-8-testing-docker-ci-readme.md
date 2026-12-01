# 阶段 8：测试补齐 + Docker Compose + CI + README 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成 WCS + WMS 立库项目的生产化收尾：补齐迁移脚本级测试、真实 MySQL 关系型集成测试、WCS 跨重启重发恢复补强与 TCP 断线重连 E2E 测试、模拟器遗留小债与前端生产构建拆包优化，交付 `docker compose up -d` 一键部署（MySQL + WebApi + DeviceSimulator + Vue/Nginx）、GitHub Actions CI 流水线、MIT 许可证与开源级 `README.md`。

**Architecture:**
- **数据库与启动安全**：在 `WcsDemo.Infrastructure` 封装 `DatabaseInitializer`（仅关系型数据库执行带退避重试的 `MigrateAsync`，避免影响 InMemory 集成测试）；在 `WcsDemoWebApi` 增加 `RuntimeSecurityValidator`（非开发/测试环境禁止使用默认弱 JWT 密钥）与 `--healthcheck` 轻量探针模式（使 `aspnet:10.0` 容器无需安装 `curl`/`wget` 即可探测 `/health`）。
- **测试体系补齐**：
  - 离线迁移脚本校验：通过 EF Core `IMigrator.GenerateScript` 与 `IMigrationsModelDiffer` 直接校验迁移文件 Up/Down SQL 与模型零漂移。
  - 真实 MySQL 集成测试：采用 `WCS_TEST_MYSQL_CONNECTION`（CI MySQL 8 service container / 本地 MySQL）+ `Testcontainers.MySql`（本地 Docker）双模式，在两者均不可用的本地机器上通过自定义 `[MySqlIntegrationFact]` 明确跳过，在 CI 中强制全量运行。
  - WCS 可靠性补强与 E2E：在 `WcsEngine.DispatchQueuedTasksAsync` 中为未实报的 `priorShuttleId` 回查 `DeviceStateSnapshot` 的 `IsLoaded`/`InHoist` 防止重启首轮误派；新增真实 TCP 断线重连与跨引擎重启恢复两项端到端用例。
- **前端构建与容器编排**：将 `EChartPanel.vue` 切换为 `echarts/core` 按需导入并配置 Vite `manualChunks` 拆包；`WcsDemoSolution/docker/` 放置三服务多阶段 Dockerfile、`nginx.conf`（支持 `/api` 与 `/hubs` SignalR WebSocket 反代）与 `mysql/init.sql`，仓库根目录放置 `docker-compose.yml` 与 `.env.example`，确保克隆仓库后直接 `docker compose up -d` 即可在 `http://localhost:8080` 体验全链路。

**Tech Stack:** .NET 10 SDK (`10.0.x`)、EF Core `9.0.23` + Pomelo `9.0.0`、MySQL `8.0.36`、xUnit `2.9.3`、`Testcontainers.MySql` `4.x`、Node.js `18.15.0` / npm `9.5.0`、Vite `5.4`、ECharts `5.5`（按需引入）、Nginx `1.27-alpine`、Docker Compose v2、GitHub Actions。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 1、2、3、9、10、11、12）

## Global Constraints

- 严格遵守项目依赖方向：`Domain` / `Contracts` 零依赖，`Infrastructure` 仅依赖 `Domain`，`Wms` 仅依赖 `Domain`，`Wcs` 仅依赖 `Domain + Contracts`，`DeviceSimulator` 仅依赖 `Contracts`，`WcsDemoWebApi` 组装全部模块。
- **严禁更改数据库表结构或新增 EF Core 迁移**：阶段 8 仅使用现有迁移（`InitialCreate`、`AddIdentityTables`），确保 `IMigrationsModelDiffer.HasDifferences` 为 `false`。
- 本机环境约束：
  - Windows PowerShell 5.1 **不支持 `&&`**，串联命令使用 `; if ($LASTEXITCODE -eq 0) { ... }`。
  - 沙箱内运行 `dotnet build` 附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test`（涉及 vstest IPC 与 TCP 回环）在需要时使用 `BypassSandbox: true`。
  - 前端工程位于 `WcsDemoSolution/src/WcsDemo.Web`，锁定 Node `18.15.0` + npm `9.5.0`。
  - 本机未安装 Docker CLI，因此容器镜像构建与 MySQL 容器实测由 GitHub Actions CI 自动执行，本机通过离线配置一致性测试、静态校验及（若提供 `WCS_TEST_MYSQL_CONNECTION` 时的）真实 MySQL 实测保障质量。
- 敏感配置安全：仓库内 `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json` 必须保持开发占位连接串（`password=wcs`），严禁提交真实本地密码或生产密钥；容器部署统一通过环境变量覆盖 `ConnectionStrings__WcsDatabase`、`Jwt__SigningKey`、`SimulatorAuth__ApiKey`。
- 文档、注释、界面文案与提交信息统一使用中文；日期格式 `YYYY年MM月DD日`。

---

## 本阶段范围与文件结构

### 新增文件
- `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/DatabaseInitializer.cs` — 启动自动执行 EF Core 迁移（仅关系型数据库 + 指数退避重试）
- `WcsDemoSolution/src/WcsDemoWebApi/Common/RuntimeSecurityValidator.cs` — JWT 密钥强度与非开发环境默认密钥拒绝校验
- `WcsDemoSolution/src/WcsDemoWebApi/Common/HealthCheckProbe.cs` — 容器内零外部依赖 `--healthcheck` 探针入口
- `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlTestFixture.cs` — 真实 MySQL 双模式测试夹具与 `[MySqlIntegrationFact]`
- `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlIntegrationTests.cs` — 自动迁移、Identity 幂等初始化、事务回滚与约束集成测试
- `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceAndRegistrationTests.cs` — `FileLayoutSource` 端到端反序列化与相对路径回退单测
- `WcsDemoSolution/tests/WcsDemoWebApi.Tests/StartupAndSecurityTests.cs` — 启动迁移、安全密钥守卫、`--healthcheck` 探针与空仓健康检查单测
- `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs` — Dockerfile / Nginx / Compose / `.env.example` 配置一致性校验单测
- `WcsDemoSolution/docker/api.Dockerfile` — WebApi 多阶段容器镜像
- `WcsDemoSolution/docker/simulator.Dockerfile` — DeviceSimulator 多阶段容器镜像
- `WcsDemoSolution/docker/web.Dockerfile` — Vue 3 + Nginx 多阶段容器镜像
- `WcsDemoSolution/docker/nginx.conf` — SPA 托管 + `/api` 反代 + `/hubs` SignalR WebSocket 反代配置
- `WcsDemoSolution/docker/mysql/init.sql` — MySQL 字符集与用户权限初始化脚本
- `WcsDemoSolution/.dockerignore` — 精简 Docker 构建上下文（排除 `bin`/`obj`/`node_modules`/`logs`/`.git`）
- `docker-compose.yml` — 仓库根一键编排（`mysql` + `api` + `simulator` + `web`）
- `.env.example` — 环境变量模板与安全说明
- `.github/workflows/ci.yml` — GitHub Actions CI（后端含 MySQL 8 服务容器、前端、Docker 编排校验）
- `LICENSE` — MIT 开源许可证

### 修改文件
- `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs` — 升级为迁移脚本级 Up/Down 校验 + 模型零漂移校验
- `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs` — `TaskStep`/`TaskEvent` 用例先插入真实父 `TransferTask`
- `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj` — 引入 `Testcontainers.MySql`
- `WcsDemoSolution/src/WcsDemoWebApi/Program.cs` — 接入 `--healthcheck` 探针、安全守卫与启动自动迁移
- `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json` — 恢复占位密码 `wcs` 并新增 `Database:AutoMigrate` 配置节
- `WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj` — 清理本地 IDE 生成的无用 `<Folder Include="logs\" />`
- `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` — 重发任务未实报时回查 `DeviceStateSnapshot` 防止误派
- `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` — 补充重发任务重启快照保护单测
- `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs` — 补充 TCP 断线自动重连与跨 WCS 重启恢复 2 个独立 E2E 用例
- `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs` — 相对 `FilePath` 支持回退 `AppContext.BaseDirectory`
- `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue` — 切换为 `echarts/core` 按需导入
- `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue` — 对齐 `echarts/core` 类型导入
- `WcsDemoSolution/src/WcsDemo.Web/vite.config.ts` — 配置生产构建 `manualChunks` 拆包
- `README.md` — 替换为完整中文开源项目文档（架构图、一键启动、演示脚本、API 概览、测试与演进方向）
- `WcsDemoSolution/docs/progress.md`、`CLAUDE.md` — 阶段 8 合并后收尾同步

---

### Task 1: 迁移脚本级校验与仓储单测补齐

**Files:**
- Modify: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`
- Modify: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`

**Interfaces:**
- Consumes: `WcsDbContext`（`WcsDemo.Infrastructure.Persistence`）、`TestDbContexts.MySql()`、`TestDbContexts.InMemory()`、`IMigrator`、`IMigrationsAssembly`、`IMigrationsModelDiffer`、`IDesignTimeModel`
- Produces: 离线迁移脚本 Up/Down 断言与模型零漂移测试；包含真实父 `TransferTask` 的 `TaskStepRepository`/`TaskEventRepository` 测试

- [ ] **Step 1: 扩展 `MigrationTests.cs` 增加迁移脚本 Up/Down 与模型零漂移测试**

将 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs` 更新为以下完整代码（保留原有测试语义并新增基于真实迁移文件的 `IMigrator.GenerateScript` 与 `IMigrationsModelDiffer` 校验）：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class MigrationTests
{
    [Fact]
    public void Migrations_ContainInitialCreateAndIdentityTablesInOrder()
    {
        using var db = TestDbContexts.MySql();

        var migrations = db.Database.GetMigrations().ToList();

        Assert.Equal(2, migrations.Count);
        Assert.EndsWith("_InitialCreate", migrations[0], StringComparison.Ordinal);
        Assert.EndsWith("_AddIdentityTables", migrations[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ModelSnapshot_HasNoPendingModelChanges()
    {
        using var db = TestDbContexts.MySql();
        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        var modelDiffer = db.GetService<IMigrationsModelDiffer>();
        var modelInitializer = db.GetService<IModelRuntimeInitializer>();
        var designTimeModel = db.GetService<IDesignTimeModel>();

        Assert.NotNull(migrationsAssembly.ModelSnapshot);

        var snapshotModel = modelInitializer.Initialize(migrationsAssembly.ModelSnapshot!.Model);
        var currentRelationalModel = designTimeModel.Model.GetRelationalModel();
        var snapshotRelationalModel = snapshotModel.GetRelationalModel();

        Assert.False(modelDiffer.HasDifferences(snapshotRelationalModel, currentRelationalModel));
    }

    [Fact]
    public void UpMigrationScript_ContainsAllBusinessAndIdentityTablesIndexesAndForeignKeys()
    {
        using var db = TestDbContexts.MySql();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        var upScript = migrator.GenerateScript(
            fromMigration: Migration.InitialDatabase,
            toMigration: migrations[^1]);

        var businessTables = new[]
        {
            "Items", "Locations", "Containers",
            "MoveOrders", "MoveOrderLines", "InventoryTransactions",
            "InboundOrders", "InboundOrderLines", "OutboundOrders", "OutboundOrderLines",
            "TransferTasks", "TaskSteps", "TaskEvents", "DeviceStateSnapshots",
            "Warehouses", "LayoutVersions", "GridCells", "DeviceInstances",
            "ChargingStations", "BufferPositions", "ChargingPolicies", "SimulationSettings",
            "OperationLogs",
        };
        var identityTables = new[]
        {
            "AspNetRoles", "AspNetUsers", "AspNetRoleClaims",
            "AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens",
        };

        foreach (var table in businessTables.Concat(identityTables))
            Assert.Contains($"CREATE TABLE `{table}`", upScript);

        // 列类型约束：枚举统一 varchar(32)，GridDirection 保持 int 位掩码，暂存缓冲位独立列
        Assert.Contains("`Status` varchar(32)", upScript);
        Assert.Contains("`ChargingState` varchar(32)", upScript);
        Assert.Contains("`ConnectivityMask` int NOT NULL", upScript);
        Assert.Contains("`StagingBufferId` bigint NULL", upScript);

        // 关键唯一索引与组合索引
        Assert.Contains("CREATE UNIQUE INDEX `IX_Locations_Code`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_Locations_Row_Column_Layer`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_ChargingStations_LayoutVersionId_Layer`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_ChargingPolicies_DeviceId`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_TransferTasks_TaskNo`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `UserNameIndex`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `RoleNameIndex`", upScript);

        // 关键外键及其删除行为
        Assert.Contains("CONSTRAINT `FK_TaskSteps_TransferTasks_TransferTaskId`", upScript);
        Assert.Contains("CONSTRAINT `FK_TaskEvents_TransferTasks_TransferTaskId`", upScript);
        Assert.Contains("CONSTRAINT `FK_GridCells_LayoutVersions_LayoutVersionId`", upScript);
        Assert.Contains("CONSTRAINT `FK_AspNetUserRoles_AspNetUsers_UserId`", upScript);
        Assert.Contains("ON DELETE CASCADE", upScript);
        Assert.Contains("ON DELETE RESTRICT", upScript);
    }

    [Fact]
    public void DownMigrationScript_DropsIdentityAndBusinessTablesCleanly()
    {
        using var db = TestDbContexts.MySql();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        var downIdentity = migrator.GenerateScript(
            fromMigration: migrations[^1],
            toMigration: migrations[0]);

        Assert.Contains("DROP TABLE `AspNetUserTokens`", downIdentity);
        Assert.Contains("DROP TABLE `AspNetUserRoles`", downIdentity);
        Assert.Contains("DROP TABLE `AspNetRoles`", downIdentity);
        Assert.Contains("DROP TABLE `AspNetUsers`", downIdentity);

        var downInitial = migrator.GenerateScript(
            fromMigration: migrations[0],
            toMigration: Migration.InitialDatabase);

        Assert.Contains("DROP TABLE `TaskSteps`", downInitial);
        Assert.Contains("DROP TABLE `TaskEvents`", downInitial);
        Assert.Contains("DROP TABLE `TransferTasks`", downInitial);
        Assert.Contains("DROP TABLE `GridCells`", downInitial);
        Assert.Contains("DROP TABLE `Warehouses`", downInitial);
    }
}
```

- [ ] **Step 2: 补齐 `TaskRepositoryTests.cs` 中 `TaskStep`/`TaskEvent` 的父任务创建**

更新 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs` 第 82–134 行，先插入真实 `TransferTask` 再使用 `parent.Id`：

```csharp
    [Fact]
    public async Task TaskSteps_ListByTask_OrdersBySegment()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-STEPS-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskStepRepository(db);
        await repository.AddAsync(new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 2, null, null, null, null, null, null, null));
        await repository.AddAsync(new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null));
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(parent.Id);

        Assert.Equal(new[] { 1, 2 }, result.Select(x => x.SegmentIndex));
    }

    [Fact]
    public async Task TaskSteps_GetByIdAsync_ReturnsMatchingStep()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-STEP-GET", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskStepRepository(db);
        var step = new TaskStep(parent.Id, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null);
        await repository.AddAsync(step);
        await db.SaveChangesAsync();

        var loaded = await repository.GetByIdAsync(step.Id);

        Assert.NotNull(loaded);
        Assert.Equal(step.Id, loaded.Id);
        Assert.Equal(parent.Id, loaded.TransferTaskId);
        Assert.Equal("SHUTTLE-01", loaded.DeviceId);
    }

    [Fact]
    public async Task TaskEvents_ListByTask_OrdersByOccurredAt()
    {
        using var db = TestDbContexts.InMemory();
        var taskRepo = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-EVENTS-1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01");
        await taskRepo.AddAsync(parent);
        await db.SaveChangesAsync();

        var repository = new TaskEventRepository(db);
        var first = new TaskEvent(parent.Id, TaskEventType.ReservationWait, "等待预约");
        await repository.AddAsync(first);
        await Task.Delay(15);
        var second = new TaskEvent(parent.Id, TaskEventType.Reroute, "改道");
        await repository.AddAsync(second);
        await Task.Delay(15);
        var third = new TaskEvent(parent.Id, TaskEventType.Fault, "故障");
        await repository.AddAsync(third);
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(parent.Id);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { first.Id, second.Id, third.Id }, result.Select(x => x.Id));
        Assert.True(result[0].OccurredAt <= result[1].OccurredAt);
        Assert.True(result[1].OccurredAt <= result[2].OccurredAt);
    }
```

- [ ] **Step 3: 运行基础设施测试套件验证通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --no-build }
```
Expected: 全部用例通过（原有 38 个扩充至 40 个，0 失败）。

- [ ] **Step 4: 提交 Task 1**

```powershell
git add WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs
git commit -m "test(infra): 补齐 EF Core 迁移脚本 Up/Down 校验与任务仓储父记录测试"
```

---

### Task 2: WebApi 启动自动迁移、生产安全守卫、健康检查探针与配置收口

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/DatabaseInitializer.cs`
- Create: `WcsDemoSolution/src/WcsDemoWebApi/Common/RuntimeSecurityValidator.cs`
- Create: `WcsDemoSolution/src/WcsDemoWebApi/Common/HealthCheckProbe.cs`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Program.cs`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj`
- Create: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/StartupAndSecurityTests.cs`

**Interfaces:**
- Consumes: `WcsDbContext`、`IdentitySeeder`、`JwtOptions`、`DatabaseHealthCheck`、`WcsHealthCheck`
- Produces:
  - `DatabaseInitializer.MigrateAsync(IServiceProvider, int maxRetries = 5, TimeSpan? initialDelay = null, CancellationToken ct = default)`
  - `RuntimeSecurityValidator.DefaultPlaceholderSigningKey` 与 `ValidateJwtSigningKey(string? signingKey, string environmentName)`
  - `HealthCheckProbe.IsProbeCommand(string[] args)` 与 `RunAsync(string[] args, HttpMessageHandler? handler = null, CancellationToken ct = default)`

- [ ] **Step 1: 先编写 `StartupAndSecurityTests.cs` 失败测试**

创建 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/StartupAndSecurityTests.cs`：

```csharp
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WcsDemo.Infrastructure.Persistence;
using WcsDemoWebApi.Common;
using Xunit;

namespace WcsDemoWebApi.Tests;

public sealed class StartupAndSecurityTests
{
    private sealed class StubHttpMessageHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body),
            });
        }
    }

    [Fact]
    public async Task DatabaseInitializer_SkipsMigrationForInMemoryDatabase()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase($"init-{Guid.NewGuid():N}"));
        await using var sp = services.BuildServiceProvider();

        var migrated = await DatabaseInitializer.MigrateAsync(
            sp,
            maxRetries: 1,
            initialDelay: TimeSpan.FromMilliseconds(10));

        Assert.False(migrated);
    }

    [Fact]
    public void RuntimeSecurityValidator_RejectsPlaceholderKeyInProduction_AllowsInDevelopment()
    {
        var placeholder = RuntimeSecurityValidator.DefaultPlaceholderSigningKey;

        // Development 环境允许开发默认占位密钥
        RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Development");

        // Production 环境必须拒绝默认占位密钥与过短密钥
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Production"));
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey("short-key", "Production"));

        // Production 环境使用强密钥时校验通过
        RuntimeSecurityValidator.ValidateJwtSigningKey(
            "Prod-Strong-Signing-Key-With-More-Than-32-Bytes-2026!",
            "Production");
    }

    [Fact]
    public async Task HealthCheckProbe_ReturnsZeroOnHttp200AndOneOn503()
    {
        Assert.True(HealthCheckProbe.IsProbeCommand(["--healthcheck"]));
        Assert.False(HealthCheckProbe.IsProbeCommand(["--urls", "http://0.0.0.0:8080"]));

        using var okHandler = new StubHttpMessageHandler(HttpStatusCode.OK, "Degraded");
        var okCode = await HealthCheckProbe.RunAsync(
            ["--healthcheck", "http://127.0.0.1:8080/health"],
            okHandler);
        Assert.Equal(0, okCode);
        Assert.Equal("http://127.0.0.1:8080/health", okHandler.LastRequestUri?.ToString());

        using var failHandler = new StubHttpMessageHandler(HttpStatusCode.ServiceUnavailable, "Unhealthy");
        var failCode = await HealthCheckProbe.RunAsync(["--healthcheck"], failHandler);
        Assert.Equal(1, failCode);
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsHttp200EvenWhenLayoutNotYetPublished()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
```

- [ ] **Step 2: 编译确认测试失败（类型尚未创建）**

Run: `dotnet build WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj -p:UseSharedCompilation=false -m:1`
Expected: FAIL（`DatabaseInitializer`、`RuntimeSecurityValidator`、`HealthCheckProbe` 未定义）。

- [ ] **Step 3: 实现 `DatabaseInitializer`、`RuntimeSecurityValidator` 与 `HealthCheckProbe`**

创建 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/DatabaseInitializer.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>启动时自动执行 EF Core 关系型数据库迁移（带指数退避重试，兼容容器冷启动）。</summary>
public static class DatabaseInitializer
{
    /// <summary>
    /// 若底层为关系型数据库则执行 <see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/> 并返回 <c>true</c>；
    /// 非关系型（如测试 InMemory）直接跳过并返回 <c>false</c>。
    /// </summary>
    public static async Task<bool> MigrateAsync(
        IServiceProvider serviceProvider,
        int maxRetries = 5,
        TimeSpan? initialDelay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetries, 1);

        var delay = initialDelay ?? TimeSpan.FromSeconds(2);
        var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("DatabaseInitializer");

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            if (!db.Database.IsRelational())
                return false;

            try
            {
                logger?.LogInformation("正在检查并应用数据库迁移（第 {Attempt}/{MaxRetries} 次尝试）...", attempt, maxRetries);
                await db.Database.MigrateAsync(cancellationToken);
                logger?.LogInformation("数据库迁移检查完成");
                return true;
            }
            catch (Exception ex) when (attempt < maxRetries && ex is not OperationCanceledException)
            {
                logger?.LogWarning(
                    ex,
                    "数据库迁移第 {Attempt}/{MaxRetries} 次失败，将在 {DelaySeconds:F1} 秒后重试",
                    attempt,
                    maxRetries,
                    delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 15_000));
            }
        }

        return false;
    }
}
```

创建 `WcsDemoSolution/src/WcsDemoWebApi/Common/RuntimeSecurityValidator.cs`：

```csharp
using System.Text;

namespace WcsDemoWebApi.Common;

/// <summary>运行期安全配置校验（防止生产环境误用默认占位密钥）。</summary>
public static class RuntimeSecurityValidator
{
    public const string DefaultPlaceholderSigningKey =
        "WcsDemo-Default-Signing-Key-Replace-In-Production-32B+";

    public static void ValidateJwtSigningKey(string? signingKey, string environmentName)
    {
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey 长度不足 32 字节");

        var isDevelopmentLike = string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
            || string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

        if (!isDevelopmentLike
            && string.Equals(signingKey, DefaultPlaceholderSigningKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "生产环境禁止使用默认占位 Jwt:SigningKey，请通过环境变量 Jwt__SigningKey 注入至少 32 字节强密钥");
        }
    }
}
```

创建 `WcsDemoSolution/src/WcsDemoWebApi/Common/HealthCheckProbe.cs`：

```csharp
namespace WcsDemoWebApi.Common;

/// <summary>容器内零外部依赖 HTTP 健康探针（通过 `dotnet WcsDemoWebApi.dll --healthcheck [url]` 调用）。</summary>
public static class HealthCheckProbe
{
    public const string DefaultHealthUrl = "http://127.0.0.1:8080/health";

    public static bool IsProbeCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], "--healthcheck", StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(
        string[] args,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        var url = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? args[1]
            : DefaultHealthUrl;

        using var client = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(5) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(5) };

        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }
}
```

- [ ] **Step 4: 接入 `Program.cs` 并收口 `appsettings.json` 与 `WcsDemoWebApi.csproj`**

1. 修改 `WcsDemoSolution/src/WcsDemoWebApi/Program.cs`：
   - 顶部增加 `using WcsDemo.Infrastructure.Persistence;`；
   - 在 `var builder = WebApplication.CreateBuilder(args);` 之前拦截 `--healthcheck`：
     ```csharp
     if (HealthCheckProbe.IsProbeCommand(args))
     {
         Environment.ExitCode = await HealthCheckProbe.RunAsync(args);
         return;
     }
     ```
   - 将第 88–89 行原长度校验替换为 `RuntimeSecurityValidator.ValidateJwtSigningKey(jwt.SigningKey, builder.Environment.EnvironmentName);`；
   - 在 `IdentitySeeder.SeedAsync` 之前增加自动迁移调用：
     ```csharp
     if (app.Configuration.GetValue("Database:AutoMigrate", true))
     {
         await DatabaseInitializer.MigrateAsync(app.Services);
     }
     ```
2. 修改 `WcsDemoSolution/src/WcsDemoWebApi/appsettings.json`：
   - 将 `ConnectionStrings:WcsDatabase` 恢复为 `"server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs"`；
   - 新增 `"Database": { "AutoMigrate": true }` 配置节。
3. 修改 `WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj`：移除本地 IDE 生成的 `<ItemGroup><Folder Include="logs\" /></ItemGroup>`。

- [ ] **Step 5: 运行 `WcsDemoWebApi.Tests` 验证全部通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --no-build }
```
Expected: PASS（原有 26 个 + 新增 4 个 = 30 个测试全绿）。

- [ ] **Step 6: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/DatabaseInitializer.cs WcsDemoSolution/src/WcsDemoWebApi/Common/RuntimeSecurityValidator.cs WcsDemoSolution/src/WcsDemoWebApi/Common/HealthCheckProbe.cs WcsDemoSolution/src/WcsDemoWebApi/Program.cs WcsDemoSolution/src/WcsDemoWebApi/appsettings.json WcsDemoSolution/src/WcsDemoWebApi/WcsDemoWebApi.csproj WcsDemoSolution/tests/WcsDemoWebApi.Tests/StartupAndSecurityTests.cs
git commit -m "feat(api): 接入启动自动迁移、生产 JWT 密钥守卫与容器健康探针"
```

---

### Task 3: 真实 MySQL 关系型集成测试（`Testcontainers.MySql` + 环境变量双模式）

**Files:**
- Modify: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj`
- Create: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlTestFixture.cs`
- Create: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlIntegrationTests.cs`

**Interfaces:**
- Consumes: `DatabaseInitializer.MigrateAsync`、`IdentitySeeder.SeedAsync`、`AddWcsInfrastructure`、`AddWcsIdentity`、`IUnitOfWork.ExecuteInTransactionAsync`、`WcsDbContext`、`Item`、`Location`、`TaskStep`
- Produces: `[MySqlIntegrationFact]`、`MySqlTestFixture`、带 `[Trait("Category", "MySqlIntegration")]` 的 4 个真实 MySQL 关系型集成测试

- [ ] **Step 1: 为 `WcsDemo.Infrastructure.Tests.csproj` 添加 `Testcontainers.MySql` 包引用**

修改 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj`，在 `<ItemGroup>` 包引用中新增：

```xml
    <PackageReference Include="Testcontainers.MySql" Version="4.3.0" />
```

执行还原与编译确认依赖兼容 `.NET 10`（若沙箱无外网访问 NuGet，按规则单条使用 `BypassSandbox: true` 还原）：

```powershell
dotnet restore WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj
```

- [ ] **Step 2: 创建双模式夹具 `MySqlTestFixture.cs` 与 `[MySqlIntegrationFact]`**

创建 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlTestFixture.cs`：

```csharp
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Testcontainers.MySql;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

/// <summary>
/// 真实 MySQL 集成测试标记：
/// 优先使用环境变量 <c>WCS_TEST_MYSQL_CONNECTION</c>（CI MySQL 服务容器或本地 MySQL），
/// 其次使用本地 Docker Daemon（Testcontainers.MySql）；两者均不可用时显式跳过。
/// </summary>
public sealed class MySqlIntegrationFactAttribute : FactAttribute
{
    public MySqlIntegrationFactAttribute()
    {
        if (!MySqlTestEnvironment.IsAvailable)
        {
            Skip = "未配置 WCS_TEST_MYSQL_CONNECTION 且本机未检测到可用 Docker Daemon，跳过真实 MySQL 集成测试（CI 环境强制执行）";
        }
    }
}

internal static class MySqlTestEnvironment
{
    public const string EnvVarName = "WCS_TEST_MYSQL_CONNECTION";

    public static string? ConfiguredConnectionString =>
        Environment.GetEnvironmentVariable(EnvVarName);

    public static bool HasDockerSocket => CheckDockerEndpointExists();

    public static bool IsAvailable =>
        !string.IsNullOrWhiteSpace(ConfiguredConnectionString) || HasDockerSocket;

    private static bool CheckDockerEndpointExists()
    {
        var dockerHost = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (!string.IsNullOrWhiteSpace(dockerHost))
            return true;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return File.Exists(@"\\.\pipe\docker_engine");

        return File.Exists("/var/run/docker.sock");
    }
}

/// <summary>为每个集成测试类分配独立隔离的 MySQL 8 数据库并在测试结束后清理。</summary>
public sealed class MySqlTestFixture : IAsyncLifetime
{
    private MySqlContainer? _container;
    private string? _adminConnectionString;
    private string? _databaseName;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        if (!MySqlTestEnvironment.IsAvailable)
            return;

        var configured = MySqlTestEnvironment.ConfiguredConnectionString;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            _adminConnectionString = configured;
            _databaseName = $"wcsdemo_it_{Guid.NewGuid():N}";

            await using var conn = new MySqlConnection(_adminConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
            await cmd.ExecuteNonQueryAsync();

            var builder = new MySqlConnectionStringBuilder(_adminConnectionString)
            {
                Database = _databaseName,
            };
            ConnectionString = builder.ConnectionString;
            return;
        }

        _container = new MySqlBuilder()
            .WithImage("mysql:8.0.36")
            .WithDatabase("wcsdemo_it")
            .WithUsername("wcs")
            .WithPassword("wcs_test_pwd")
            .Build();

        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();
    }

    public ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWcsInfrastructure(ConnectionString);
        services.AddWcsIdentity().AddDefaultTokenProviders();
        return services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_adminConnectionString) && !string.IsNullOrWhiteSpace(_databaseName))
        {
            try
            {
                await using var conn = new MySqlConnection(_adminConnectionString);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"DROP DATABASE IF EXISTS `{_databaseName}`;";
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // 测试清理失败不覆盖真实断言结果
            }
        }
    }
}
```

- [ ] **Step 3: 编写 `MySqlIntegrationTests.cs` 覆盖自动迁移、幂等初始化、事务回滚与关系约束**

创建 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlIntegrationTests.cs`：

```csharp
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

[Trait("Category", "MySqlIntegration")]
public sealed class MySqlIntegrationTests(MySqlTestFixture fixture)
    : IClassFixture<MySqlTestFixture>
{
    [MySqlIntegrationFact]
    public async Task MigrateAndSeed_AppliesAllMigrationsAndIsIdempotent()
    {
        await using var sp = fixture.BuildServiceProvider();

        // 首次启动：自动迁移 + 幂等初始化默认角色与 admin
        var firstMigrated = await DatabaseInitializer.MigrateAsync(sp, maxRetries: 3, initialDelay: TimeSpan.FromMilliseconds(200));
        Assert.True(firstMigrated);
        await IdentitySeeder.SeedAsync(sp);

        // 二次启动：再次执行迁移与种子不报错、不重复插入
        var secondMigrated = await DatabaseInitializer.MigrateAsync(sp, maxRetries: 2, initialDelay: TimeSpan.FromMilliseconds(100));
        Assert.True(secondMigrated);
        await IdentitySeeder.SeedAsync(sp);

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(2, applied.Count);

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in AppRoles.All)
            Assert.True(await roleManager.RoleExistsAsync(role));

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await userManager.FindByNameAsync("admin");
        Assert.NotNull(admin);
        Assert.True(await userManager.IsInRoleAsync(admin!, AppRoles.Admin));
    }

    [MySqlIntegrationFact]
    public async Task UnitOfWork_ExecuteInTransaction_RollsBackOnException()
    {
        await using var sp = fixture.BuildServiceProvider();
        await DatabaseInitializer.MigrateAsync(sp, maxRetries: 3, initialDelay: TimeSpan.FromMilliseconds(200));

        var sku = $"SKU-ROLLBACK-{Guid.NewGuid():N}"[..24];
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                uow.ExecuteInTransactionAsync(async ct =>
                {
                    await db.Items.AddAsync(new Item(sku, "事务回滚测试物料", "标准箱"), ct);
                    await uow.SaveChangesAsync(ct);
                    throw new InvalidOperationException("模拟事务中段异常");
                }));
        }

        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var exists = await db.Items.AnyAsync(i => i.Sku == sku);
            Assert.False(exists);
        }
    }

    [MySqlIntegrationFact]
    public async Task ForeignKeyConstraint_RejectsTaskStepWithNonExistentTransferTask()
    {
        await using var sp = fixture.BuildServiceProvider();
        await DatabaseInitializer.MigrateAsync(sp, maxRetries: 3, initialDelay: TimeSpan.FromMilliseconds(200));

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        await db.TaskSteps.AddAsync(new TaskStep(
            transferTaskId: 999_999_999,
            deviceId: "SHUTTLE-01",
            command: "MoveTo",
            argsJson: "{}",
            segmentIndex: 0,
            resourceKey: null,
            fromRow: null,
            fromColumn: null,
            fromLayer: null,
            toRow: null,
            toColumn: null,
            toLayer: null));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [MySqlIntegrationFact]
    public async Task UniqueIndexConstraint_RejectsDuplicateLocationCoordinates()
    {
        await using var sp = fixture.BuildServiceProvider();
        await DatabaseInitializer.MigrateAsync(sp, maxRetries: 3, initialDelay: TimeSpan.FromMilliseconds(200));

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        await db.Locations.AddAsync(new Location("R9-C09-L09", 9, 9, 9));
        await db.SaveChangesAsync();

        await db.Locations.AddAsync(new Location("R9-C09-L09-DUP", 9, 9, 9));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
```

- [ ] **Step 4: 编译并运行基础设施测试（有本机 MySQL 时注入环境变量实测，无环境时验证干净跳过）**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --no-build }
```
Expected: 40 个离线测试全部 PASS，4 个 `MySqlIntegrationTests` 在未配置 `WCS_TEST_MYSQL_CONNECTION` 且无 Docker 时显式 SKIP（0 Failed）；若配置有效 MySQL 连接串则 44 个全 PASS。

- [ ] **Step 5: 提交 Task 3**

```powershell
git add WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlTestFixture.cs WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/MySqlIntegrationTests.cs
git commit -m "test(infra): 新增基于 Testcontainers/MySQL 的真实数据库迁移与事务回滚集成测试"
```

---

### Task 4: WCS 重发任务跨重启快照回填补强 + TCP 断线重连与跨重启 E2E 测试

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs:1110-1185`
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs`
- Modify: `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`

**Interfaces:**
- Consumes: `IDeviceStateSnapshotRepository.GetAsync(string deviceId, CancellationToken)`、`DeviceStateStore.TryGet(string)`、`TransferTaskOrchestrator.BuildStagesForRecovery`、`DeviceTcpServer`、`WcsEngine`
- Produces:
  - `WcsEngine.DispatchQueuedTasksAsync` 中对未实报 `priorShuttleId` 的快照保护逻辑
  - `WcsEngineTests.RequeuedTask_AfterRestartBeforePriorShuttleReports_WaitsForPriorShuttleWhenSnapshotShowsLoaded`
  - `WcsSimulatorEndToEndTests.TcpDisconnectAndSimulatorRestart_AutoReconnectsAndCompletesRequeuedTask`
  - `WcsSimulatorEndToEndTests.RequeuedTask_AcrossWcsEngineRestart_RecoversFromLoadedShuttleAndCompletes`

- [ ] **Step 1: 在 `WcsEngineTests.cs` 先编写重发任务跨重启快照保护的失败单测**

在 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs` 末尾添加测试方法：

```csharp
    [Fact]
    public async Task RequeuedTask_AfterRestartBeforePriorShuttleReports_WaitsForPriorShuttleWhenSnapshotShowsLoaded()
    {
        var dbName = $"wcs-requeue-snap-{Guid.NewGuid():N}";
        var time = new TestTimeProvider();
        var fake = new FakeDeviceClientManager(time);
        var notifier = new RecordingNotifier();
        await using var sp = BuildProvider(dbName, time, fake, notifier);
        await SeedLayoutAsync(sp, twoShuttles: true);

        long taskId;
        using (var scope = sp.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var steps = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var snapshots = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-SNAP-1", "快照恢复物料", "1x1");
            var loc1 = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var loc3 = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            loc1.Occupy();
            var ctn = new Container("CTN-SNAP-1", item.Id, 1, loc1.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            await relocation.CreateAndStartAsync(ctn.Id, loc3.Id, "op");
            var task = (await tasks.ListAllAsync()).Single();
            taskId = task.Id;

            // 历史步骤表明 SHUTTLE-01 曾执行取货；任务已人工重发回 Queued
            var prevFetch = new TaskStep(task.Id, "SHUTTLE-01", DeviceCommands.Fetch, "{}", 0, null, 2, 1, 1, 2, 1, 1);
            prevFetch.Dispatch();
            prevFetch.Accept();
            prevFetch.Start();
            prevFetch.Complete();
            await steps.AddAsync(prevFetch);

            // WCS 重启前的持久化快照记录 SHUTTLE-01 处于载货态
            var snap = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
            snap.Update(DeviceRunState.Idle, 85, 2, 1, 1, isLoaded: true, inHoist: false, hoistId: null);
            await snapshots.UpsertAsync(snap);
            await db.SaveChangesAsync();
        }

        var engine = (WcsEngine)sp.GetRequiredService<IWcsEngineControl>();
        await engine.StartAsync(CancellationToken.None);

        // 先让其他设备与 SHUTTLE-02 上报，故意让 SHUTTLE-01 保持尚未实报状态，并推进超过 2 秒绕过初始恢复宽限期
        fake.PushStatus(new DeviceStatus("CONVEYOR-01", DeviceType.Conveyor, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-01", DeviceType.Lift, DeviceState.Idle, new Position(1, 1, 1)));
        fake.PushStatus(new DeviceStatus("LIFT-02", DeviceType.Lift, DeviceState.Idle, new Position(1, 4, 1)));
        fake.PushStatus(new DeviceStatus("SHUTTLE-02", DeviceType.Shuttle, DeviceState.Idle, new Position(1, 2, 1), 88));
        fake.PushDisconnected("SHUTTLE-01", "SIM_NOT_READY");
        time.Advance(TimeSpan.FromSeconds(3));
        fake.PostWakeup("tick-before-prior-report");
        await Task.Delay(120);

        // 严禁在 SHUTTLE-01 未实报且持久化快照显示已载货时误派给 SHUTTLE-02
        Assert.DoesNotContain(fake.SentTasks, s => s.DeviceId == "SHUTTLE-02");

        // 现在让 SHUTTLE-01 重连并实报其已载货状态，应由 SHUTTLE-01 跳过 Fetch 直接移动并放货完成
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        // 恢复模拟连接标记（通过重新 SyncDevices 或直接上报后触发连接事件）
        await fake.SyncDevicesAsync(
        [
            new DeviceEndpoint("CONVEYOR-01", DeviceKind.Conveyor, 5201),
            new DeviceEndpoint("LIFT-01", DeviceKind.Lift, 5301),
            new DeviceEndpoint("LIFT-02", DeviceKind.Lift, 5302),
            new DeviceEndpoint("SHUTTLE-01", DeviceKind.Shuttle, 5101),
            new DeviceEndpoint("SHUTTLE-02", DeviceKind.Shuttle, 5102),
        ], CancellationToken.None);
        fake.PushStatus(new DeviceStatus("SHUTTLE-01", DeviceType.Shuttle, DeviceState.Idle, new Position(2, 1, 1), 85, IsLoaded: true));
        fake.PostWakeup("prior-reconnected");

        var handled = 0;
        var pos = new Position(2, 1, 1);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && notifier.CompletedEvents.All(e => e.TaskId != taskId))
        {
            while (handled < fake.SentTasks.Count)
            {
                var (devId, corr, cmd, args) = fake.SentTasks[handled++];
                fake.PushAccepted(devId, corr);
                if (cmd == DeviceCommands.MoveTo)
                {
                    var json = System.Text.Json.JsonSerializer.SerializeToElement(args);
                    pos = new Position(json.GetProperty("row").GetInt32(), json.GetProperty("column").GetInt32(), 1);
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: true));
                }
                else if (cmd == DeviceCommands.Store)
                {
                    fake.PushStatus(new DeviceStatus(devId, DeviceType.Shuttle, DeviceState.Idle, pos, 84, IsLoaded: false));
                }
                fake.PushCompleted(devId, corr);
            }
            await Task.Delay(20);
        }

        Assert.Contains(notifier.CompletedEvents, e => e.TaskId == taskId);
        Assert.DoesNotContain(fake.SentTasks, s => s.DeviceId == "SHUTTLE-02");
        Assert.DoesNotContain(fake.SentTasks, s => s.Command == DeviceCommands.Fetch);
        Assert.Contains(fake.SentTasks, s => s.DeviceId == "SHUTTLE-01" && s.Command == DeviceCommands.Store);

        await engine.StopAsync(CancellationToken.None);
    }
```

- [ ] **Step 2: 运行该单测确认失败**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --no-build --filter "FullyQualifiedName~RequeuedTask_AfterRestartBeforePriorShuttleReports_WaitsForPriorShuttleWhenSnapshotShowsLoaded" }
```
Expected: FAIL（当前 `WcsEngine` 未查询 `DeviceStateSnapshot`，会直接误派给 `SHUTTLE-02`）。

- [ ] **Step 3: 修改 `WcsEngine.cs` 的 `DispatchQueuedTasksAsync` 增加持久化快照保护**

编辑 `WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs` 第 1112–1180 行：

1. 在 `using (var scope = _scopeFactory.CreateScope())` 内解析快照仓储：
   ```csharp
   var taskRepo = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
   var stepRepo = scope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
   var snapshotRepo = scope.ServiceProvider.GetRequiredService<IDeviceStateSnapshotRepository>();
   ```
2. 在 `if (!string.IsNullOrWhiteSpace(priorShuttleId))` 分支开头增加未实报快照检查：
   ```csharp
   if (!string.IsNullOrWhiteSpace(priorShuttleId))
   {
       var priorState = _stateStore.TryGet(priorShuttleId);
       if (priorState is null || !priorState.HasReported)
       {
           var persisted = await snapshotRepo.GetAsync(priorShuttleId, ct);
           if (persisted is { IsLoaded: true } or { InHoist: true })
           {
               // 持久化快照表明原穿梭车重启前处于载货或在轿厢状态，必须等待其重连实报后再恢复，严禁误派他车
               continue;
           }
       }

       if (priorState is { IsLoaded: true } or { InHoist: true })
       {
           if (busyShuttles.Contains(priorShuttleId)
               || !priorState.IsConnected
               || !priorState.HasReported
               || priorState.Position is null
               || priorState.State is DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
           {
               continue;
           }

           shuttleId = priorShuttleId;
           stages = _orchestrator.BuildStagesForRecovery(topology, task, shuttleId, blockedCargo);
       }
       else if (!busyShuttles.Contains(priorShuttleId)
           && priorState is
           {
               IsConnected: true,
               HasReported: true,
               Position: not null,
               State: not (DeviceRunState.Busy or DeviceRunState.Fault or DeviceRunState.Offline)
           })
       {
           var policy = _batteryScheduler.ResolvePolicy(priorShuttleId, globalPolicy, perDevice);
           if (_batteryScheduler.CanAcceptNewWork(priorState, policy))
           {
               shuttleId = priorShuttleId;
               stages = _orchestrator.BuildStagesForRecovery(topology, task, shuttleId, blockedCargo);
           }
       }
   }
   ```

- [ ] **Step 4: 验证新单测通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --no-build --filter "FullyQualifiedName~RequeuedTask_AfterRestartBeforePriorShuttleReports_WaitsForPriorShuttleWhenSnapshotShowsLoaded" }
```
Expected: PASS。

- [ ] **Step 5: 在 `WcsSimulatorEndToEndTests.cs` 新增 TCP 断线自动重连与跨 WCS 重启恢复两项 E2E 用例**

修改 `WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs`：

1. 在 `E2EHarness` 中增加以下辅助支持（保留既有 `StartAsync` 全部默认参数兼容）：
   - `public string DbName { get; init; }`
   - `public LayoutDraft Draft { get; init; }`
   - `public DeviceTcpServer TcpServer { get; private set; }`（允许重启 TCP 服务）
   - `StartAsync` 新增可选参数 `double travelSecondsPerCell = 0.04`（传给仿真参数与设置）
   - 新增 `StopSimulatorServerAsync()` 与 `RestartSimulatorServerAsync()`：停止当前 `TcpServer` 模拟模拟器进程断线，并在原端口集合上重新创建 `DeviceTcpServer` 与设备实例模拟模拟器重启恢复监听。
   - 新增 `RestartWcsEngineAsync()`：停止当前 `Engine`（触发停机刷库），销毁旧 `Services`，基于同一 `DbName` 重建 `ServiceProvider` 并启动新的 `WcsEngine`（保留运行中的 `TcpServer` 与真实 `Registry` 设备状态，模拟 WCS 进程独立重启）。

   ```csharp
   public async Task StopSimulatorServerAsync()
   {
       await TcpServer.DisposeAsync();
   }

   public async Task RestartSimulatorServerAsync(double chargeRatePerSecond = 50, int failOnTaskNumber = 0)
   {
       var simLayout = ToSimulatorLayout(Draft, chargeRatePerSecond, failOnTaskNumber, TravelSecondsPerCell);
       FaultInjector.Update(simLayout.Simulation.FaultInjection);
       Registry.Replace(DeviceFactory.Create(simLayout, FaultInjector));

       TcpServer = new DeviceTcpServer(
           NullLogger<DeviceTcpServer>.Instance,
           Registry,
           Options.Create(new SimulatorOptions { ListenAddress = "127.0.0.1" }));
       await TcpServer.StartAsync(Registry.Ports.ToList());
   }

   public async Task RestartWcsEngineAsync()
   {
       await Engine.StopAsync(CancellationToken.None);
       await Services.DisposeAsync();

       Services = BuildWcsServiceProvider(DbName);
       Engine = (WcsEngine)Services.GetRequiredService<IWcsEngineControl>();
       await Engine.StartAsync(CancellationToken.None);
       await WaitAllDevicesConnectedAsync();
   }
   ```

2. 在 `WcsSimulatorEndToEndTests` 末尾新增两项 E2E 测试：

```csharp
    [Fact]
    public async Task TcpDisconnectAndSimulatorRestart_AutoReconnectsAndCompletesRequeuedTask()
    {
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            travelSecondsPerCell: 0.35);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-DISC", "断线重连物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C04-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-DISC-1", item.Id, 1, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("disconnect-test");

        // 等待任务开始执行后，主动停止模拟器 TCP 服务模拟网络断开/容器停机
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var t = await tasks.GetByIdAsync(taskId);
            return t?.Status == TransferTaskStatus.Executing;
        });

        await harness.StopSimulatorServerAsync();

        // 验证引擎感知掉线：将受影响任务标记为 Failed（DEVICE_OFFLINE）并清空预约
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var t = await tasks.GetByIdAsync(taskId);
            var health = harness.Engine.GetHealthSnapshot();
            return t?.Status == TransferTaskStatus.Failed
                && health.ConnectedDeviceCount == 0
                && ctrl.ListReservations().Count == 0;
        });

        // 在相同端口重启模拟器，验证 DeviceClientManager 自动重连全部设备
        await harness.RestartSimulatorServerAsync();
        await harness.WaitUntilAsync(async sp =>
        {
            var health = harness.Engine.GetHealthSnapshot();
            if (health.ConnectedDeviceCount != health.TotalDeviceCount)
                return false;
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var devs = await ctrl.ListDevicesAsync();
            return devs.All(d => d.IsConnected && d.State == DeviceRunState.Idle);
        });

        // 重发失败任务并验证最终顺利完成闭环
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }
        harness.Engine.NotifyWakeup("requeue-after-reconnect");

        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var order = await relocation.GetByNoAsync(orderNo);
            return order?.Status == MoveOrderStatus.Completed;
        });
    }

    [Fact]
    public async Task RequeuedTask_AcrossWcsEngineRestart_RecoversFromLoadedShuttleAndCompletes()
    {
        // 第 1 步（Fetch）成功使穿梭车载货，第 2 步（MoveTo）触发故障注入
        await using var harness = await E2EHarness.StartAsync(
            CreateStandardDraft(),
            failOnTaskNumber: 2);

        long taskId;
        string orderNo;
        using (var scope = harness.Services.CreateScope())
        {
            var items = scope.ServiceProvider.GetRequiredService<IItemService>();
            var locations = scope.ServiceProvider.GetRequiredService<ILocationRepository>();
            var containers = scope.ServiceProvider.GetRequiredService<IContainerRepository>();
            var relocation = scope.ServiceProvider.GetRequiredService<IRelocationService>();
            var tasks = scope.ServiceProvider.GetRequiredService<ITransferTaskRepository>();
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var item = await items.CreateAsync("SKU-RSTRT", "跨重启恢复物料", "标准箱");
            var src = (await locations.GetByCodeAsync("R2-C01-L01"))!;
            var dst = (await locations.GetByCodeAsync("R2-C03-L01"))!;
            src.Occupy();
            var ctn = new Container("CTN-RSTRT-1", item.Id, 3, src.Id);
            await containers.AddAsync(ctn);
            await db.SaveChangesAsync();

            var order = await relocation.CreateAndStartAsync(ctn.Id, dst.Id, "e2e");
            orderNo = order.OrderNo;
            taskId = (await tasks.ListAllAsync()).Single().Id;
        }
        harness.Engine.NotifyWakeup("restart-recovery-e2e");

        // 等待任务在第 2 步失败，确认穿梭车已载货并进入故障态
        await harness.WaitUntilAsync(async sp =>
        {
            var tasks = sp.GetRequiredService<ITransferTaskRepository>();
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var t = await tasks.GetByIdAsync(taskId);
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return t?.Status == TransferTaskStatus.Failed && shuttle.IsLoaded;
        });

        // 关闭故障注入、人工清故障并重发回 Queued，随后重启 WCS 引擎进程
        harness.FaultInjector.Update(new FaultInjectionOptions { FailOnTaskNumber = 0, RandomFailureRate = 0 });
        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.ClearFaultAsync("SHUTTLE-01", "admin");
        }
        await harness.WaitUntilAsync(async sp =>
        {
            var ctrl = sp.GetRequiredService<IWcsControlService>();
            var shuttle = await ctrl.GetDeviceAsync("SHUTTLE-01");
            return shuttle.State == DeviceRunState.Idle && shuttle.IsLoaded;
        });

        using (var scope = harness.Services.CreateScope())
        {
            var ctrl = scope.ServiceProvider.GetRequiredService<IWcsControlService>();
            await ctrl.RequeueTaskAsync(taskId, "admin");
        }

        // 重启 WCS 引擎（释放旧引擎并刷出快照，启动全新引擎复用数据库）
        await harness.RestartWcsEngineAsync();
        harness.Engine.NotifyWakeup("after-wcs-restart");

        // 验证新引擎从已载货态继续移动放货，跳过重复 Fetch 并完成移库单
        await harness.WaitUntilAsync(async sp =>
        {
            var relocation = sp.GetRequiredService<IRelocationService>();
            var locations = sp.GetRequiredService<ILocationRepository>();
            var order = await relocation.GetByNoAsync(orderNo);
            var dst = await locations.GetByCodeAsync("R2-C03-L01");
            return order?.Status == MoveOrderStatus.Completed && dst?.Status == LocationStatus.Occupied;
        });

        using (var verifyScope = harness.Services.CreateScope())
        {
            var steps = verifyScope.ServiceProvider.GetRequiredService<ITaskStepRepository>();
            var allSteps = await steps.ListByTaskAsync(taskId);
            Assert.Single(allSteps, s => s.Command == DeviceCommands.Fetch);
            Assert.Contains(allSteps, s => s.Command == DeviceCommands.Store && s.Status == TaskStepStatus.Completed);
        }
    }
```

- [ ] **Step 6: 运行全部 `WcsDemo.Wcs.Tests` 验证通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsDemo.Wcs.Tests.csproj --no-build }
```
Expected: PASS（原有 35 个 + 新增 3 个 = 38 个测试全绿）。

- [ ] **Step 7: 提交 Task 4**

```powershell
git add WcsDemoSolution/src/WcsDemo.Wcs/Engine/WcsEngine.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsEngineTests.cs WcsDemoSolution/tests/WcsDemo.Wcs.Tests/WcsSimulatorEndToEndTests.cs
git commit -m "fix(wcs): 补强重发任务重启快照保护并新增 TCP 断线重连与跨重启 E2E 测试"
```

---

### Task 5: 设备模拟器遗留小债收口（相对路径回退与 `FileLayoutSource` 端到端反序列化单测）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`
- Create: `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceAndRegistrationTests.cs`

**Interfaces:**
- Consumes: `FileLayoutSource`、`SimulatorServiceCollectionExtensions.AddDeviceSimulator`、`SimulatorOptions`
- Produces: `SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(string filePath, string contentRootPath, string baseDirectory)` 与 `FileLayoutSourceAndRegistrationTests`

- [ ] **Step 1: 先编写 `FileLayoutSourceAndRegistrationTests.cs` 失败单测**

创建 `WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceAndRegistrationTests.cs`：

```csharp
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public sealed class FileLayoutSourceAndRegistrationTests
{
    [Fact]
    public async Task FileLayoutSource_LoadsDefaultLayoutJsonWithGridAndSimulationParameters()
    {
        var layoutPath = Path.Combine(AppContext.BaseDirectory, "layout.json");
        Assert.True(File.Exists(layoutPath), $"输出目录缺少示例布局文件：{layoutPath}");

        var source = new FileLayoutSource(layoutPath);
        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(1, layout!.Version);
        Assert.Equal(3, layout.Warehouse.Rows);
        Assert.Equal(4, layout.Warehouse.Columns);
        Assert.Equal(2, layout.Warehouse.Layers);
        Assert.NotNull(layout.Grid);
        Assert.Equal(24, layout.Grid!.Cells.Count);
        Assert.Equal(5, layout.Devices.Count);
        Assert.Contains(layout.Devices, d => d.DeviceId == "SHUTTLE-01" && d.DeviceType == DeviceType.Shuttle);
        Assert.Contains(layout.Devices, d => d.DeviceId == "LIFT-02" && d.DeviceType == DeviceType.Lift);
        Assert.Equal(1.0, layout.Simulation.TravelSecondsPerCell);
        Assert.Equal(90, layout.Simulation.TargetChargeLevel);
        Assert.Equal(0.01, layout.Simulation.FaultInjection.RandomFailureRate);
    }

    [Fact]
    public void ResolveLayoutFilePath_FallsBackToBaseDirectoryWhenMissingInContentRoot()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), $"wcs-sim-root-{Guid.NewGuid():N}");
        var baseDir = Path.Combine(Path.GetTempPath(), $"wcs-sim-base-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootDir);
        Directory.CreateDirectory(baseDir);

        try
        {
            var baseLayout = Path.Combine(baseDir, "layout.json");
            File.WriteAllText(baseLayout, "{}");

            // 当内容根（如仓库根目录）不存在 layout.json 时，回退到程序输出目录
            var resolvedFallback = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                "layout.json", rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(baseLayout), resolvedFallback);

            // 当内容根存在 layout.json 时，优先采用内容根路径
            var rootLayout = Path.Combine(rootDir, "layout.json");
            File.WriteAllText(rootLayout, "{}");
            var resolvedRoot = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                "layout.json", rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(rootLayout), resolvedRoot);

            // 绝对路径直接原样返回
            var resolvedAbsolute = SimulatorServiceCollectionExtensions.ResolveLayoutFilePath(
                baseLayout, rootDir, baseDir);
            Assert.Equal(Path.GetFullPath(baseLayout), resolvedAbsolute);
        }
        finally
        {
            Directory.Delete(rootDir, recursive: true);
            Directory.Delete(baseDir, recursive: true);
        }
    }
}
```

- [ ] **Step 2: 编译确认测试失败（`ResolveLayoutFilePath` 尚未定义）**

Run: `dotnet build WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj -p:UseSharedCompilation=false -m:1`
Expected: FAIL（`ResolveLayoutFilePath` 不存在）。

- [ ] **Step 3: 在 `SimulatorServiceCollectionExtensions.cs` 实现 `ResolveLayoutFilePath` 回退逻辑**

修改 `WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`：

1. 将第 37–41 行替换为：
   ```csharp
   var env = sp.GetRequiredService<IHostEnvironment>();
   var path = ResolveLayoutFilePath(options.Layout.FilePath, env.ContentRootPath, AppContext.BaseDirectory);
   return new FileLayoutSource(path);
   ```
2. 在类内新增静态辅助方法：
   ```csharp
   /// <summary>
   /// 解析布局文件路径：绝对路径原样使用；相对路径优先查内容根，若不存在则回退程序目录（兼容从仓库根运行模拟器）。
   /// </summary>
   public static string ResolveLayoutFilePath(string filePath, string contentRootPath, string baseDirectory)
   {
       if (Path.IsPathRooted(filePath))
           return Path.GetFullPath(filePath);

       var contentPath = Path.GetFullPath(filePath, contentRootPath);
       if (File.Exists(contentPath))
           return contentPath;

       var basePath = Path.GetFullPath(filePath, baseDirectory);
       return File.Exists(basePath) ? basePath : contentPath;
   }
   ```

- [ ] **Step 4: 运行模拟器全量测试验证通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --no-build }
```
Expected: PASS（原有 101 个 + 新增 2 个 = 103 个测试全绿）。

- [ ] **Step 5: 提交 Task 5**

```powershell
git add WcsDemoSolution/src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs WcsDemoSolution/tests/WcsDemo.DeviceSimulator.Tests/FileLayoutSourceAndRegistrationTests.cs
git commit -m "fix(simulator): 支持相对布局路径回退程序目录并补齐 FileLayoutSource 反序列化单测"
```

---

### Task 6: 前端生产构建按需引入与 `manualChunks` 拆包优化

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/vite.config.ts`

**Interfaces:**
- Consumes: `echarts/core`、`echarts/charts`、`echarts/components`、`echarts/renderers`、Vite `RollupOptions.output.manualChunks`
- Produces: 保持 `EChartPanel.vue` 对外 props（`option: EChartsCoreOption`、`height?: string`）100% 兼容，显著缩减 ECharts 打包体积并按库拆分为独立 vendor chunks

- [ ] **Step 1: 将 `EChartPanel.vue` 切换为 `echarts/core` 按需导入**

将 `WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue` 顶部脚本导入修改为：

```ts
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import * as echarts from 'echarts/core'
import type { ECharts, EChartsCoreOption } from 'echarts/core'
import { BarChart, LineChart, PieChart } from 'echarts/charts'
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { CanvasRenderer } from 'echarts/renderers'

echarts.use([BarChart, LineChart, PieChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer])
```

同时将 `WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue` 第 6 行类型导入同步更新为：

```ts
import type { EChartsCoreOption } from 'echarts/core'
```

- [ ] **Step 2: 在 `vite.config.ts` 配置 `manualChunks` 拆包策略**

将 `WcsDemoSolution/src/WcsDemo.Web/vite.config.ts` 更新为：

```ts
import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

const apiTarget = process.env.VITE_API_TARGET || 'http://localhost:5294'

export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (!id.includes('node_modules')) return undefined
          if (id.includes('echarts') || id.includes('zrender')) return 'echarts'
          if (id.includes('konva')) return 'konva'
          if (id.includes('@element-plus/icons-vue')) return 'element-plus-icons'
          if (id.includes('element-plus')) return 'element-plus'
          if (id.includes('@microsoft/signalr') || id.includes('axios')) return 'network'
          if (
            id.includes('vue-router') ||
            id.includes('pinia') ||
            id.includes('/vue/') ||
            id.includes('\\vue\\') ||
            id.includes('@vue/') ||
            id.includes('@vue\\')
          ) {
            return 'vue-vendor'
          }
          return undefined
        },
      },
    },
  },
  server: {
    host: '0.0.0.0',
    port: 5173,
    proxy: {
      '/api': {
        target: apiTarget,
        changeOrigin: true,
      },
      '/hubs': {
        target: apiTarget,
        changeOrigin: true,
        ws: true,
      },
    },
  },
})
```

- [ ] **Step 3: 运行前端类型检查、Lint、全量单测与生产构建**

Run:
```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web
npm run typecheck
if ($LASTEXITCODE -eq 0) { npm run lint }
if ($LASTEXITCODE -eq 0) { npm run test:run }
if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: `typecheck` / `lint` 0 错误，30 个测试文件 130 个用例全绿，`dist/assets/` 产出 `vue-vendor`、`echarts`（体积较整包大幅缩减）、`konva`、`element-plus`、`element-plus-icons`、`network` 独立分包。

- [ ] **Step 4: 提交 Task 6**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/components/common/EChartPanel.vue WcsDemoSolution/src/WcsDemo.Web/src/views/DashboardView.vue WcsDemoSolution/src/WcsDemo.Web/vite.config.ts
git commit -m "perf(web): 按需引入 ECharts 并配置 Vite manualChunks 生产拆包"
```

---

### Task 7: Docker 容器化镜像、Nginx 反代配置与一键 `docker-compose.yml`

**Files:**
- Create: `WcsDemoSolution/.dockerignore`
- Create: `WcsDemoSolution/docker/api.Dockerfile`
- Create: `WcsDemoSolution/docker/simulator.Dockerfile`
- Create: `WcsDemoSolution/docker/web.Dockerfile`
- Create: `WcsDemoSolution/docker/nginx.conf`
- Create: `WcsDemoSolution/docker/mysql/init.sql`
- Create: `docker-compose.yml`
- Create: `.env.example`
- Create: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs`

**Interfaces:**
- Consumes: `WcsDemoWebApi --healthcheck`（Task 2）、`Database:AutoMigrate`（Task 2）、`RuntimeSecurityValidator`（Task 2）、`SimulatorOptions`（`Simulator:ListenAddress` / `Simulator:Layout:Type` / `EndpointUrl` / `ApiKey`）、`WcsOptions`（`Wcs:SimulatorHost`）
- Produces: 四服务容器编排（`mysql`、`api`、`simulator`、`web`）、Nginx SignalR WebSocket 反代配置、环境变量模板及静态部署一致性单测

- [ ] **Step 1: 创建 `WcsDemoSolution/.dockerignore` 与 `WcsDemoSolution/docker/mysql/init.sql`**

创建 `WcsDemoSolution/.dockerignore`：

```gitignore
**/bin/
**/obj/
**/logs/
**/node_modules/
**/dist/
**/coverage/
.vs/
docs/
tests/
*.user
*.suo
```

创建 `WcsDemoSolution/docker/mysql/init.sql`：

```sql
-- 确保立库数据库默认采用 utf8mb4 字符集与排序规则
ALTER DATABASE `wcsdemo` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
```

- [ ] **Step 2: 创建三服务多阶段 Dockerfile 与 `nginx.conf`**

创建 `WcsDemoSolution/docker/api.Dockerfile`：

```dockerfile
# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 分层拷贝 csproj 以最大化依赖还原缓存命中
COPY src/WcsDemo.Contracts/WcsDemo.Contracts.csproj src/WcsDemo.Contracts/
COPY src/WcsDemo.Domain/WcsDemo.Domain.csproj src/WcsDemo.Domain/
COPY src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj src/WcsDemo.Infrastructure/
COPY src/WcsDemo.Wms/WcsDemo.Wms.csproj src/WcsDemo.Wms/
COPY src/WcsDemo.Wcs/WcsDemo.Wcs.csproj src/WcsDemo.Wcs/
COPY src/WcsDemoWebApi/WcsDemoWebApi.csproj src/WcsDemoWebApi/

RUN dotnet restore src/WcsDemoWebApi/WcsDemoWebApi.csproj

COPY src/WcsDemo.Contracts/ src/WcsDemo.Contracts/
COPY src/WcsDemo.Domain/ src/WcsDemo.Domain/
COPY src/WcsDemo.Infrastructure/ src/WcsDemo.Infrastructure/
COPY src/WcsDemo.Wms/ src/WcsDemo.Wms/
COPY src/WcsDemo.Wcs/ src/WcsDemo.Wcs/
COPY src/WcsDemoWebApi/ src/WcsDemoWebApi/

RUN dotnet publish src/WcsDemoWebApi/WcsDemoWebApi.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
RUN mkdir -p /app/logs && chown -R ${APP_UID}:${APP_UID} /app/logs

USER ${APP_UID}
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=6 \
    CMD ["dotnet", "WcsDemoWebApi.dll", "--healthcheck", "http://127.0.0.1:8080/health"]

ENTRYPOINT ["dotnet", "WcsDemoWebApi.dll"]
```

创建 `WcsDemoSolution/docker/simulator.Dockerfile`：

```dockerfile
# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/WcsDemo.Contracts/WcsDemo.Contracts.csproj src/WcsDemo.Contracts/
COPY src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj src/WcsDemo.DeviceSimulator/

RUN dotnet restore src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj

COPY src/WcsDemo.Contracts/ src/WcsDemo.Contracts/
COPY src/WcsDemo.DeviceSimulator/ src/WcsDemo.DeviceSimulator/

RUN dotnet publish src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
USER ${APP_UID}

ENV Simulator__ListenAddress=0.0.0.0
ENV Simulator__Layout__Type=Api
ENV Simulator__Layout__EndpointUrl=http://api:8080/api/v1/layouts/simulator

ENTRYPOINT ["dotnet", "WcsDemo.DeviceSimulator.dll"]
```

创建 `WcsDemoSolution/docker/nginx.conf`：

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 80;
    server_name _;

    root /usr/share/nginx/html;
    index index.html;

    client_max_body_size 10m;

    # 静态构建产物长缓存
    location /assets/ {
        expires 7d;
        add_header Cache-Control "public, immutable";
        try_files $uri =404;
    }

    # REST API 反向代理
    location /api/ {
        proxy_pass http://api:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }

    # SignalR Hub（支持 WebSocket / SSE / LongPolling）
    location /hubs/ {
        proxy_pass http://api:8080;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_cache_bypass $http_upgrade;
        proxy_buffering off;
        proxy_read_timeout 3600s;
        proxy_send_timeout 3600s;
    }

    # 健康检查透传
    location = /health {
        proxy_pass http://api:8080/health;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
    }

    # Vue Router History 模式兜底
    location / {
        try_files $uri $uri/ /index.html;
    }
}
```

创建 `WcsDemoSolution/docker/web.Dockerfile`：

```dockerfile
# syntax=docker/dockerfile:1
FROM node:18-alpine AS build
WORKDIR /web

COPY src/WcsDemo.Web/package.json src/WcsDemo.Web/package-lock.json ./
RUN npm ci

COPY src/WcsDemo.Web/ ./
RUN npm run build

FROM nginx:1.27-alpine AS runtime
COPY docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /web/dist /usr/share/nginx/html

EXPOSE 80
```

- [ ] **Step 3: 创建仓库根目录 `docker-compose.yml` 与 `.env.example`**

创建 `.env.example`：

```dotenv
# 复制为 .env 并按实际部署环境修改密码与密钥（请勿将 .env 提交到版本库）

# 前端入口暴露端口（默认 http://localhost:8080）
WEB_PORT=8080

# MySQL 数据库配置
MYSQL_ROOT_PASSWORD=wcs_root_change_me
MYSQL_DATABASE=wcsdemo
MYSQL_USER=wcs
MYSQL_PASSWORD=wcs_db_change_me

# JWT 签名密钥（生产环境必须至少 32 字节随机强密钥）
JWT_SIGNING_KEY=Replace-With-A-Random-Strong-Signing-Key-At-Least-32-Bytes!

# 设备模拟器拉取布局接口鉴权密钥（对应 X-Simulator-Key 请求头）
SIMULATOR_API_KEY=replace-with-simulator-api-key
```

创建 `docker-compose.yml`：

```yaml
services:
  mysql:
    image: mysql:8.0.36
    restart: unless-stopped
    environment:
      MYSQL_ROOT_PASSWORD: ${MYSQL_ROOT_PASSWORD:-wcs_root_demo_2026}
      MYSQL_DATABASE: ${MYSQL_DATABASE:-wcsdemo}
      MYSQL_USER: ${MYSQL_USER:-wcs}
      MYSQL_PASSWORD: ${MYSQL_PASSWORD:-wcs_db_demo_2026}
    command:
      - --character-set-server=utf8mb4
      - --collation-server=utf8mb4_unicode_ci
    volumes:
      - mysql_data:/var/lib/mysql
      - ./WcsDemoSolution/docker/mysql/init.sql:/docker-entrypoint-initdb.d/init.sql:ro
    healthcheck:
      test: ["CMD-SHELL", "mysqladmin ping -h 127.0.0.1 -uroot -p$$MYSQL_ROOT_PASSWORD --silent"]
      interval: 5s
      timeout: 5s
      retries: 20
      start_period: 15s
    networks:
      - wcs_net

  api:
    build:
      context: ./WcsDemoSolution
      dockerfile: docker/api.Dockerfile
    restart: unless-stopped
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      ASPNETCORE_HTTP_PORTS: "8080"
      Database__AutoMigrate: "true"
      Identity__SeedDefaultAdmin: "true"
      ConnectionStrings__WcsDatabase: "server=mysql;port=3306;database=${MYSQL_DATABASE:-wcsdemo};user=${MYSQL_USER:-wcs};password=${MYSQL_PASSWORD:-wcs_db_demo_2026}"
      Jwt__SigningKey: "${JWT_SIGNING_KEY:-WcsDemo-Docker-Demo-Signing-Key-Change-In-Prod-2026!}"
      SimulatorAuth__ApiKey: "${SIMULATOR_API_KEY:-wcsdemo-simulator-key-2026}"
      Wcs__Enabled: "true"
      Wcs__SimulatorHost: "simulator"
    volumes:
      - api_logs:/app/logs
    depends_on:
      mysql:
        condition: service_healthy
    healthcheck:
      test: ["CMD", "dotnet", "WcsDemoWebApi.dll", "--healthcheck", "http://127.0.0.1:8080/health"]
      interval: 10s
      timeout: 5s
      retries: 10
      start_period: 20s
    networks:
      - wcs_net

  simulator:
    build:
      context: ./WcsDemoSolution
      dockerfile: docker/simulator.Dockerfile
    restart: unless-stopped
    environment:
      Simulator__ListenAddress: "0.0.0.0"
      Simulator__Layout__Type: "Api"
      Simulator__Layout__EndpointUrl: "http://api:8080/api/v1/layouts/simulator"
      Simulator__Layout__ApiKey: "${SIMULATOR_API_KEY:-wcsdemo-simulator-key-2026}"
    depends_on:
      api:
        condition: service_healthy
    networks:
      - wcs_net

  web:
    build:
      context: ./WcsDemoSolution
      dockerfile: docker/web.Dockerfile
    restart: unless-stopped
    ports:
      - "${WEB_PORT:-8080}:80"
    depends_on:
      api:
        condition: service_healthy
    networks:
      - wcs_net

volumes:
  mysql_data:
  api_logs:

networks:
  wcs_net:
    driver: bridge
```

- [ ] **Step 4: 编写部署配置一致性测试 `DockerDeploymentConfigTests.cs`**

创建 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs`：

```csharp
using WcsDemoWebApi.Common;
using Xunit;

namespace WcsDemoWebApi.Tests;

/// <summary>校验 Docker Compose、Dockerfile、Nginx 反代与环境变量模板的契约一致性，防止部署配置漂移。</summary>
public sealed class DockerDeploymentConfigTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试目录向上定位仓库根目录（缺少 docker-compose.yml）");
    }

    [Fact]
    public void DockerArtifacts_AllRequiredFilesExist()
    {
        var root = FindRepoRoot();
        var requiredFiles = new[]
        {
            "docker-compose.yml",
            ".env.example",
            "WcsDemoSolution/.dockerignore",
            "WcsDemoSolution/docker/api.Dockerfile",
            "WcsDemoSolution/docker/simulator.Dockerfile",
            "WcsDemoSolution/docker/web.Dockerfile",
            "WcsDemoSolution/docker/nginx.conf",
            "WcsDemoSolution/docker/mysql/init.sql",
        };

        foreach (var relativePath in requiredFiles)
        {
            var fullPath = Path.Combine(root, relativePath);
            Assert.True(File.Exists(fullPath), $"缺少部署文件：{relativePath}");
        }
    }

    [Fact]
    public void NginxConfig_SupportsSpaApiAndSignalRWebSocketUpgrade()
    {
        var nginx = File.ReadAllText(Path.Combine(FindRepoRoot(), "WcsDemoSolution/docker/nginx.conf"));

        Assert.Contains("location /api/", nginx);
        Assert.Contains("location /hubs/", nginx);
        Assert.Contains("proxy_pass http://api:8080;", nginx);
        Assert.Contains("proxy_http_version 1.1;", nginx);
        Assert.Contains("proxy_set_header Upgrade $http_upgrade;", nginx);
        Assert.Contains("proxy_set_header Connection $connection_upgrade;", nginx);
        Assert.Contains("proxy_buffering off;", nginx);
        Assert.Contains("try_files $uri $uri/ /index.html;", nginx);
    }

    [Fact]
    public void DockerCompose_AlignsServiceNamesEnvKeysAndNonDefaultProductionKey()
    {
        var compose = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

        Assert.Contains("image: mysql:8.0.36", compose);
        Assert.Contains("Database__AutoMigrate: \"true\"", compose);
        Assert.Contains("ConnectionStrings__WcsDatabase:", compose);
        Assert.Contains("Jwt__SigningKey:", compose);
        Assert.Contains("SimulatorAuth__ApiKey:", compose);
        Assert.Contains("Wcs__SimulatorHost: \"simulator\"", compose);
        Assert.Contains("Simulator__ListenAddress: \"0.0.0.0\"", compose);
        Assert.Contains("Simulator__Layout__Type: \"Api\"", compose);
        Assert.Contains("Simulator__Layout__EndpointUrl: \"http://api:8080/api/v1/layouts/simulator\"", compose);
        Assert.Contains("Simulator__Layout__ApiKey:", compose);
        Assert.Contains("${WEB_PORT:-8080}:80", compose);
        Assert.DoesNotContain(RuntimeSecurityValidator.DefaultPlaceholderSigningKey, compose);
    }
}
```

- [ ] **Step 5: 运行 `WcsDemoWebApi.Tests` 验证部署一致性测试通过**

Run:
```powershell
dotnet build WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --no-build }
```
Expected: PASS（30 + 3 = 33 个用例全绿）。

- [ ] **Step 6: 提交 Task 7**

```powershell
git add WcsDemoSolution/.dockerignore WcsDemoSolution/docker/ docker-compose.yml .env.example WcsDemoSolution/tests/WcsDemoWebApi.Tests/DockerDeploymentConfigTests.cs
git commit -m "chore(docker): 新增多阶段 Dockerfile、Nginx SignalR 反代配置与一键 Docker Compose 编排"
```

---

### Task 8: GitHub Actions CI、MIT `LICENSE`、完整 `README.md` 与全量回归收尾

**Files:**
- Create: `.github/workflows/ci.yml`
- Create: `LICENSE`
- Modify: `README.md`
- Modify: `WcsDemoSolution/docs/progress.md`（仅在最终合并收尾阶段同步更新）
- Modify: `CLAUDE.md`（仅在最终合并收尾阶段同步更新）

**Interfaces:**
- Consumes: 全量 `.NET 10` 解决方案（`WcsDemoSolution/WcsDemoSolution.slnx`）、`WcsDemoSolution/src/WcsDemo.Web`、`docker-compose.yml`、设计文档 §9/§10/§12
- Produces: GitHub Actions CI 流水线、MIT 开源许可证、面向求职演示与开源社区的完整 `README.md`

- [ ] **Step 1: 创建 `.github/workflows/ci.yml`**

创建 `.github/workflows/ci.yml`：

```yaml
name: CI

on:
  push:
    branches: [ main ]
  pull_request:
    branches: [ main ]

concurrency:
  group: ${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true

jobs:
  backend:
    name: Backend (.NET 10 + MySQL 8)
    runs-on: ubuntu-latest
    services:
      mysql:
        image: mysql:8.0.36
        env:
          MYSQL_ROOT_PASSWORD: wcs_ci_root_password
          MYSQL_DATABASE: wcsdemo
        ports:
          - 3306:3306
        options: >-
          --health-cmd="mysqladmin ping -h 127.0.0.1 -uroot -pwcs_ci_root_password --silent"
          --health-interval=5s
          --health-timeout=5s
          --health-retries=20

    steps:
      - name: Checkout repository
        uses: actions/checkout@v4

      - name: Setup .NET 10
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: "10.0.x"

      - name: Restore backend dependencies
        run: dotnet restore WcsDemoSolution/WcsDemoSolution.slnx

      - name: Build backend solution
        run: dotnet build WcsDemoSolution/WcsDemoSolution.slnx -c Release --no-restore

      - name: Run full backend tests (including real MySQL integration tests)
        env:
          WCS_TEST_MYSQL_CONNECTION: "server=127.0.0.1;port=3306;user=root;password=wcs_ci_root_password;"
        run: dotnet test WcsDemoSolution/WcsDemoSolution.slnx -c Release --no-build --verbosity normal

      - name: Verify MySQL integration tests executed
        env:
          WCS_TEST_MYSQL_CONNECTION: "server=127.0.0.1;port=3306;user=root;password=wcs_ci_root_password;"
        run: dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj -c Release --no-build --filter "Category=MySqlIntegration"

  frontend:
    name: Frontend (Vue 3 + TypeScript)
    runs-on: ubuntu-latest
    defaults:
      run:
        working-directory: WcsDemoSolution/src/WcsDemo.Web

    steps:
      - name: Checkout repository
        uses: actions/checkout@v4

      - name: Setup Node.js 18
        uses: actions/setup-node@v4
        with:
          node-version: "18"
          cache: "npm"
          cache-dependency-path: WcsDemoSolution/src/WcsDemo.Web/package-lock.json

      - name: Install frontend dependencies
        run: npm ci

      - name: Typecheck
        run: npm run typecheck

      - name: Lint
        run: npm run lint

      - name: Unit tests
        run: npm run test:run

      - name: Production build
        run: npm run build

  docker:
    name: Docker Compose Validate & Build
    runs-on: ubuntu-latest
    needs: [ backend, frontend ]

    steps:
      - name: Checkout repository
        uses: actions/checkout@v4

      - name: Validate docker-compose.yml syntax
        run: docker compose config -q

      - name: Build all service images
        run: docker compose build
```

- [ ] **Step 2: 创建 MIT `LICENSE`**

创建仓库根目录 `LICENSE`（标准 MIT License 文本，版权年份 `2026`）。

- [ ] **Step 3: 编写完整中文 `README.md`**

替换仓库根目录 `README.md`，必须包含以下完整章节（严禁占位符或省略）：
1. **项目简介与定位**：WCS（仓库控制系统）+ WMS（仓库管理系统）一体四向穿梭车立库项目，独立 TCP 设备模拟器、零真实 PLC 依赖、前后端分离与数字孪生建模监控。
2. **核心特性**：四向穿梭车 2D 网格建模与热重载、多车 BFS 路径规划与 2 格前瞻空间预约（相向禁止 + 60s 超时改道）、多提升机轿厢/井道原子预留、载货可达性校验与自动清障/LIFO 恢复、穿梭车电量仿真与自动充放电/充满离桩、JWT + RBAC 权限与操作审计、SignalR 实时推送与 ECharts 仪表盘。
3. **系统架构图（Mermaid `flowchart LR`）**：Vue 3 + Nginx ↔ `WcsDemoWebApi`（WMS / WCS / Devices / SignalR）↔ MySQL 8，以及 WebApi ↔ TCP 自定义协议（4 字节大端长度前缀 + JSON）↔ `WcsDemo.DeviceSimulator`。
4. **技术栈与解决方案目录**：完整列出后端（.NET 10 / EF Core 9 + Pomelo / MySQL 8 / Identity + JWT / Serilog / SignalR）、前端（Vue 3 / TypeScript / Vite / Element Plus / Pinia / Konva.js / ECharts）、测试与部署清单。
5. **一键启动（Docker Compose）**：
   - `cp .env.example .env`（或直接使用演示默认值）
   - `docker compose up -d`
   - 访问 `http://localhost:8080`，默认管理员账号 `admin` / `Admin@123`
   - 常用运维命令（查看日志、模拟 `docker compose stop simulator` 断线重连、`docker compose down -v` 清理重置）。
6. **本地开发运行指南**：MySQL 准备、后端 WebApi 启动、DeviceSimulator 启动（`File` / `Api` 模式切换）、前端 `npm run dev` 启动及代理说明。
7. **完整功能演示脚本（严格对齐设计文档 §10 的 8 步）**：空仓大屏 → 2D 建模发布与模拟器热重载 → 入库与多车避碰 → 同层/跨层移库 → 盲巷阻挡自动清障与 LIFO 恢复 → 低电量自动充电与充满离桩 → 故障注入与清故障重发 → 通道占用超时改道。
8. **核心 REST API 与 SignalR 事件速查**：按认证/布局/WMS 单据与库存/WCS 任务与设备/系统管理分组列出端点前缀与 `/hubs/monitor` 8 类推送事件。
9. **自动化测试**：列出后端 7 个测试项目 + 前端 Vitest 运行命令、真实 MySQL 集成测试触发方式（`WCS_TEST_MYSQL_CONNECTION` 或本地 Docker Testcontainers）。
10. **演进方向（对齐设计文档 §12）**：API 与调度引擎拆分为独立 Worker + Redis Stream、多设备并行调度、3D 可视化（Three.js）、对接真实 PLC 驱动插件。

- [ ] **Step 4: 执行全量后端 + 前端最终回归验证**

运行全量后端编译与测试：
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build }
```

运行全量前端检查与构建：
```powershell
Set-Location WcsDemoSolution/src/WcsDemo.Web
npm run typecheck
if ($LASTEXITCODE -eq 0) { npm run lint }
if ($LASTEXITCODE -eq 0) { npm run test:run }
if ($LASTEXITCODE -eq 0) { npm run build }
```

Expected:
- 后端：Contracts 30 + Domain 144 + Infrastructure 40（+ 4 个 MySQL 集成测试，在有 MySQL/Docker 时全绿，离线时显式 Skip）+ Wms 69 + Wcs 38 + WebApi 33 + DeviceSimulator 103 = **457 个离线用例全绿**（CI 环境含 MySQL 共 **461 个后端用例全绿**），0 失败；
- 前端：30 个测试文件 **130 个用例全绿**，`typecheck` / `lint` / `build` 0 错误，且生产构建输出独立 vendor chunks。

- [ ] **Step 5: 提交 Task 8**

```powershell
git add .github/workflows/ci.yml LICENSE README.md
git commit -m "docs(ci): 新增 GitHub Actions CI、MIT 许可证与完整项目 README"
```

- [ ] **Step 6: 合并主干后同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`**

按 `.agents/rules/phase-workflow.md` 第 4 条规范，待分支终审通过并合并回 `main` 后：
- 更新 `WcsDemoSolution/docs/progress.md`：标记阶段 8 为 `✅ 完成（2026年12月XX日）`，更新测试总数、交付摘要、关键裁决记录并清理已偿还技术债；
- 更新 `CLAUDE.md`：「当前阶段」同步阶段 8 完成状态与全量测试统计。

---

## Self-Review Checklist（计划自检）

- **Spec 覆盖**：设计文档 §1（一键启动）、§3（`docker/` 目录与依赖方向）、§9（自动迁移、Testcontainers MySQL、Nginx SignalR WebSocket 反代、GitHub Actions CI、MIT LICENSE、README）、§10（8 步演示脚本）、§12（演进方向）与 `progress.md` 全部阶段 8 待办项均已一一映射至 Task 1–8。
- **无占位符检查**：所有新增与修改代码、Dockerfile、Nginx、Docker Compose、CI 配置均给出完整可执行内容，无 `TODO`/`TBD`/省略占位。
- **契约与类型一致性**：
  - `IDeviceStateSnapshotRepository.GetAsync(string, CancellationToken)` 与 `WcsDemo.Domain/Wcs/Repositories/DeviceStateSnapshotRepository.cs` 签名完全一致；
  - `DatabaseInitializer.MigrateAsync` 位于 `WcsDemo.Infrastructure.Persistence`，仅在 `db.Database.IsRelational()` 为真时执行，兼容既有 `WcsWebApiFactory` InMemory 测试；
  - `RuntimeSecurityValidator.DefaultPlaceholderSigningKey` 与 `WcsDemoWebApi/appsettings.json` 默认占位值逐字一致，且 `docker-compose.yml` 默认演示密钥与之不同且 ≥ 32 字节，避免开箱即阻断；
  - 全部环境变量键名（`Database__AutoMigrate`、`ConnectionStrings__WcsDatabase`、`Jwt__SigningKey`、`SimulatorAuth__ApiKey`、`Wcs__SimulatorHost`、`Simulator__ListenAddress`、`Simulator__Layout__Type`、`Simulator__Layout__EndpointUrl`、`Simulator__Layout__ApiKey`）与 .NET 配置绑定逐字一致。
