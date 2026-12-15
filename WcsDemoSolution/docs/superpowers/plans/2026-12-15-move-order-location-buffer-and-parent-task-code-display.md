# 移库路径编码、关联父任务号及同源 `#数字` 展示修复实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 将移库单管理页面移库路径中的库位/缓冲位编码、移库单关联父任务号、任务中心父任务号（以及同源的库存暂存位/库存流水缓冲位/实时监控告警父任务）全部改为展示真实业务编码与真实任务号，消除 `#数字` 内部主键暴露，并兼容历史布局重建后的历史单据。

**Architecture:** 坚持**零数据库迁移**与后端向后兼容原则。通过为 `ILayoutRepository` 增加跨版本批量缓冲位查询、为 `ITransferTaskRepository` 增加批量按 ID / 按单号查询，在后端 DTO 末尾以可选默认值字段追加 `SourceLocationCode` / `SourceBufferCode` / `TargetLocationCode` / `TargetBufferCode`、`ParentTaskNo`、`StagingBufferCode` / `OriginalLocationCode` / `StagedByTaskNo`、`FromBufferCode` / `ToBufferCode` 及实时事件 `ParentTaskNo`；历史移库单若因布局重建导致旧 `LocationId` 在 `Locations` 表已被清空，自动按 `OrderNo` 从 1:1 对应的 `TransferTask` 回溯真实 `SourceCode` / `TargetCode`。前端优先展示后端返回的编码与任务号，仅在极端缺失时回退至本地映射或 `#ID` 兜底，并加宽任务号列宽与支持按父任务号搜索/跳转。

**Tech Stack:** .NET 10 / ASP.NET Core Web API / EF Core 9 / xUnit；Vue 3 / TypeScript / Element Plus / Pinia / Vitest。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md` 及本计划根因评估章节。

## Global Constraints

- **零数据库迁移**：严禁修改数据库表结构或新增 EF Core 迁移，最终需通过 `dotnet ef migrations has-pending-model-changes --no-build` 校验。
- **架构依赖方向不变**：`WcsDemo.Domain` 保持零外部依赖，仅在既有仓储接口扩展只读批量查询方法；`WcsDemo.Infrastructure` 实现仓储；`WcsDemo.Wms` / `WcsDemoWebApi` 负责聚合视图与 DTO 映射。
- **API 100% 向后兼容**：所有新增 C# record 属性置于参数列表末尾且提供 `= null` 默认值，保留既有 `Id` 字段（`SourceLocationId`、`SourceBufferId`、`TargetLocationId`、`TargetBufferId`、`ParentTaskId` 等）不被移除或改名。
- **禁止 N+1 查询**：列表接口（移库单列表、任务列表、容器列表、库存流水列表）必须批量收集去重 ID 后一次查询字典映射。
- **Shell 与测试环境规范**：Windows PowerShell 5.1 不使用 `&&`；沙箱构建附带 `-p:UseSharedCompilation=false -m:1`；`dotnet test` 在沙箱外执行；所有 `git commit` 消息正文必须为简体中文（保留 Conventional Commits 英文前缀）。
- **文档与注释使用中文**：新增代码注释、错误提示与测试名称均使用简体中文。

---

## 问题根因评估摘要

| 序号 | 问题位置 | 当前表现 | 根本原因 | 解决方案 |
| --- | --- | --- | --- | --- |
| 1 | 移库单管理页 — 移库路径「缓冲位」 | 始终显示 `缓冲位 #数字` | `MoveOrdersController.MoveOrderLineResponse` 未返回缓冲位编码；前端 `MoveOrdersView.vue` 直接拼接 `` `缓冲位 #${bufferId}` `` | `BufferPositions` 按布局版本永久保留历史记录；新增 `ILayoutRepository.ListBufferPositionsByIdsAsync` 批量查询真实 `Code`，经 `SourceBufferCode` / `TargetBufferCode` 返回 |
| 2 | 移库单管理页 — 移库路径「库位」 | 历史单据或未命中映射时显示 `库位 #数字` | ① `MoveOrderLineResponse` 未返回库位编码，依赖前端 `locationMap` 反查；② `LayoutService.RebuildLocationsAsync` 每次发布/回滚布局均会清空并重建 `Locations` 表与自增主键，导致历史 `MoveOrderLine` 的 `LocationId` 在当前表不存在 | 后端先按 `ILocationRepository.ListByIdsAsync` 查询当前 `Locations` 编码；未命中的历史库位按 `OrderNo` 批量回溯同单号单行 `TransferTask.SourceCode` / `TargetCode`（任务表持久化保存真实编码） |
| 3 | 移库单管理页 — 「关联父任务」（列表 + 详情抽屉） | 显示 `#数字` | `MoveOrderResponse` 仅有 `ParentTaskId` 无 `ParentTaskNo`；列宽仅 `110px` | 后端批量调用 `ITransferTaskRepository.ListByIdsAsync` 填充 `ParentTaskNo`；前端展示真实任务号（放宽列宽至 `min-width="195"`），点击可跳转任务中心按父任务号过滤 |
| 4 | 任务中心页 — 「父任务」（列表 + 详情抽屉） | 显示 `#数字` | `TransferTaskResponse` 仅有 `ParentTaskId` 无 `ParentTaskNo`；列宽仅 `85px`；若仅在前端用当前页 `tasks` 列表反查，在按类型/状态筛选或超过 `take` 条数时父任务不在列表中仍会退回 `#数字` | 后端 `TasksController` 先复用当前结果集字典，对缺失的 `ParentTaskId` 一次性批量查询 `ListByIdsAsync` 填充 `ParentTaskNo`；前端展示真实父任务号（列宽 `195px`）、支持搜索框按 `parentTaskNo` 过滤，并在 `TaskDetailDrawer` 基础信息补充关联父任务号 |
| 5 | 同源延伸排查 — 库存管理页（在库容器暂存位/原库位/关联任务、库存流水缓冲位）与实时告警流（`RelocationCreated`） | `InventoryView.vue` 显示 `缓冲位 #id（原库位 #id）`、`#stagedByTaskId`；`devices.ts` 告警显示 `（父任务 #id）` | `ContainerView` 缺 `StagingBufferCode` / `OriginalLocationCode` / `StagedByTaskNo`；`InventoryTransactionView` 缺 `FromBufferCode` / `ToBufferCode`；`RelocationCreatedEvent` 缺 `ParentTaskNo` | 复用 Task 1 的批量仓储方法在 `InventoryService` 补齐全部编码/任务号，在 `RelocationCreatedEvent` 追加可选 `ParentTaskNo`（`RelocationService` 手头已有 `parentTask.TaskNo`，零额外查询），前端同步替换 |

> **说明（范围边界）**：排查同时发现 `InboundOrdersView.vue` 与 `OutboundOrdersView.vue` 详情抽屉中若存在跨布局重建前的历史入/出库单，其 `locationDisplay(locationId)` 也会因旧 `LocationId` 被删而回退为 `库位 #数字`（且多行入/出库单与任务为 1 对 N 关系，无法仅靠单号唯一回溯）。本次计划严格聚焦用户指出的移库单、任务中心及同源的清障/暂存/缓冲位链路；如后续需要对历史入/出库单保存库位编码快照，可单独评估小迁移方案。

---

## 文件变更总览（File Structure）

| 层级 | 文件路径 | 职责 |
| --- | --- | --- |
| Domain | `WcsDemoSolution/src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs` | 新增 `ListBufferPositionsByIdsAsync` 批量按主键查询缓冲位（跨版本） |
| Domain | `WcsDemoSolution/src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs` | `ITransferTaskRepository` 新增 `ListByIdsAsync` 与 `ListByOrderNosAsync` |
| Domain | `WcsDemoSolution/src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs` | `RelocationCreatedEvent` 末尾追加可选 `string? ParentTaskNo = null` |
| Infrastructure | `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs` | 实现 `ListBufferPositionsByIdsAsync` |
| Infrastructure | `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs` | 实现 `ListByIdsAsync` 与 `ListByOrderNosAsync` |
| WMS | `WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs` | `ContainerView` / `InventoryTransactionView` 追加编码与任务号字段并批量解析 |
| WMS | `WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs` | `NotifyRelocationTasksAsync` 透传 `parentTask.TaskNo` 到 `RelocationCreatedEvent` |
| WebApi | `WcsDemoSolution/src/WcsDemoWebApi/Controllers/MoveOrdersController.cs` | 扩展 `MoveOrderResponse` / `MoveOrderLineResponse` 并批量解析库位/缓冲位/父任务号（含历史库位回溯） |
| WebApi | `WcsDemoSolution/src/WcsDemoWebApi/Controllers/TasksController.cs` | 扩展 `TransferTaskResponse` 并批量/单条解析 `ParentTaskNo` |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts` | 同步扩展 `MoveOrderDto`、`MoveOrderLineDto`、`ContainerViewDto`、`InventoryTransactionViewDto` |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts` | 同步扩展 `TransferTaskDto`（`parentTaskNo`） |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts` | 同步扩展 `RelocationCreatedEvent`（`parentTaskNo`） |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue` | 路径优先展示库位/缓冲位真实编码，关联父任务展示真实任务号并支持点击跳转 |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue` | 父任务列展示真实任务号、加宽列宽、支持点击查看/定位及关键词按父任务号过滤 |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue` | 基础信息补充「关联父任务」真实任务号展示 |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue` | 暂存位/原库位/清障关联任务/库存流水缓冲位全部改为展示真实编码与任务号 |
| Frontend | `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts` | `RelocationCreated` 告警详情优先展示 `parentTaskNo` |
| Tests | 后端 6 个测试文件 + 前端 4 个 Vitest 测试文件 | 覆盖全部新增仓储、服务、API、组件与 Store 逻辑 |

---

### Task 1: 仓储批量按主键与单号查询能力（Domain + Infrastructure）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs:53-60`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs:101-113`
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs:4-37`
- Modify: `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs:7-83`
- Test: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/LayoutAndSnapshotRepositoryTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`

**Interfaces:**
- Consumes: 现有 `WcsDbContext.BufferPositions`、`WcsDbContext.TransferTasks`
- Produces:
  - `ILayoutRepository.ListBufferPositionsByIdsAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default)` → `Task<IReadOnlyList<BufferPosition>>`
  - `ITransferTaskRepository.ListByIdsAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default)` → `Task<IReadOnlyList<TransferTask>>`
  - `ITransferTaskRepository.ListByOrderNosAsync(IEnumerable<string> orderNos, CancellationToken cancellationToken = default)` → `Task<IReadOnlyList<TransferTask>>`

- [ ] **Step 1: 为仓储新方法编写失败单元测试**

在 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/LayoutAndSnapshotRepositoryTests.cs` 的 `LayoutRepositoryTests` 类末尾追加：

```csharp
    [Fact]
    public async Task ListBufferPositionsByIdsAsync_ReturnsAcrossLayoutVersionsAndHandlesEmptyInput()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();

        var repository = new LayoutRepository(db);
        var v1 = new LayoutVersion(warehouse.Id, 1, """{"v":1}""");
        var v2 = new LayoutVersion(warehouse.Id, 2, """{"v":2}""");
        await repository.AddVersionAsync(v1);
        await repository.AddVersionAsync(v2);
        await db.SaveChangesAsync();

        var bufV1 = new BufferPosition(v1.Id, "BUF-V1-L1", layer: 1, row: 3, column: 3, capacity: 1);
        var bufV2 = new BufferPosition(v2.Id, "BUF-V2-L1", layer: 1, row: 3, column: 4, capacity: 1);
        var bufUnused = new BufferPosition(v2.Id, "BUF-V2-L2", layer: 2, row: 3, column: 4, capacity: 1);
        await repository.AddBufferPositionsAsync([bufV1, bufV2, bufUnused]);
        await db.SaveChangesAsync();

        Assert.Empty(await repository.ListBufferPositionsByIdsAsync([]));

        var matched = await repository.ListBufferPositionsByIdsAsync([bufV2.Id, bufV1.Id, bufV1.Id, 999999]);
        Assert.Equal(new[] { "BUF-V1-L1", "BUF-V2-L1" }, matched.Select(x => x.Code).ToArray());
    }
```

在 `WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs` 的 `TaskRepositoryTests` 类末尾追加：

```csharp
    [Fact]
    public async Task ListByIdsAsync_And_ListByOrderNosAsync_BatchQueryDeduplicatesAndHandlesEmpty()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var t1 = new TransferTask("TSK-B1", TransferTaskType.Move, 50, "R2-C01-L01", "R2-C02-L01", "MOV-001");
        var t2 = new TransferTask("TSK-B2", TransferTaskType.Clearance, 80, "R2-C03-L01", "BUF-L1-R3-C3", "CLR-001");
        var t3 = new TransferTask("TSK-B3", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R2-C04-L01", "IN-001");
        await repository.AddAsync(t1);
        await repository.AddAsync(t2);
        await repository.AddAsync(t3);
        await db.SaveChangesAsync();

        Assert.Empty(await repository.ListByIdsAsync([]));
        Assert.Empty(await repository.ListByOrderNosAsync(["", "   "]));

        var byIds = await repository.ListByIdsAsync([t2.Id, t1.Id, t1.Id, 999999]);
        Assert.Equal(new[] { "TSK-B1", "TSK-B2" }, byIds.Select(x => x.TaskNo).ToArray());

        var byOrders = await repository.ListByOrderNosAsync(["CLR-001", "MOV-001", "MOV-001", " ", "UNKNOWN"]);
        Assert.Equal(new[] { "TSK-B1", "TSK-B2" }, byOrders.Select(x => x.TaskNo).ToArray());
    }
```

- [ ] **Step 2: 运行构建确认新测试编译失败（TDD 红灯）**

Run (PowerShell):
```powershell
dotnet build WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj -p:UseSharedCompilation=false -m:1
```
Expected: FAIL，提示 `ListBufferPositionsByIdsAsync`、`ListByIdsAsync`、`ListByOrderNosAsync` 未定义。

- [ ] **Step 3: 在 Domain 接口与 Infrastructure 仓储中实现批量查询方法**

1. 在 `WcsDemoSolution/src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs` 末尾 `ListBufferPositionsAsync` 下追加：

```csharp
    /// <summary>按主键批量查询缓冲位（跨布局版本，供历史移库单与库存流水解析真实编码）。</summary>
    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);
```

2. 在 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs` 末尾 `ListBufferPositionsAsync` 下追加：

```csharp
    public async Task<IReadOnlyList<BufferPosition>> ListBufferPositionsByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.BufferPositions
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }
```

3. 在 `WcsDemoSolution/src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs` 的 `ITransferTaskRepository` 中追加：

```csharp
    /// <summary>按主键批量查询搬运任务（用于关联父任务号解析）。</summary>
    Task<IReadOnlyList<TransferTask>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);

    /// <summary>按关联业务单号批量查询搬运任务（用于历史移库单/流水编码回溯）。</summary>
    Task<IReadOnlyList<TransferTask>> ListByOrderNosAsync(
        IEnumerable<string> orderNos,
        CancellationToken cancellationToken = default);
```

4. 在 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs` 的 `TransferTaskRepository` 中实现：

```csharp
    public async Task<IReadOnlyList<TransferTask>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default)
    {
        var idSet = ids.ToHashSet();
        if (idSet.Count == 0)
            return [];

        return await db.TransferTasks
            .Where(x => idSet.Contains(x.Id))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferTask>> ListByOrderNosAsync(
        IEnumerable<string> orderNos,
        CancellationToken cancellationToken = default)
    {
        var orderNoSet = orderNos
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        if (orderNoSet.Count == 0)
            return [];

        return await db.TransferTasks
            .Where(x => x.OrderNo != null && orderNoSet.Contains(x.OrderNo))
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
    }
```

- [ ] **Step 4: 运行 Infrastructure 单元测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --filter "FullyQualifiedName~ListBufferPositionsByIdsAsync|FullyQualifiedName~ListByIdsAsync_And_ListByOrderNosAsync"
```
Expected: 2 passed, 0 failed。

- [ ] **Step 5: 提交 Task 1**

```powershell
git add WcsDemoSolution/src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs WcsDemoSolution/src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/LayoutAndSnapshotRepositoryTests.cs WcsDemoSolution/tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs
git commit -m "feat(infrastructure): 增加缓冲位与搬运任务批量按主键及单号查询方法"
```

---

### Task 2: 后端 DTO 编码解析与实时事件补全（移库单、搬运任务、库存、实时通知）

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs:67-76`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs:195-326`
- Modify: `WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs:1-242`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/MoveOrdersController.cs:1-96`
- Modify: `WcsDemoSolution/src/WcsDemoWebApi/Controllers/TasksController.cs:1-164`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs`
- Test: `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs`

**Interfaces:**
- Consumes: Task 1 新增的 `ILayoutRepository.ListBufferPositionsByIdsAsync`、`ITransferTaskRepository.ListByIdsAsync`、`ITransferTaskRepository.ListByOrderNosAsync`，以及既有 `ILocationRepository.ListByIdsAsync`
- Produces:
  - `MoveOrdersController.MoveOrderLineResponse(..., string? SourceLocationCode = null, string? SourceBufferCode = null, string? TargetLocationCode = null, string? TargetBufferCode = null)`
  - `MoveOrdersController.MoveOrderResponse(..., string? ParentTaskNo = null)`
  - `TasksController.TransferTaskResponse(..., string? ParentTaskNo = null)`
  - `ContainerView(..., string? StagingBufferCode = null, string? OriginalLocationCode = null, string? StagedByTaskNo = null)`
  - `InventoryTransactionView(..., string? FromBufferCode = null, string? ToBufferCode = null)`
  - `RelocationCreatedEvent(..., string? ParentTaskNo = null)`

- [ ] **Step 1: 编写覆盖后端服务、控制器与 SignalR 事件的失败测试**

1. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`：
   - 更新已有 3 处 `new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions)` 为 `new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions, ctx.Layouts, ctx.Tasks)`。
   - 新增测试用例验证暂存容器的 `StagingBufferCode`、`OriginalLocationCode`、`StagedByTaskNo` 以及库存流水的 `FromBufferCode` / `ToBufferCode` 与历史重建后移库流水库位回溯：

```csharp
    [Fact]
    public async Task InventoryService_ResolvesBufferCodesOriginalLocationCodeAndStagedByTaskNo()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedStandardLayoutAsync();

        var item = new Item("SKU-STG", "暂存测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var origLoc = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var buffer = (await ctx.Layouts.ListBufferPositionsAsync(versionId)).First(b => b.Layer == 1);
        var parentTask = new TransferTask("TSK-PARENT-STG", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-STG");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        var container = new Container("PAL-STG-01", item.Id, 6, origLoc.Id);
        container.StageTo(buffer.Id, origLoc.Id, parentTask.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Clearance,
            item.Id,
            6,
            container.Id,
            fromLocationId: origLoc.Id,
            toLocationId: null,
            orderNo: "CLR-STG-01",
            fromBufferId: null,
            toBufferId: buffer.Id));
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(
            ctx.Containers,
            ctx.Items,
            ctx.Locations,
            ctx.Transactions,
            ctx.Layouts,
            ctx.Tasks);

        var list = await service.ListContainersAsync(status: ContainerStatus.Staged);
        var staged = Assert.Single(list);
        Assert.Equal(buffer.Code, staged.StagingBufferCode);
        Assert.Equal("R2-C01-L01", staged.OriginalLocationCode);
        Assert.Equal("TSK-PARENT-STG", staged.StagedByTaskNo);

        var detail = await service.GetContainerByIdAsync(container.Id);
        Assert.NotNull(detail);
        Assert.Equal(buffer.Code, detail!.StagingBufferCode);
        Assert.Equal("R2-C01-L01", detail.OriginalLocationCode);
        Assert.Equal("TSK-PARENT-STG", detail.StagedByTaskNo);

        var txs = await service.ListTransactionsAsync(container.Id);
        var tx = Assert.Single(txs);
        Assert.Equal("R2-C01-L01", tx.FromLocationCode);
        Assert.Null(tx.FromBufferCode);
        Assert.Equal(buffer.Code, tx.ToBufferCode);
    }
```

2. 在 `WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs` 新增测试，验证清障/恢复发出的 `RelocationCreatedEvent` 包含 `ParentTaskNo`：

```csharp
    [Fact]
    public async Task ScheduleClearanceAsync_PublishesRelocationCreatedEventWithParentTaskNo()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var versionId = await ctx.SeedBlindAlleyLayoutAsync(bufferCapacity: 1, buffersPerLayer: 1);
        var notifier = new RecordingMonitorNotifier();
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var service = new RelocationService(
            ctx.MoveOrders,
            ctx.Containers,
            ctx.Locations,
            ctx.Layouts,
            ctx.Tasks,
            ctx.TaskEvents,
            ctx.OperationLogs,
            reachability,
            ctx.UnitOfWork,
            notifier);

        var item = new Item("SKU-EVT", "事件测试物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc1 = (await ctx.Locations.GetByCodeAsync("R2-C01-L01"))!;
        var loc2 = (await ctx.Locations.GetByCodeAsync("R2-C02-L01"))!;
        var buf = Assert.Single(await ctx.Layouts.ListBufferPositionsAsync(versionId));
        loc1.Occupy();
        loc2.Occupy();
        var blocking = new Container("PAL-BLK-EVT", item.Id, 5, loc1.Id);
        await ctx.Containers.AddAsync(blocking);
        var parentTask = new TransferTask("TSK-PARENT-EVT", TransferTaskType.Outbound, 50, loc2.Code, "CONVEYOR-01", "OUT-EVT");
        await ctx.Tasks.AddAsync(parentTask);
        await ctx.Db.SaveChangesAsync();

        await service.ScheduleClearanceAsync(
            parentTask,
            [new ClearanceStepPlan(blocking.Id, loc1.Id, buf.Id)],
            "op1");

        var ev = Assert.Single(notifier.RelocationEvents);
        Assert.Equal(parentTask.Id, ev.ParentTaskId);
        Assert.Equal("TSK-PARENT-EVT", ev.ParentTaskNo);
    }
```

3. 在 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs`：
   - 扩展私有测试载体 record `MoveOrderLinePayload`、`MoveOrderPayload`、`TransferTaskPayload` 末尾可选字段，并新增端到端集成测试，覆盖：
     - 清障移库单返回 `SourceLocationCode`、`TargetBufferCode`、`ParentTaskNo`；
     - 当按 `type=Clearance` 筛选 `/api/v1/tasks`（父任务不在返回列表中）及单条 `/api/v1/tasks/{taskNo}` 时，均正确返回 `ParentTaskNo`；
     - 模拟布局重建（清空并重建 `Locations` 表）后，历史移库单仍通过关联 `TransferTask` 回溯出真实 `SourceLocationCode` / `TargetLocationCode` 而非 `null`。

```csharp
    [Fact]
    public async Task MoveOrdersAndTasksEndpoints_ReturnResolvedLocationBufferCodesAndParentTaskNo_IncludingAfterLocationRebuild()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: false);
        await factory.SeedUserAsync("op_codes", "Op@123456", AppRoles.Operator);
        using var client = await factory.CreateAuthenticatedClientAsync("op_codes", "Op@123456");

        var publishResp = await client.PostAsJsonAsync("/api/v1/layouts", CreateValidDraft(), WcsWebApiFactory.JsonOptions);
        Assert.Equal(HttpStatusCode.Created, publishResp.StatusCode);

        string clrOrderNo;
        string clrTaskNo;
        string parentTaskNo;
        string expectedSourceCode;
        string expectedBufferCode;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDemo.Infrastructure.Persistence.WcsDbContext>();
            var loc1 = db.Locations.First(l => l.Code == "R2-C01-L01");
            var buf1 = db.BufferPositions.First(b => b.Layer == 1);
            expectedSourceCode = loc1.Code;
            expectedBufferCode = buf1.Code;

            var item = new Item("SKU-CODE-TEST", "编码测试物料");
            await db.Items.AddAsync(item);
            await db.SaveChangesAsync();

            var container = new Container("CNT-CODE-01", item.Id, 5, loc1.Id);
            await db.Containers.AddAsync(container);

            var parentTask = new TransferTask("TSK-PARENT-900", TransferTaskType.Outbound, 50, "R2-C02-L01", "CONVEYOR-01", "OUT-900");
            await db.TransferTasks.AddAsync(parentTask);
            await db.SaveChangesAsync();
            parentTaskNo = parentTask.TaskNo;

            var clrOrder = new MoveOrder("CLR-CODE-001", parentTask.Id);
            clrOrder.AddClearanceLine(container.Id, loc1.Id, buf1.Id);
            clrOrder.Start();
            await db.MoveOrders.AddAsync(clrOrder);

            var clrTask = new TransferTask(
                "TSK-CLR-901",
                TransferTaskType.Clearance,
                80,
                loc1.Code,
                buf1.Code,
                clrOrder.OrderNo,
                parentTask.Id);
            await db.TransferTasks.AddAsync(clrTask);
            await db.SaveChangesAsync();

            clrOrderNo = clrOrder.OrderNo;
            clrTaskNo = clrTask.TaskNo;
        }

        // 1. 移库单列表与详情返回库位编码、缓冲位编码与真实父任务号
        var moveList = await ReadDataAsync<List<MoveOrderPayload>>(await client.GetAsync("/api/v1/move-orders"));
        var moveItem = Assert.Single(moveList, m => m.OrderNo == clrOrderNo);
        Assert.Equal(parentTaskNo, moveItem.ParentTaskNo);
        var moveLine = Assert.Single(moveItem.Lines);
        Assert.Equal(expectedSourceCode, moveLine.SourceLocationCode);
        Assert.Equal(expectedBufferCode, moveLine.TargetBufferCode);

        // 2. 任务列表仅筛选 Clearance（父任务不在本次结果集内）及单条详情均返回 ParentTaskNo
        var clrTasks = await ReadDataAsync<List<TransferTaskPayload>>(
            await client.GetAsync("/api/v1/tasks?type=Clearance"));
        var listedClr = Assert.Single(clrTasks, t => t.TaskNo == clrTaskNo);
        Assert.Equal(parentTaskNo, listedClr.ParentTaskNo);

        var singleClr = await ReadDataAsync<TransferTaskPayload>(
            await client.GetAsync($"/api/v1/tasks/{clrTaskNo}"));
        Assert.Equal(parentTaskNo, singleClr.ParentTaskNo);

        // 3. 模拟布局重发清空并重建 Locations（旧 LocationId 不再存在）后，历史移库单仍能回溯真实库位编码
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDemo.Infrastructure.Persistence.WcsDbContext>();
            db.Locations.RemoveRange(db.Locations.ToList());
            await db.SaveChangesAsync();
        }

        var moveAfterRebuild = await ReadDataAsync<MoveOrderPayload>(
            await client.GetAsync($"/api/v1/move-orders/{clrOrderNo}"));
        var rebuiltLine = Assert.Single(moveAfterRebuild.Lines);
        Assert.Equal(expectedSourceCode, rebuiltLine.SourceLocationCode);
        Assert.Equal(expectedBufferCode, rebuiltLine.TargetBufferCode);
        Assert.Equal(parentTaskNo, moveAfterRebuild.ParentTaskNo);
    }
```

4. 在 `WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs` 第 182 行附近更新 `RelocationCreatedEvent` 构造与断言，传入 `"TSK-12"` 并断言 `Assert.Equal("TSK-12", (await relocationTcs.Task).ParentTaskNo);`。

- [ ] **Step 2: 运行构建确认新测试编译失败（TDD 红灯）**

Run (PowerShell):
```powershell
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
Expected: FAIL，提示 `StagingBufferCode`、`ParentTaskNo`、`SourceLocationCode` 等新字段及 `InventoryService` 构造参数尚不存在。

- [ ] **Step 3: 实现后端各层代码**

1. **`WcsDemoSolution/src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs`**：为 `RelocationCreatedEvent` 末尾追加可选参数：

```csharp
/// <summary>清障或恢复移库任务生成实时事件。</summary>
public sealed record RelocationCreatedEvent(
    long ParentTaskId,
    long ChildTaskId,
    string ChildTaskNo,
    TransferTaskType TaskType,
    string SourceCode,
    string TargetCode,
    DateTime OccurredAt,
    string? ParentTaskNo = null);
```

2. **`WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs`**：
   - 第 196 行与第 299 行改为传入 `parentTask`：
     `await NotifyRelocationTasksAsync(parentTask, createdTasks, TransferTaskType.Clearance, ct);`
     `await NotifyRelocationTasksAsync(parentTask, createdRestoreTasks, TransferTaskType.Restore, ct);`
   - 更新 `NotifyRelocationTasksAsync`：

```csharp
    private async Task NotifyRelocationTasksAsync(
        TransferTask parentTask,
        IReadOnlyCollection<TransferTask> childTasks,
        TransferTaskType taskType,
        CancellationToken ct)
    {
        if (childTasks.Count == 0)
            return;

        await unitOfWork.SaveChangesAsync(ct);
        foreach (var childTask in childTasks)
        {
            await _monitorNotifier.NotifyRelocationCreatedAsync(
                new RelocationCreatedEvent(
                    parentTask.Id,
                    childTask.Id,
                    childTask.TaskNo,
                    taskType,
                    childTask.SourceCode,
                    childTask.TargetCode,
                    BeijingTime.Now,
                    parentTask.TaskNo),
                ct);
        }
    }
```

3. **`WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs`**：
   - 引入 `WcsDemo.Domain.Layout`、`WcsDemo.Domain.Layout.Repositories`、`WcsDemo.Domain.Wcs`、`WcsDemo.Domain.Wcs.Repositories`。
   - 扩展 `ContainerView` 与 `InventoryTransactionView`：

```csharp
/// <summary>库存容器只读视图。</summary>
public sealed record ContainerView(
    long Id,
    string Barcode,
    long ItemId,
    string Sku,
    string ItemName,
    int Quantity,
    ContainerStatus Status,
    long? LocationId,
    string? LocationCode,
    int? Row,
    int? Column,
    int? Layer,
    long? StagingBufferId,
    long? OriginalLocationId,
    long? StagedByTaskId,
    string BatchNo,
    DateTime InboundAt,
    string? StagingBufferCode = null,
    string? OriginalLocationCode = null,
    string? StagedByTaskNo = null);

/// <summary>库存流水只读视图。</summary>
public sealed record InventoryTransactionView(
    long Id,
    InventoryTransactionType Type,
    long ItemId,
    string Sku,
    string ItemName,
    int Quantity,
    long? ContainerId,
    string? ContainerBarcode,
    long? FromLocationId,
    string? FromLocationCode,
    long? ToLocationId,
    string? ToLocationCode,
    long? FromBufferId,
    long? ToBufferId,
    string? OrderNo,
    DateTime OccurredAt,
    string? FromBufferCode = null,
    string? ToBufferCode = null);
```

   - `InventoryService` 构造函数注入 `ILayoutRepository layouts, ITransferTaskRepository tasks`：
     - `ListContainersAsync`：一次性查 `locationById`（合并 `c.LocationId` 与 `c.OriginalLocationId`）、`bufferById`（`c.StagingBufferId`）、`taskById`（`c.StagedByTaskId`），映射到 `MapContainer(c, item, location, stagingBuffer, originalLocation, stagedByTask)`。
     - `GetContainerByIdAsync`：同样解析 `stagingBuffer`、`originalLocation`、`stagedByTask`。
     - `ListTransactionsAsync`：一次性查 `bufferById`（合并 `tx.FromBufferId` 与 `tx.ToBufferId`）；对 `Move`/`Clearance`/`Restore` 类型的历史流水若存在未命中 `locationById` 的 `FromLocationId`/`ToLocationId` 且有 `OrderNo`，批量查 `tasks.ListByOrderNosAsync`，对单任务匹配项安全回填 `fromLocCode` / `toLocCode`。

```csharp
    private async Task<Dictionary<long, BufferPosition>> LoadBufferLookupAsync(
        IEnumerable<long?> nullableBufferIds,
        CancellationToken ct)
    {
        var bufferIds = nullableBufferIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        return bufferIds.Count > 0
            ? (await layouts.ListBufferPositionsByIdsAsync(bufferIds, ct)).ToDictionary(b => b.Id)
            : [];
    }

    private async Task<Dictionary<long, TransferTask>> LoadTaskLookupAsync(
        IEnumerable<long?> nullableTaskIds,
        CancellationToken ct)
    {
        var taskIds = nullableTaskIds
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        return taskIds.Count > 0
            ? (await tasks.ListByIdsAsync(taskIds, ct)).ToDictionary(t => t.Id)
            : [];
    }
```

4. **`WcsDemoSolution/src/WcsDemoWebApi/Controllers/MoveOrdersController.cs`**：
   - 注入 `ILocationRepository locations`, `ILayoutRepository layouts`, `ITransferTaskRepository transferTasks`。
   - 扩展 `MoveOrderLineResponse` 与 `MoveOrderResponse`：

```csharp
    /// <summary>移库单明细响应视图。</summary>
    public sealed record MoveOrderLineResponse(
        long Id,
        long ContainerId,
        long? SourceLocationId,
        long? SourceBufferId,
        long? TargetLocationId,
        long? TargetBufferId,
        string? SourceLocationCode = null,
        string? SourceBufferCode = null,
        string? TargetLocationCode = null,
        string? TargetBufferCode = null);

    /// <summary>移库单响应视图。</summary>
    public sealed record MoveOrderResponse(
        long Id,
        string OrderNo,
        MoveOrderStatus Status,
        long? ParentTaskId,
        DateTime CreatedAt,
        IReadOnlyList<MoveOrderLineResponse> Lines,
        string? ParentTaskNo = null);
```

   - 实现批量映射与历史库位回溯：

```csharp
    private async Task<MoveOrderResponse> ToResponseAsync(MoveOrder order, CancellationToken ct) =>
        (await ToResponsesAsync([order], ct))[0];

    private async Task<IReadOnlyList<MoveOrderResponse>> ToResponsesAsync(
        IReadOnlyList<MoveOrder> orders,
        CancellationToken ct)
    {
        if (orders.Count == 0)
            return [];

        var locationIds = orders
            .SelectMany(o => o.Lines)
            .SelectMany(l => new[] { l.SourceLocationId, l.TargetLocationId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var bufferIds = orders
            .SelectMany(o => o.Lines)
            .SelectMany(l => new[] { l.SourceBufferId, l.TargetBufferId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var parentTaskIds = orders
            .Where(o => o.ParentTaskId.HasValue)
            .Select(o => o.ParentTaskId!.Value)
            .Distinct()
            .ToList();

        var locationById = locationIds.Count > 0
            ? (await locations.ListByIdsAsync(locationIds, ct)).ToDictionary(l => l.Id)
            : [];
        var bufferById = bufferIds.Count > 0
            ? (await layouts.ListBufferPositionsByIdsAsync(bufferIds, ct)).ToDictionary(b => b.Id)
            : [];
        var parentTaskNoById = parentTaskIds.Count > 0
            ? (await transferTasks.ListByIdsAsync(parentTaskIds, ct)).ToDictionary(t => t.Id, t => t.TaskNo)
            : [];

        // 历史布局重建会重置 Locations 主键；对单行移库单未命中库位/缓冲位时，按 OrderNo 从关联 TransferTask 回溯真实编码
        var fallbackOrderNos = orders
            .Where(o => o.Lines.Count == 1 && o.Lines.Any(l =>
                (l.SourceLocationId.HasValue && !locationById.ContainsKey(l.SourceLocationId.Value))
                || (l.TargetLocationId.HasValue && !locationById.ContainsKey(l.TargetLocationId.Value))
                || (l.SourceBufferId.HasValue && !bufferById.ContainsKey(l.SourceBufferId.Value))
                || (l.TargetBufferId.HasValue && !bufferById.ContainsKey(l.TargetBufferId.Value))))
            .Select(o => o.OrderNo)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Dictionary<string, TransferTask> fallbackTaskByOrderNo = [];
        if (fallbackOrderNos.Count > 0)
        {
            var matchedTasks = await transferTasks.ListByOrderNosAsync(fallbackOrderNos, ct);
            fallbackTaskByOrderNo = matchedTasks
                .Where(t => !string.IsNullOrWhiteSpace(t.OrderNo))
                .GroupBy(t => t.OrderNo!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        }

        return orders.Select(order =>
        {
            string? parentTaskNo = null;
            if (order.ParentTaskId.HasValue)
                parentTaskNoById.TryGetValue(order.ParentTaskId.Value, out parentTaskNo);

            TransferTask? fallbackTask = null;
            if (order.Lines.Count == 1)
                fallbackTaskByOrderNo.TryGetValue(order.OrderNo, out fallbackTask);

            var lineResponses = order.Lines.Select(l =>
            {
                string? sourceLocCode = null;
                if (l.SourceLocationId.HasValue)
                {
                    sourceLocCode = locationById.TryGetValue(l.SourceLocationId.Value, out var loc)
                        ? loc.Code
                        : fallbackTask?.SourceCode;
                }

                string? sourceBufCode = null;
                if (l.SourceBufferId.HasValue)
                {
                    sourceBufCode = bufferById.TryGetValue(l.SourceBufferId.Value, out var buf)
                        ? buf.Code
                        : fallbackTask?.SourceCode;
                }

                string? targetLocCode = null;
                if (l.TargetLocationId.HasValue)
                {
                    targetLocCode = locationById.TryGetValue(l.TargetLocationId.Value, out var loc)
                        ? loc.Code
                        : fallbackTask?.TargetCode;
                }

                string? targetBufCode = null;
                if (l.TargetBufferId.HasValue)
                {
                    targetBufCode = bufferById.TryGetValue(l.TargetBufferId.Value, out var buf)
                        ? buf.Code
                        : fallbackTask?.TargetCode;
                }

                return new MoveOrderLineResponse(
                    l.Id,
                    l.ContainerId,
                    l.SourceLocationId,
                    l.SourceBufferId,
                    l.TargetLocationId,
                    l.TargetBufferId,
                    sourceLocCode,
                    sourceBufCode,
                    targetLocCode,
                    targetBufCode);
            }).ToArray();

            return new MoveOrderResponse(
                order.Id,
                order.OrderNo,
                order.Status,
                order.ParentTaskId,
                order.CreatedAt,
                lineResponses,
                parentTaskNo);
        }).ToArray();
    }
```

5. **`WcsDemoSolution/src/WcsDemoWebApi/Controllers/TasksController.cs`**：
   - `TransferTaskResponse` 末尾追加 `string? ParentTaskNo = null`。
   - `ToTaskResponse` 签名改为 `internal static TransferTaskResponse ToTaskResponse(TransferTask task, string? parentTaskNo = null)`，保持 `DevicesController.ConfirmPickup` 兼容。
   - 新增批量/单条映射方法，供 `List`、`GetByNo`、`Requeue`、`ConfirmPickup` 调用：

```csharp
    private async Task<IReadOnlyList<TransferTaskResponse>> ToTaskResponsesAsync(
        IReadOnlyList<TransferTask> tasks,
        CancellationToken ct)
    {
        if (tasks.Count == 0)
            return [];

        var taskNoById = tasks.ToDictionary(t => t.Id, t => t.TaskNo);
        var missingParentIds = tasks
            .Where(t => t.ParentTaskId.HasValue && !taskNoById.ContainsKey(t.ParentTaskId.Value))
            .Select(t => t.ParentTaskId!.Value)
            .Distinct()
            .ToList();

        if (missingParentIds.Count > 0)
        {
            var parents = await transferTasks.ListByIdsAsync(missingParentIds, ct);
            foreach (var parent in parents)
                taskNoById[parent.Id] = parent.TaskNo;
        }

        return tasks.Select(t =>
        {
            string? parentTaskNo = null;
            if (t.ParentTaskId.HasValue)
                taskNoById.TryGetValue(t.ParentTaskId.Value, out parentTaskNo);
            return ToTaskResponse(t, parentTaskNo);
        }).ToArray();
    }

    private async Task<TransferTaskResponse> ToTaskResponseAsync(TransferTask task, CancellationToken ct)
    {
        string? parentTaskNo = null;
        if (task.ParentTaskId.HasValue)
            parentTaskNo = (await transferTasks.GetByIdAsync(task.ParentTaskId.Value, ct))?.TaskNo;

        return ToTaskResponse(task, parentTaskNo);
    }
```

- [ ] **Step 4: 运行 WMS 与 WebApi 后端测试验证通过**

Run (PowerShell, `BypassSandbox: true`):
```powershell
dotnet test WcsDemoSolution/tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj ; if ($LASTEXITCODE -eq 0) { dotnet test WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj }
```
Expected: 全部测试通过，0 失败。

- [ ] **Step 5: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.Domain/Wcs/IWcsMonitorNotifier.cs WcsDemoSolution/src/WcsDemo.Wms/Services/RelocationService.cs WcsDemoSolution/src/WcsDemo.Wms/Services/InventoryService.cs WcsDemoSolution/src/WcsDemoWebApi/Controllers/MoveOrdersController.cs WcsDemoSolution/src/WcsDemoWebApi/Controllers/TasksController.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs WcsDemoSolution/tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs WcsDemoSolution/tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs WcsDemoSolution/tests/WcsDemoWebApi.Tests/WcsAndSignalRApiTests.cs
git commit -m "feat(api): 移库单、搬运任务、库存视图及清障事件返回真实编码与父任务号"
```

---

### Task 3: 前端类型、移库单管理页与任务中心页真实编码及父任务号展示

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts:50-154`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts:58-74`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts:91-99`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue:99-224`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue:47-245`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue:150-176`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts`

**Interfaces:**
- Consumes: Task 2 后端返回的 `sourceLocationCode`、`sourceBufferCode`、`targetLocationCode`、`targetBufferCode`、`parentTaskNo`、`stagingBufferCode`、`originalLocationCode`、`stagedByTaskNo`、`fromBufferCode`、`toBufferCode`
- Produces: 更新后的 TypeScript DTO 接口（`MoveOrderLineDto`、`MoveOrderDto`、`TransferTaskDto`、`ContainerViewDto`、`InventoryTransactionViewDto`、`RelocationCreatedEvent`），以及移库单管理页、任务中心页、任务详情抽屉的真实编码与父任务号展示

- [ ] **Step 1: 为移库单管理页与任务中心页编写失败 Vitest 单测**

1. 在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts` 新增用例，验证：
   - 当 `MoveOrderLineDto` 携带 `sourceLocationCode`（即便该 `locationId` 不在当前 `locations` 列表，模拟历史布局重建）与 `targetBufferCode`，以及 `MoveOrderDto` 携带 `parentTaskNo` 时，移库路径与详情抽屉均展示真实库位编码、缓冲位编码与真实父任务号，不出现 `#数字`；
   - 点击关联父任务号可跳转到任务中心并携带 `?taskNo=<parentTaskNo>`。

```ts
  it('MoveOrdersView 移库路径与详情优先展示库位/缓冲位真实编码与父任务号，且支持点击父任务跳转', async () => {
    vi.mocked(ordersApi.listMoveOrdersApi).mockResolvedValue([
      {
        id: 8,
        orderNo: 'CLR-20261215-001',
        status: 'Completed',
        parentTaskId: 100,
        parentTaskNo: 'TSK-20261215120000-PARENT01',
        createdAt: '2026-12-15T10:02:00Z',
        lines: [
          {
            id: 81,
            containerId: 21,
            sourceLocationId: 999, // 故意不在当前 locations 中，模拟历史布局重建
            sourceBufferId: null,
            targetLocationId: null,
            targetBufferId: 7,
            sourceLocationCode: 'R2-C03-L01',
            sourceBufferCode: null,
            targetLocationCode: null,
            targetBufferCode: 'BUF-L1-R3-C3',
          },
        ],
      },
    ])

    const router = makeRouter()
    await router.push('/business/moves')
    await router.isReady()

    const wrapper = mountView(MoveOrdersView, router)
    await flushPromises()

    expect(wrapper.text()).toContain('R2-C03-L01')
    expect(wrapper.text()).toContain('BUF-L1-R3-C3')
    expect(wrapper.text()).toContain('TSK-20261215120000-PARENT01')
    expect(wrapper.text()).not.toContain('库位 #999')
    expect(wrapper.text()).not.toContain('缓冲位 #7')
    expect(wrapper.text()).not.toContain('#100')

    // 打开详情抽屉，核对真实编码与父任务号
    const detailBtn = wrapper.findAll('button').find((b) => b.text().trim() === '详情')
    expect(detailBtn).toBeDefined()
    await detailBtn!.trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('R2-C03-L01')
    expect(document.body.textContent).toContain('BUF-L1-R3-C3')
    expect(document.body.textContent).toContain('TSK-20261215120000-PARENT01')

    // 点击父任务号跳转到任务中心并携带 taskNo 查询参数
    const parentBtn = wrapper.get('[data-testid="move-parent-task-8"]')
    await parentBtn.trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('Tasks')
    expect(router.currentRoute.value.query.taskNo).toBe('TSK-20261215120000-PARENT01')
  })
```

2. 在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts` 新增用例，验证：
   - 子任务在父任务不在当前结果集（如仅筛选清障类型）时，列表「父任务」列与 `TaskDetailDrawer` 基础信息均展示真实 `parentTaskNo` 而非 `#parentTaskId`；
   - 通过 `?taskNo=<parentTaskNo>` 或关键词搜索父任务号时，也能匹配出关联子任务。

```ts
  it('任务中心父任务列与详情抽屉展示真实父任务号，并支持按父任务号过滤', async () => {
    setRoleSession('Operator')

    const clearanceOnly: TransferTaskDto = {
      id: 502,
      taskNo: 'TSK-CLR-502',
      type: 'Clearance',
      priority: 80,
      status: 'Completed',
      sourceCode: 'R2-C01-L01',
      targetCode: 'BUF-L1-R3-C3',
      orderNo: 'CLR-502',
      parentTaskId: 501,
      parentTaskNo: 'TSK-OUT-501',
      rerouteCount: 0,
      waitingForClearance: false,
      errorCode: null,
      createdAt: '2026-12-15T10:00:00Z',
      startedAt: '2026-12-15T10:00:05Z',
      finishedAt: '2026-12-15T10:00:30Z',
    }

    vi.mocked(tasksApi.listTasksApi).mockResolvedValue([clearanceOnly])
    vi.mocked(tasksApi.listTaskStepsApi).mockResolvedValue([])
    vi.mocked(tasksApi.listTaskEventsApi).mockResolvedValue([])

    const router = createTestRouter()
    await router.push('/operations/tasks?taskNo=TSK-OUT-501')
    await router.isReady()

    const wrapper = mount(TasksView, {
      global: { plugins: [ElementPlus, router] },
      attachTo: document.body,
    })
    mountedWrappers.push(wrapper)
    await flushPromises()

    expect(wrapper.text()).toContain('TSK-CLR-502')
    expect(wrapper.text()).toContain('TSK-OUT-501')
    expect(wrapper.text()).not.toContain('#501')

    await wrapper.get('[data-testid="detail-task-502"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('TSK-OUT-501')
    expect(document.body.textContent).not.toContain('#501')
  })
```

- [ ] **Step 2: 运行前端单测确认失败（TDD 红灯）**

Run (PowerShell):
```powershell
npm --prefix WcsDemoSolution/src/WcsDemo.Web run test -- src/views/__tests__/OrdersViews.spec.ts src/views/__tests__/TasksView.spec.ts
```
Expected: FAIL，提示新增断言 `BUF-L1-R3-C3` / `TSK-20261215120000-PARENT01` / `TSK-OUT-501` 未出现。

- [ ] **Step 3: 更新前端类型与视图实现**

1. **更新类型文件**：
   - `WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts`：
     - `ContainerViewDto` 追加 `stagingBufferCode?: string | null`、`originalLocationCode?: string | null`、`stagedByTaskNo?: string | null`
     - `InventoryTransactionViewDto` 追加 `fromBufferCode?: string | null`、`toBufferCode?: string | null`
     - `MoveOrderLineDto` 追加 `sourceLocationCode?: string | null`、`sourceBufferCode?: string | null`、`targetLocationCode?: string | null`、`targetBufferCode?: string | null`
     - `MoveOrderDto` 追加 `parentTaskNo?: string | null`
   - `WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts`：
     - `TransferTaskDto` 追加 `parentTaskNo?: string | null`
   - `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts`：
     - `RelocationCreatedEvent` 追加 `parentTaskNo?: string | null`

2. **更新 `WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue`**：
   - 修改 `formatEndpoint` 并新增 `formatParentTask`：

```ts
function formatEndpoint(
  locationId: number | null,
  bufferId: number | null,
  locationCode?: string | null,
  bufferCode?: string | null,
): string {
  if (locationCode) return locationCode
  if (bufferCode) return bufferCode
  if (locationId != null) return locationMap.value.get(locationId)?.code ?? `库位 #${locationId}`
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}

function formatParentTask(order: MoveOrderDto): string {
  if (order.parentTaskNo) return order.parentTaskNo
  if (order.parentTaskId != null) return `#${order.parentTaskId}`
  return '--'
}

function jumpToParentTask(taskNo: string): void {
  void router.push({ name: 'Tasks', query: { taskNo } })
}
```

   - 更新列表模板（第 145-156 行）与详情抽屉模板（第 206-222 行）：

```html
      <el-table-column label="移库路径" min-width="260">
        <template #default="{ row }">
          <div v-for="line in row.lines" :key="line.id">
            {{ formatContainer(line.containerId) }}：
            {{ formatEndpoint(line.sourceLocationId, line.sourceBufferId, line.sourceLocationCode, line.sourceBufferCode) }} →
            {{ formatEndpoint(line.targetLocationId, line.targetBufferId, line.targetLocationCode, line.targetBufferCode) }}
          </div>
        </template>
      </el-table-column>
      <el-table-column label="关联父任务" min-width="195" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button
            v-if="row.parentTaskNo"
            size="small"
            link
            type="primary"
            :data-testid="`move-parent-task-${row.id}`"
            @click="jumpToParentTask(row.parentTaskNo)"
          >
            {{ row.parentTaskNo }}
          </el-button>
          <span v-else>{{ formatParentTask(row) }}</span>
        </template>
      </el-table-column>
```

   - 详情抽屉同步更新：

```html
          <el-descriptions-item label="关联父任务">
            <el-button
              v-if="currentOrder.parentTaskNo"
              size="small"
              link
              type="primary"
              @click="jumpToParentTask(currentOrder.parentTaskNo)"
            >
              {{ currentOrder.parentTaskNo }}
            </el-button>
            <span v-else>{{ currentOrder.parentTaskId ? `#${currentOrder.parentTaskId}` : '业务主动发起' }}</span>
          </el-descriptions-item>
```
   - 详情抽屉明细表的「起点」「终点」同样传 4 个参数给 `formatEndpoint`。

3. **更新 `WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue`**：
   - `filteredTasks` 支持匹配 `t.parentTaskNo`：

```ts
const filteredTasks = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  if (!kw) return tasks.value
  return tasks.value.filter(
    (t) =>
      t.taskNo.toLowerCase().includes(kw) ||
      (t.orderNo ?? '').toLowerCase().includes(kw) ||
      (t.parentTaskNo ?? '').toLowerCase().includes(kw) ||
      t.sourceCode.toLowerCase().includes(kw) ||
      t.targetCode.toLowerCase().includes(kw),
  )
})
```

   - 新增辅助函数 `resolveParentTaskNo(task)` 与点击定位/打开详情 `handleParentTaskClick(task)`（若父任务在 `tasks.value` 中直接打开其详情抽屉；否则将 `keyword` 设为该 `parentTaskNo` 便于定位）：

```ts
function resolveParentTaskNo(task: TransferTaskDto): string | null {
  if (task.parentTaskNo) return task.parentTaskNo
  if (!task.parentTaskId) return null
  return tasks.value.find((t) => t.id === task.parentTaskId)?.taskNo ?? null
}

function handleParentTaskClick(task: TransferTaskDto): void {
  if (task.parentTaskId) {
    const found = tasks.value.find((t) => t.id === task.parentTaskId)
    if (found) {
      openDetail(found)
      return
    }
  }
  const parentNo = resolveParentTaskNo(task)
  if (parentNo) keyword.value = parentNo
}
```

   - 更新表格「任务号」（`width="195" show-overflow-tooltip`）与「父任务」（`width="195" show-overflow-tooltip`）：

```html
      <el-table-column prop="taskNo" label="任务号" width="195" show-overflow-tooltip />
      ...
      <el-table-column label="父任务" width="195" show-overflow-tooltip>
        <template #default="{ row }">
          <el-button
            v-if="resolveParentTaskNo(row)"
            size="small"
            link
            type="primary"
            :data-testid="`task-parent-${row.id}`"
            @click="handleParentTaskClick(row)"
          >
            {{ resolveParentTaskNo(row) }}
          </el-button>
          <span v-else>{{ row.parentTaskId ? `#${row.parentTaskId}` : '--' }}</span>
        </template>
      </el-table-column>
```

4. **更新 `WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue`**：
   - 计算属性 `parentTaskNoDisplay`：

```ts
const parentTaskNoDisplay = computed(() => {
  if (!props.task) return null
  return props.task.parentTaskNo ?? parentTask.value?.taskNo ?? (props.task.parentTaskId ? `#${props.task.parentTaskId}` : null)
})
```

   - 在 `<el-descriptions>` 关联单号之后新增：

```html
        <el-descriptions-item label="关联父任务">
          {{ parentTaskNoDisplay || '--' }}
        </el-descriptions-item>
```

- [ ] **Step 4: 运行前端单测与类型检查验证通过**

Run (PowerShell):
```powershell
npm --prefix WcsDemoSolution/src/WcsDemo.Web run test -- src/views/__tests__/OrdersViews.spec.ts src/views/__tests__/TasksView.spec.ts ; if ($LASTEXITCODE -eq 0) { npm --prefix WcsDemoSolution/src/WcsDemo.Web run type-check }
```
Expected: 全部测试通过，TypeScript 类型检查 0 错误。

- [ ] **Step 5: 提交 Task 3**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/types/wms.ts WcsDemoSolution/src/WcsDemo.Web/src/types/wcs.ts WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts WcsDemoSolution/src/WcsDemo.Web/src/views/MoveOrdersView.vue WcsDemoSolution/src/WcsDemo.Web/src/views/TasksView.vue WcsDemoSolution/src/WcsDemo.Web/src/components/tasks/TaskDetailDrawer.vue WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/OrdersViews.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/TasksView.spec.ts
git commit -m "feat(web): 移库单路径与任务中心父任务改为展示真实编码和任务号"
```

---

### Task 4: 同源库存页暂存/流水编码、实时告警父任务号修复与全量回归验证

**Files:**
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue:243-308,352-357,473-478`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts:244-252`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts`
- Modify (收尾合并后): `WcsDemoSolution/docs/progress.md`、`CLAUDE.md`

**Interfaces:**
- Consumes: Task 3 已扩展的 `ContainerViewDto`（`stagingBufferCode`、`originalLocationCode`、`stagedByTaskNo`）、`InventoryTransactionViewDto`（`fromBufferCode`、`toBufferCode`）、`RelocationCreatedEvent`（`parentTaskNo`）
- Produces: 全系统零 `#数字` 暴露的库存暂存/流水与实时清障告警展示，以及全量通过的前后端测试与文档记录

- [ ] **Step 1: 为库存管理页与实时告警 Store 编写失败 Vitest 单测**

1. 在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts`：
   - 更新第 84-156 行的清障暂存容器/流水测试数据，补充 `stagingBufferCode: 'BUF-L1-R3-C3'`、`originalLocationCode: 'R1-C02-L1'`、`stagedByTaskNo: 'TSK-OUT-088'`、`toBufferCode: 'BUF-L1-R3-C3'`，断言展示 `BUF-L1-R3-C3`、`原库位 R1-C02-L1`、`TSK-OUT-088`，不再展示 `缓冲位 #2`、`原库位 #10`、`#88`；
   - 同时保留一条无编码字段的兜底断言或单独用例，验证缺少编码时仍安全回退不崩溃。

```ts
    // 容器与流水均返回真实编码时优先展示编码
    expect(wrapper.text()).toContain('CNT-STAGED-1')
    expect(wrapper.text()).toContain('清障暂存')
    expect(wrapper.text()).toContain('BUF-L1-R3-C3')
    expect(wrapper.text()).toContain('原库位 R1-C02-L1')
    expect(wrapper.text()).toContain('TSK-OUT-088')
    expect(wrapper.text()).not.toContain('缓冲位 #2')
    expect(wrapper.text()).not.toContain('原库位 #10')
    expect(wrapper.text()).not.toContain('#88')
```

2. 在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts` 第 213-225 行附近：
   - 为 `RelocationCreated` 推送补充 `parentTaskNo: 'T-11'`，断言 `expect(store.alerts[0].detail).toBe('A-1-1 → B-1-1（父任务 T-11）')`。

- [ ] **Step 2: 运行前端单测确认失败（TDD 红灯）**

Run (PowerShell):
```powershell
npm --prefix WcsDemoSolution/src/WcsDemo.Web run test -- src/views/__tests__/InventoryView.spec.ts src/stores/__tests__/devices.spec.ts
```
Expected: FAIL，提示仍渲染 `缓冲位 #2` 及 `父任务 #11`。

- [ ] **Step 3: 实现 `InventoryView.vue` 与 `devices.ts` 修复**

1. **`WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue`**：
   - 更新 `formatTxNode`（第 243-247 行）：

```ts
function formatTxNode(
  locCode: string | null,
  bufferId: number | null,
  bufferCode?: string | null,
): string {
  if (locCode) return locCode
  if (bufferCode) return bufferCode
  if (bufferId != null) return `缓冲位 #${bufferId}`
  return '--'
}
```

   - 更新在库容器表「所在库位 / 暂存位」与「清障关联任务」（第 296-307 行）：

```html
          <el-table-column label="所在库位 / 暂存位" min-width="220">
            <template #default="{ row }">
              <span v-if="row.locationCode">{{ row.locationCode }}</span>
              <el-tag v-else-if="row.stagingBufferId != null" size="small" type="warning">
                {{ row.stagingBufferCode ?? `缓冲位 #${row.stagingBufferId}` }}（原库位 {{ row.originalLocationCode ?? `#${row.originalLocationId}` }}）
              </el-tag>
              <span v-else>--</span>
            </template>
          </el-table-column>
          <el-table-column label="清障关联任务" width="195" show-overflow-tooltip>
            <template #default="{ row }">{{ row.stagedByTaskNo || (row.stagedByTaskId ? `#${row.stagedByTaskId}` : '--') }}</template>
          </el-table-column>
```

   - 更新库存流水表（第 352-357 行）与容器流水抽屉（第 473-478 行）：

```html
            <template #default="{ row }">
              {{ formatTxNode(row.fromLocationCode, row.fromBufferId, row.fromBufferCode) }} →
              {{ formatTxNode(row.toLocationCode, row.toBufferId, row.toBufferCode) }}
            </template>
```

2. **`WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts`（第 244-252 行）**：

```ts
        realtime.on('RelocationCreated', (ev) => {
          recordAlert({
            level: 'info',
            title: `${ev.taskType === 'Restore' ? '恢复任务创建' : '清障任务创建'}：${ev.childTaskNo}`,
            detail: `${ev.sourceCode} → ${ev.targetCode}（父任务 ${ev.parentTaskNo || `#${ev.parentTaskId}`}）`,
            taskNo: ev.childTaskNo,
            occurredAt: ev.occurredAt,
          })
        }),
```

- [ ] **Step 4: 运行前端与后端全量构建、测试及零迁移校验**

Run (PowerShell):
```powershell
# 1. 前端全量测试 + 类型检查 + 生产构建
npm --prefix WcsDemoSolution/src/WcsDemo.Web run test ; if ($LASTEXITCODE -eq 0) { npm --prefix WcsDemoSolution/src/WcsDemo.Web run type-check } ; if ($LASTEXITCODE -eq 0) { npm --prefix WcsDemoSolution/src/WcsDemo.Web run build }
```
```powershell
# 2. 后端全量构建 + EF Core 零迁移校验（沙箱内）
dotnet build WcsDemoSolution/WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1 ; if ($LASTEXITCODE -eq 0) { dotnet ef migrations has-pending-model-changes --project WcsDemoSolution/src/WcsDemo.Infrastructure --startup-project WcsDemoSolution/src/WcsDemoWebApi --no-build }
```
```powershell
# 3. 后端全量测试（BypassSandbox: true）
dotnet test WcsDemoSolution/WcsDemoSolution.slnx --no-build
```
Expected: 前端 Vitest、type-check、Vite build 全绿；后端全部 7 个测试项目全绿；EF Core 报告无待生成迁移差异。

- [ ] **Step 5: 提交 Task 4 并在合并至 `main` 后同步文档**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src/views/InventoryView.vue WcsDemoSolution/src/WcsDemo.Web/src/stores/devices.ts WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/InventoryView.spec.ts WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/devices.spec.ts
git commit -m "feat(web): 库存暂存位、流水缓冲位及实时清障告警改用真实编码与父任务号"
```

合并分支至 `main` 后，同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`（记录本次零迁移修复内容及最新全量测试数），提交：
```powershell
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: 记录移库路径与父任务号真实编码展示修复及测试基线"
```
