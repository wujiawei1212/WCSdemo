# 阶段 4：WMS 模块 + REST API + 认证实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 构建完整的 `WcsDemo.Wms` 业务模块（物料、库位分配、入库、出库、移库、0-1 BFS 载货可达性与清障/LIFO 恢复编排、布局发布与回滚、充电/仿真参数管理）、`WcsDemoWebApi` REST API（版本化 `/api/v1/...`、JWT Bearer + ASP.NET Core Identity RBAC、全局 ProblemDetails、Serilog、健康检查、OpenAPI）以及设备模拟器 `ApiLayoutSource` 拉取与热重载闭环。

**Architecture:**
- `WcsDemo.Domain` 保持零外部依赖，仅补齐实体字段/方法、字符串长度守卫、仓储列表/查询/保存接口与 `ITaskCompletionCallback`（用于 WCS 完成/失败回调 WMS，避免 Wms 与 Wcs 互相引用）。
- `WcsDemo.Infrastructure` 引入 `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 9.0.23，将 `WcsDbContext` 升级为 `IdentityDbContext<ApplicationUser>`，补齐布局子表批量读写、设置单表读写及全套查询仓储，并生成 `AddIdentityTables` 迁移。
- `WcsDemo.Wms` 仅依赖 `WcsDemo.Domain`，通过 0-1 BFS `ReachabilityService` 实现「载货可达性校验 + 阻挡货顺序提取 + 缓冲位容量与往返路径预规划」，确保无法清障时原子拒绝，不留下半成品锁位；通过 `WmsTaskCompletionCallback` 驱动入库落账、出库扣减、移库换位、清障解除父任务等待与 LIFO 恢复。
- `WcsDemoWebApi` 组装 `Infrastructure` + `Wms` + Identity/JWT（`Admin` / `Operator` / `Viewer`），提供匿名且可选 `X-Simulator-Key` 保护的 `/api/v1/layouts/simulator` 端点供 `WcsDemo.DeviceSimulator` 的 `ApiLayoutSource` 轮询热重载。

**Tech Stack:** .NET 10、ASP.NET Core Web API、EF Core 9.0.23 + Pomelo.EntityFrameworkCore.MySql 9.0.0、ASP.NET Core Identity 9.0.23 + JWT Bearer 10.0.1、Serilog.AspNetCore 10.0.0 + Serilog.Sinks.File 7.0.0、xUnit 2.9.3、`Microsoft.AspNetCore.Mvc.Testing` 10.0.1、EF Core InMemory 9.0.23（仅单测与 WebApi 内存集成测试）。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 3、4.1、4.3、5.5–5.6、5.8.1–5.8.2、5.8.6、6.1–6.3、7.1–7.5、9、11）

## Global Constraints

- 目标框架 `net10.0`；`WcsDemo.Domain` 与 `WcsDemo.Contracts` 零包依赖、零项目依赖；依赖只指向内侧：`Infrastructure → Domain`、`Wms → Domain`、`Wcs → Domain + Contracts`、`WebApi → Wms + Wcs + Infrastructure`、`DeviceSimulator → Contracts`。
- **EF Core / Identity 版本硬约束**：`WcsDemo.Infrastructure` 使用 EF Core `9.0.23` 与 Pomelo `9.0.0`，因此 `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 必须严格锁定 **`9.0.23`**，严禁升级到 10.x。
- 数据库：MySQL 8；枚举统一字符串 `varchar(32)`（`GridDirection` 除外，以 `int` 存位掩码）；JSON 列用 `longtext`；时间使用 UTC `DateTime` 映射 `datetime(6)`。
- 业务编码约定：库位编码统一格式 `R{row}-C{column:D2}-L{layer:D2}`（例如 `R1-C05-L03`）；缓冲位默认编码 `BUF-L{layer}-R{row}-C{column}`；输送线默认编号优先取当前布局首个 `DeviceKind.Conveyor` 的 `DeviceId`，若无则回退 `"CONVEYOR-01"`。
- 目标电量单一事实来源：`ChargingPolicy`（`DeviceId == null` 的全局记录）与 `SimulationSetting` 中的 `TargetChargeLevel` 保持双向同步，且导出给模拟器的 `simulation.targetChargeLevel` 始终以全局 `ChargingPolicy.TargetChargeLevel` 为准。
- 响应与错误规范：所有业务接口前缀 `/api/v1/...`，正常返回统一使用 `ApiResponse<T>`；异常处理统一经 `IExceptionHandler` 输出 RFC 7807 `ProblemDetails`（`DomainException` → 400，`KeyNotFoundException` → 404，`InvalidOperationException` → 409，`UnauthorizedAccessException` → 401）。
- 文档、代码注释与 Git 提交信息统一使用中文；日期格式 `YYYY年MM月DD日`。
- Windows / PowerShell 5.1 与沙箱规则：
  - 默认 Shell 为 PowerShell 5.1，**禁止使用 `&&`**，串联命令使用 `; if ($LASTEXITCODE -eq 0) { ... }`。
  - 沙箱内 `dotnet build` 必须附加 `-p:UseSharedCompilation=false -m:1`。
  - `dotnet test` 在沙箱外执行（`BypassSandbox: true`）；`dotnet ef` 迁移先全量 build 再加 `--no-build` 执行。

---

## 本阶段范围、技术债消化与延后项

### 纳入范围
- **领域与仓储补齐**：`Warehouse.UpdateDimensions`、`Item.Update`、核心实体字符串长度守卫、`ITaskCompletionCallback`、布局子表批量读写与设置仓储、WMS/WCS 查询与列表仓储方法。
- **Identity 与权限体系**：`ApplicationUser`、`AppRoles`（`Admin` / `Operator` / `Viewer`）、`IdentitySeeder`（默认 `admin` / `Admin@123`）、JWT 签发与校验、RBAC 策略授权、用户/角色管理端点与 `AddIdentityTables` 迁移。
- **WMS 完整业务与清障编排**：`ReachabilityService`（0-1 BFS 载货可达性与纯内存清障预规划）、`LayoutService`（空仓校验、网格双向对称/桩位/井道口/空车可达校验、发布自动建库位、版本回滚）、`SettingsService`、`ItemService`、`LocationService`（`DefaultLocationAllocationStrategy`）、`InventoryService`、`RelocationService`、`InboundService`、`OutboundService`、`WmsTaskCompletionCallback`。
- **WebApi 宿主**：Serilog（控制台 + 滚动文件）、全局 `ProblemDetails`、`/health`、OpenAPI、9 个 REST 控制器。
- **模拟器 API 接入**：`DeviceSpec` 必填校验、`LayoutValidator.NormalizeAndValidate` 下沉与 `DeviceFactory` 复用、`ApiLayoutSource`、`SimulatorHostedService` 网络容错与热重载参数检测。

### 本阶段消化的 `progress.md` 技术债
1. Identity 用户/角色表与认证授权（阶段 3 延后项）。
2. 仿真参数 API 下发、`SimulationSettings` 表读写、`ChargingPolicy.TargetChargeLevel` 同步下发到模拟器（阶段 3.5 延后项）。
3. 接入 `ApiLayoutSource` 时把布局 null 归一化下沉到 `LayoutValidator` / `DeviceFactory`，给 `DeviceSpec.DeviceType` 等关键字段加 `[JsonRequired]` 必填校验（阶段 3.5 延后项）。
4. 补齐布局/设置仓储：`AddWarehouseAsync`、`GetCurrentVersionAsync`、GridCells/DeviceInstances/ChargingStations/BufferPositions 批量读写、`IChargingPolicyRepository`、`ISimulationSettingRepository`，明确区分 `GetLatestVersionAsync`（最高版本）与 `GetCurrentVersionAsync`（仓库当前发布版本）（阶段 3.5 延后项）。
5. 领域校验边界：字符串长度上限与出库明细整托校验（阶段 3.5 延后项）；`ContainerStatus.InTransit` 明确在阶段 4 保持预留，由 `LocationStatus.Reserved` 防止重复分配，阶段 5 在途搬运时再启用。

### 明确延后项
- WCS 调度引擎、路径分段下发、空间预约与 SignalR `/hubs/monitor` 实时推送 → **阶段 5**（本阶段 `TasksController` 提供只读查询与 `TransferTask` 状态检查）。
- 行版本/乐观锁并发控制评估 → **阶段 5**。
- 真实 MySQL Testcontainers 集成测试、启动自动迁移、迁移脚本级测试、Docker Compose 与 CI → **阶段 8**。

---

## 文件结构

**修改（现有文件）**
- `WcsDemoSolution.slnx` — 保持既有 15 个项目不变（确认测试项目引用）
- `src/WcsDemo.Domain/Wms/Item.cs` — 增加 `Update` 与字段长度守卫
- `src/WcsDemo.Domain/Wms/Location.cs`、`Container.cs`、`InboundOrder.cs`、`OutboundOrder.cs`、`MoveOrder.cs` — 增加字符串长度守卫
- `src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`、`OrderRepositories.cs`、`MoveOrderRepository.cs`
- `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`
- `src/WcsDemo.Domain/Layout/Warehouse.cs`、`Repositories/ILayoutRepository.cs`
- `src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj` — 引入 `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 9.0.23
- `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs` — 继承 `IdentityDbContext<ApplicationUser>`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/*.cs` — 补齐扩展查询与新增仓储
- `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs` — 注册 Identity、新仓储与 `IdentitySeeder`
- `src/WcsDemo.Wms/WcsDemo.Wms.csproj` — 引入 `Microsoft.Extensions.DependencyInjection.Abstractions` 10.0.1
- `src/WcsDemoWebApi/WcsDemoWebApi.csproj` — 引入 JwtBearer 10.0.1、Serilog.AspNetCore 10.0.0、Serilog.Sinks.File 7.0.0
- `src/WcsDemoWebApi/Program.cs`、`appsettings.json`、`appsettings.Development.json`
- `src/WcsDemo.DeviceSimulator/Layout/DeviceSpec.cs`、`FileLayoutSource.cs`、`LayoutValidator.cs`、`Devices/DeviceFactory.cs`、`SimulatorOptions.cs`、`SimulatorHostedService.cs`、`SimulatorServiceCollectionExtensions.cs`、`appsettings.json`
- `tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj`、`tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj`

**新增（Domain）**
- `src/WcsDemo.Domain/Wcs/ITaskCompletionCallback.cs`
- `src/WcsDemo.Domain/Layout/Repositories/ISettingsRepositories.cs`

**新增（Infrastructure）**
- `src/WcsDemo.Infrastructure/Identity/ApplicationUser.cs`、`AppRoles.cs`、`IdentitySeeder.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/ApplicationUserConfiguration.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/SettingsRepositories.cs`
- `src/WcsDemo.Infrastructure/Persistence/Migrations/*_AddIdentityTables.cs`（由 `dotnet ef` 生成）

**新增（Wms）**
- `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`
- `src/WcsDemo.Wms/Grid/WmsGridGraph.cs`
- `src/WcsDemo.Wms/Services/ReachabilityService.cs`
- `src/WcsDemo.Wms/Services/LayoutService.cs`、`WmsLayoutValidator.cs`、`LayoutModels.cs`
- `src/WcsDemo.Wms/Services/SettingsService.cs`
- `src/WcsDemo.Wms/Services/ItemService.cs`、`LocationService.cs`、`ILocationAllocationStrategy.cs`、`DefaultLocationAllocationStrategy.cs`、`InventoryService.cs`
- `src/WcsDemo.Wms/Services/RelocationService.cs`、`WmsTaskCompletionCallback.cs`
- `src/WcsDemo.Wms/Services/InboundService.cs`、`OutboundService.cs`

**新增（WebApi）**
- `src/WcsDemoWebApi/Common/ApiResponse.cs`、`GlobalExceptionHandler.cs`
- `src/WcsDemoWebApi/Auth/JwtOptions.cs`、`JwtTokenService.cs`、`AuthPolicies.cs`、`SimulatorApiKeyOptions.cs`
- `src/WcsDemoWebApi/Controllers/AuthController.cs`、`UsersController.cs`、`RolesController.cs`、`OperationLogsController.cs`
- `src/WcsDemoWebApi/Controllers/LayoutsController.cs`、`SettingsController.cs`
- `src/WcsDemoWebApi/Controllers/ItemsController.cs`、`LocationsController.cs`、`InventoryController.cs`
- `src/WcsDemoWebApi/Controllers/InboundOrdersController.cs`、`OutboundOrdersController.cs`、`MoveOrdersController.cs`、`TasksController.cs`

**新增（DeviceSimulator）**
- `src/WcsDemo.DeviceSimulator/Layout/ApiLayoutSource.cs`

**新增（测试）**
- `tests/WcsDemo.Domain.Tests/Phase4DomainTests.cs`
- `tests/WcsDemo.Infrastructure.Tests/Phase4RepositoryAndIdentityTests.cs`
- `tests/WcsDemo.Wms.Tests/TestDoubles/InMemoryWmsTestContext.cs`、`ReachabilityServiceTests.cs`、`LayoutAndSettingsServiceTests.cs`、`ItemLocationInventoryServiceTests.cs`、`RelocationAndCallbackTests.cs`、`InboundOutboundServiceTests.cs`
- `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs`、`AuthAndUserTests.cs`、`LayoutsAndSettingsApiTests.cs`、`WmsWorkflowApiTests.cs`
- `tests/WcsDemo.DeviceSimulator.Tests/ApiLayoutSourceTests.cs`

---

### Task 1: 领域实体补强、回调契约与仓储接口扩展

**Files:**
- Modify: `src/WcsDemo.Domain/Wms/Item.cs`
- Modify: `src/WcsDemo.Domain/Wms/Location.cs`
- Modify: `src/WcsDemo.Domain/Wms/Container.cs`
- Modify: `src/WcsDemo.Domain/Wms/InboundOrder.cs`
- Modify: `src/WcsDemo.Domain/Wms/OutboundOrder.cs`
- Modify: `src/WcsDemo.Domain/Wms/MoveOrder.cs`
- Modify: `src/WcsDemo.Domain/Layout/Warehouse.cs`
- Create: `src/WcsDemo.Domain/Wcs/ITaskCompletionCallback.cs`
- Create: `src/WcsDemo.Domain/Layout/Repositories/ISettingsRepositories.cs`
- Modify: `src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`
- Modify: `src/WcsDemo.Domain/Wms/Repositories/OrderRepositories.cs`
- Modify: `src/WcsDemo.Domain/Wms/Repositories/MoveOrderRepository.cs`
- Modify: `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`
- Modify: `src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs`
- Test: `tests/WcsDemo.Domain.Tests/Phase4DomainTests.cs`

**Interfaces:**
- Produces:
  - `Item.Update(string name, string? specification)`，且 `Sku.Length <= 64`、`Name.Length <= 128`、`Specification.Length <= 256`
  - `Location.Code <= 32`、`Container.Barcode <= 64`、`InboundOrder/OutboundOrder/MoveOrder.OrderNo <= 32`
  - `Warehouse.UpdateDimensions(string name, int rows, int columns, int layers)`
  - `ITaskCompletionCallback`: `OnTaskCompletedAsync(long transferTaskId, CancellationToken ct)`、`OnTaskFailedAsync(long transferTaskId, string errorCode, CancellationToken ct)`
  - `IChargingPolicyRepository` / `ISimulationSettingRepository`
  - 仓储扩展：`IItemRepository.ListAsync`、`ILocationRepository.ListAllAsync/ListByIdsAsync/RemoveAllAsync`、`IContainerRepository.ListAllAsync/ListByItemAsync/AnyActiveAsync`、`IInventoryTransactionRepository.ListRecentAsync`、`IInboundOrderRepository.ListAsync/GetByIdAsync`、`IOutboundOrderRepository.ListAsync/GetByIdAsync`、`IMoveOrderRepository.ListAllAsync`、`ITransferTaskRepository.ListAllAsync/AnyActiveAsync/SaveChangesAsync?`（保存统一由 `IUnitOfWork` 承担）、`ILayoutRepository`（`GetDefaultWarehouseAsync`/`AddWarehouseAsync`/`GetCurrentVersionAsync`/`ListVersionsAsync`/`AddGridCellsAsync`/`ListGridCellsAsync`/`AddDeviceInstancesAsync`/`ListDeviceInstancesAsync`/`AddChargingStationsAsync`/`ListChargingStationsAsync`/`AddBufferPositionsAsync`/`ListBufferPositionsAsync`）。

- [x] **Step 1: 写失败测试**

创建 `WcsDemoSolution/tests/WcsDemo.Domain.Tests/Phase4DomainTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class Phase4DomainTests
{
    [Fact]
    public void Item_Update_ChangesNameAndSpecification()
    {
        var item = new Item("SKU-001", "标准托盘", "1200x1000");

        item.Update("重型托盘", "1200x1200");

        Assert.Equal("重型托盘", item.Name);
        Assert.Equal("1200x1200", item.Specification);
    }

    [Theory]
    [InlineData(65, 10)]
    [InlineData(10, 129)]
    public void Item_ExceedingMaxLength_ThrowsDomainException(int skuLength, int nameLength)
    {
        var sku = new string('A', skuLength);
        var name = new string('B', nameLength);

        Assert.Throws<DomainException>(() => new Item(sku, name));
    }

    [Fact]
    public void Warehouse_UpdateDimensions_UpdatesFields()
    {
        var warehouse = new Warehouse("一号库", 3, 4, 2);

        warehouse.UpdateDimensions("智能立库", 5, 8, 4);

        Assert.Equal("智能立库", warehouse.Name);
        Assert.Equal(5, warehouse.Rows);
        Assert.Equal(8, warehouse.Columns);
        Assert.Equal(4, warehouse.Layers);
    }

    [Fact]
    public void OrdersAndContainer_ExceedingCodeLength_ThrowDomainException()
    {
        Assert.Throws<DomainException>(() => new Location(new string('L', 33), 1, 1, 1));
        Assert.Throws<DomainException>(() => new Container(new string('C', 65), 1, 10, 1));
        Assert.Throws<DomainException>(() => new InboundOrder(new string('I', 33)));
        Assert.Throws<DomainException>(() => new OutboundOrder(new string('O', 33)));
        Assert.Throws<DomainException>(() => new MoveOrder(new string('M', 33)));
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run（在仓库根 `WcsDemoSolution` 下执行，测试用 `BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj --filter Phase4DomainTests
```
Expected: 编译失败，提示 `Item` 缺少 `Update`、`Warehouse` 缺少 `UpdateDimensions`。

- [x] **Step 3: 编写领域实体补强、回调接口与仓储扩展**

1. 修改 `src/WcsDemo.Domain/Wms/Item.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>物料主数据。</summary>
public sealed class Item : Entity
{
    private Item()
    {
    }

    public Item(string sku, string name, string? specification = null)
    {
        if (string.IsNullOrWhiteSpace(sku))
            throw new DomainException("SKU 不能为空");
        if (sku.Length > 64)
            throw new DomainException("SKU 长度不能超过 64");

        Sku = sku.Trim();
        Update(name, specification);
    }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Specification { get; private set; }

    public void Update(string name, string? specification = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("物料名称不能为空");
        if (name.Length > 128)
            throw new DomainException("物料名称长度不能超过 128");
        if (specification is { Length: > 256 })
            throw new DomainException("物料规格长度不能超过 256");

        Name = name.Trim();
        Specification = string.IsNullOrWhiteSpace(specification) ? null : specification.Trim();
    }
}
```

2. 修改 `Location.cs`（构造内增加 `if (code.Length > 32) throw new DomainException("库位编码长度不能超过 32");`）、`Container.cs`（增加 `if (barcode.Length > 64) throw new DomainException("容器条码长度不能超过 64");`）、`InboundOrder.cs` / `OutboundOrder.cs` / `MoveOrder.cs`（增加 `if (orderNo.Length > 32) throw new DomainException("单号长度不能超过 32");`）。

3. 修改 `src/WcsDemo.Domain/Layout/Warehouse.cs`（增加 `UpdateDimensions` 与 `name.Length > 64` 守卫）：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>仓库主数据：尺寸与当前布局版本号。</summary>
public sealed class Warehouse : Entity
{
    private Warehouse()
    {
    }

    public Warehouse(string name, int rows, int columns, int layers)
    {
        UpdateDimensions(name, rows, columns, layers);
    }

    public string Name { get; private set; } = null!;

    public int Rows { get; private set; }

    public int Columns { get; private set; }

    public int Layers { get; private set; }

    /// <summary>当前发布的布局版本号；0 表示未发布。</summary>
    public int CurrentVersionNumber { get; private set; }

    public void UpdateDimensions(string name, int rows, int columns, int layers)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("仓库名称不能为空");
        if (name.Length > 64)
            throw new DomainException("仓库名称长度不能超过 64");
        if (rows < 1 || columns < 1 || layers < 1)
            throw new DomainException("仓库排/列/层必须大于 0");

        Name = name.Trim();
        Rows = rows;
        Columns = columns;
        Layers = layers;
    }

    public void SetCurrentVersion(int versionNumber)
    {
        if (versionNumber < 1)
            throw new DomainException("布局版本号必须大于 0");
        CurrentVersionNumber = versionNumber;
    }
}
```

4. 创建 `src/WcsDemo.Domain/Wcs/ITaskCompletionCallback.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>
/// WCS 任务终态回调契约（进程内解耦 WMS 与 WCS，由 WebApi 组装）。
/// </summary>
public interface ITaskCompletionCallback
{
    Task OnTaskCompletedAsync(long transferTaskId, CancellationToken cancellationToken = default);

    Task OnTaskFailedAsync(long transferTaskId, string errorCode, CancellationToken cancellationToken = default);
}
```

5. 创建 `src/WcsDemo.Domain/Layout/Repositories/ISettingsRepositories.cs`：

```csharp
namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>充电策略仓储（DeviceId 为空为全局策略，非空为单车覆写）。</summary>
public interface IChargingPolicyRepository
{
    Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default);

    Task<ChargingPolicy?> GetByDeviceAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(CancellationToken cancellationToken = default);

    Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default);
}

/// <summary>全局仿真参数仓储。</summary>
public interface ISimulationSettingRepository
{
    Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default);

    Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default);
}
```

6. 扩展 `src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`：

```csharp
namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>物料仓储。</summary>
public interface IItemRepository
{
    Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Item>> ListAsync(CancellationToken cancellationToken = default);

    Task AddAsync(Item item, CancellationToken cancellationToken = default);
}

/// <summary>库位仓储。</summary>
public interface ILocationRepository
{
    Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListByIdsAsync(
        IEnumerable<long> ids,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default);

    Task AddRangeAsync(IEnumerable<Location> locations, CancellationToken cancellationToken = default);

    Task RemoveAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>容器仓储。</summary>
public interface IContainerRepository
{
    Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListByItemAsync(long itemId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListByStagingBufferAsync(
        long bufferPositionId,
        CancellationToken cancellationToken = default);

    Task<bool> AnyActiveAsync(CancellationToken cancellationToken = default);

    Task AddAsync(Container container, CancellationToken cancellationToken = default);
}

/// <summary>库存流水仓储。</summary>
public interface IInventoryTransactionRepository
{
    Task AddAsync(InventoryTransaction transaction, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryTransaction>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
```

7. 扩展 `src/WcsDemo.Domain/Wms/Repositories/OrderRepositories.cs`、`MoveOrderRepository.cs`、`src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`、`src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs`：
- `IInboundOrderRepository` 新增 `GetByIdAsync(long id, ...)`、`ListAsync(InboundOrderStatus? status = null, ...)`。
- `IOutboundOrderRepository` 新增 `GetByIdAsync(long id, ...)`、`ListAsync(OutboundOrderStatus? status = null, ...)`。
- `IMoveOrderRepository` 新增 `ListAllAsync(MoveOrderStatus? status = null, ...)`。
- `ITransferTaskRepository` 新增 `ListAllAsync(TransferTaskStatus? status = null, TransferTaskType? type = null, int take = 200, ...)`、`AnyActiveAsync(CancellationToken ...)`（存在 `Queued` 或 `Executing` 任务）。
- `ILayoutRepository` 完整签名如下：

```csharp
namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>仓库与布局版本仓储。</summary>
public interface ILayoutRepository
{
    Task<Warehouse?> GetWarehouseAsync(long warehouseId, CancellationToken cancellationToken = default);

    Task<Warehouse?> GetDefaultWarehouseAsync(CancellationToken cancellationToken = default);

    Task AddWarehouseAsync(Warehouse warehouse, CancellationToken cancellationToken = default);

    /// <summary>获取最高版本号（不一定是仓库当前生效版本，回滚后当前版本可能小于最高版本）。</summary>
    Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>获取仓库当前发布生效的布局版本。</summary>
    Task<LayoutVersion?> GetCurrentVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LayoutVersion>> ListVersionsAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task AddVersionAsync(LayoutVersion version, CancellationToken cancellationToken = default);

    Task AddGridCellsAsync(IEnumerable<GridCell> cells, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GridCell>> ListGridCellsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddDeviceInstancesAsync(IEnumerable<DeviceInstance> devices, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceInstance>> ListDeviceInstancesAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddChargingStationsAsync(
        IEnumerable<ChargingStation> stations,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChargingStation>> ListChargingStationsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);

    Task AddBufferPositionsAsync(
        IEnumerable<BufferPosition> buffers,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BufferPosition>> ListBufferPositionsAsync(
        long layoutVersionId,
        CancellationToken cancellationToken = default);
}
```

- [x] **Step 4: 运行测试确认通过**

Run:
```powershell
dotnet build WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
# 测试在沙箱外执行
dotnet test tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj
```
Expected: `WcsDemo.Domain.Tests` 全绿通过（若 `WcsDemo.Infrastructure` 尚未实现新接口成员，此时只先 build/test `Domain.Tests` 即可，命令改为 `dotnet test tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj`）。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 扩展领域实体校验、回调契约与阶段 4 仓储接口"
```

---

### Task 2: Infrastructure 仓储实现、Identity 集成与 EF 迁移

**Files:**
- Modify: `src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj`
- Create: `src/WcsDemo.Infrastructure/Identity/ApplicationUser.cs`
- Create: `src/WcsDemo.Infrastructure/Identity/AppRoles.cs`
- Create: `src/WcsDemo.Infrastructure/Identity/IdentitySeeder.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/ApplicationUserConfiguration.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/SettingsRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/InventoryRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/OrderRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/MoveOrderRepository.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs`
- Modify: `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Migrations/*_AddIdentityTables.cs`
- Test: `tests/WcsDemo.Infrastructure.Tests/Phase4RepositoryAndIdentityTests.cs`

**Interfaces:**
- Consumes: Task 1 中定义的全部仓储接口与方法。
- Produces:
  - `ApplicationUser : IdentityUser`（`DisplayName`、`IsActive`、`CreatedAt`）
  - `AppRoles`（`Admin`、`Operator`、`Viewer`、`All`）
  - `IdentitySeeder.SeedAsync(IServiceProvider, CancellationToken)`（幂等初始化角色与默认 `admin` / `Admin@123`）
  - `WcsDbContext : IdentityDbContext<ApplicationUser>, IUnitOfWork`
  - `ChargingPolicyRepository`、`SimulationSettingRepository` 及全部仓储新方法实现
  - 迁移 `AddIdentityTables`

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Infrastructure.Tests/Phase4RepositoryAndIdentityTests.cs`：

```csharp
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Identity;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class Phase4RepositoryAndIdentityTests
{
    [Fact]
    public async Task LayoutRepository_PersistsWarehouseVersionAndGridChildren()
    {
        using var db = TestDbContexts.InMemory();
        var repo = new LayoutRepository(db);
        var warehouse = new Warehouse("主仓库", 3, 4, 2);
        await repo.AddWarehouseAsync(warehouse);
        await db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await repo.AddVersionAsync(version);
        await db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        await repo.AddGridCellsAsync([new GridCell(version.Id, 1, 1, 1, GridCellKind.HoistAccess, GridDirection.East)]);
        await repo.AddDeviceInstancesAsync([new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1)]);
        await repo.AddChargingStationsAsync([new ChargingStation(version.Id, "CHG-L1", 1, 1, 3)]);
        await repo.AddBufferPositionsAsync([new BufferPosition(version.Id, "BUF-L1-R3-C3", 1, 3, 3, 1)]);
        await db.SaveChangesAsync();

        var current = await repo.GetCurrentVersionAsync(warehouse.Id);
        Assert.NotNull(current);
        Assert.Equal(1, current!.VersionNumber);
        Assert.Single(await repo.ListGridCellsAsync(version.Id));
        Assert.Single(await repo.ListDeviceInstancesAsync(version.Id));
        Assert.Single(await repo.ListChargingStationsAsync(version.Id));
        Assert.Single(await repo.ListBufferPositionsAsync(version.Id));
    }

    [Fact]
    public async Task SettingsRepositories_ReadAndWritePoliciesAndSimulationSettings()
    {
        using var db = TestDbContexts.InMemory();
        var policyRepo = new ChargingPolicyRepository(db);
        var simRepo = new SimulationSettingRepository(db);

        await policyRepo.AddAsync(new ChargingPolicy());
        await policyRepo.AddAsync(new ChargingPolicy(25, 12, 95, false, ChargingPriority.High, "SHUTTLE-01"));
        await simRepo.AddAsync(new SimulationSetting());
        await db.SaveChangesAsync();

        var global = await policyRepo.GetGlobalAsync();
        var shuttle = await policyRepo.GetByDeviceAsync("SHUTTLE-01");
        var sim = await simRepo.GetAsync();

        Assert.NotNull(global);
        Assert.Null(global!.DeviceId);
        Assert.NotNull(shuttle);
        Assert.Equal(95, shuttle!.TargetChargeLevel);
        Assert.NotNull(sim);
        Assert.Equal(90, sim!.TargetChargeLevel);
    }

    [Fact]
    public async Task ContainerAndTaskRepositories_AnyActiveAsync_ReflectsState()
    {
        using var db = TestDbContexts.InMemory();
        var containerRepo = new ContainerRepository(db);
        var taskRepo = new TransferTaskRepository(db);

        Assert.False(await containerRepo.AnyActiveAsync());
        Assert.False(await taskRepo.AnyActiveAsync());

        var container = new Container("PAL-001", 1, 10, 1);
        await containerRepo.AddAsync(container);
        var task = new TransferTask("TASK-001", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R1-C01-L01");
        await taskRepo.AddAsync(task);
        await db.SaveChangesAsync();

        Assert.True(await containerRepo.AnyActiveAsync());
        Assert.True(await taskRepo.AnyActiveAsync());

        container.Ship();
        task.Start();
        task.Complete();
        await db.SaveChangesAsync();

        Assert.False(await containerRepo.AnyActiveAsync());
        Assert.False(await taskRepo.AnyActiveAsync());
    }

    [Fact]
    public void MySqlModel_ContainsIdentityTables()
    {
        using var db = TestDbContexts.MySql();
        var script = db.Database.GenerateCreateScript();

        Assert.Contains("`AspNetUsers`", script);
        Assert.Contains("`AspNetRoles`", script);
        Assert.Contains("`AspNetUserRoles`", script);
    }

    [Fact]
    public async Task IdentitySeeder_CreatesRolesAndDefaultAdminIdempotently()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase($"id-{Guid.NewGuid():N}"));
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.Password.RequireNonAlphanumeric = true;
                o.Password.RequiredLength = 6;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<WcsDbContext>();

        await using var sp = services.BuildServiceProvider();
        await IdentitySeeder.SeedAsync(sp);
        await IdentitySeeder.SeedAsync(sp);

        using var scope = sp.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        foreach (var role in AppRoles.All)
            Assert.True(await roleManager.RoleExistsAsync(role));

        var admin = await userManager.FindByNameAsync("admin");
        Assert.NotNull(admin);
        Assert.True(await userManager.CheckPasswordAsync(admin!, "Admin@123"));
        Assert.True(await userManager.IsInRoleAsync(admin!, AppRoles.Admin));
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj --filter Phase4RepositoryAndIdentityTests
```
Expected: 编译失败，缺少 `ApplicationUser`、`AppRoles`、`IdentitySeeder` 及新仓储类型/方法。

- [x] **Step 3: 实现 Identity 实体、DbContext、仓储、DI 与迁移**

1. 修改 `src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj`，添加包引用：
```xml
<PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore" Version="9.0.23" />
```

2. 创建 `src/WcsDemo.Infrastructure/Identity/ApplicationUser.cs`、`AppRoles.cs`、`IdentitySeeder.cs` 与 `ApplicationUserConfiguration.cs`：

```csharp
// src/WcsDemo.Infrastructure/Identity/ApplicationUser.cs
using Microsoft.AspNetCore.Identity;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>系统用户（ASP.NET Core Identity）。</summary>
public sealed class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

```csharp
// src/WcsDemo.Infrastructure/Identity/AppRoles.cs
namespace WcsDemo.Infrastructure.Identity;

/// <summary>系统内置角色常量。</summary>
public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Viewer = "Viewer";

    public static readonly IReadOnlyList<string> All = [Admin, Operator, Viewer];
}
```

```csharp
// src/WcsDemo.Infrastructure/Identity/IdentitySeeder.cs
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace WcsDemo.Infrastructure.Identity;

/// <summary>幂等初始化系统角色与默认管理员账号（admin / Admin@123）。</summary>
public static class IdentitySeeder
{
    public static async Task SeedAsync(
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        using var scope = serviceProvider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        foreach (var role in AppRoles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole(role));
                if (!roleResult.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"初始化角色 {role} 失败：{string.Join("; ", roleResult.Errors.Select(e => e.Description))}");
                }
            }
        }

        var admin = await userManager.FindByNameAsync("admin");
        if (admin is null)
        {
            admin = new ApplicationUser
            {
                UserName = "admin",
                Email = "admin@wcsdemo.local",
                EmailConfirmed = true,
                DisplayName = "系统管理员",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            };

            var createResult = await userManager.CreateAsync(admin, "Admin@123");
            if (!createResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"初始化管理员失败：{string.Join("; ", createResult.Errors.Select(e => e.Description))}");
            }
        }

        if (!await userManager.IsInRoleAsync(admin, AppRoles.Admin))
        {
            var addRoleResult = await userManager.AddToRoleAsync(admin, AppRoles.Admin);
            if (!addRoleResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"赋予管理员角色失败：{string.Join("; ", addRoleResult.Errors.Select(e => e.Description))}");
            }
        }
    }
}
```

```csharp
// src/WcsDemo.Infrastructure/Persistence/Configurations/ApplicationUserConfiguration.cs
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.Property(x => x.DisplayName).HasMaxLength(64).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
    }
}
```

3. 修改 `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs`：
将基类改为 `IdentityDbContext<ApplicationUser>(options), IUnitOfWork`，并在 `OnModelCreating` 开头先调用 `base.OnModelCreating(modelBuilder);` 再执行 `modelBuilder.ApplyConfigurationsFromAssembly(typeof(WcsDbContext).Assembly);`。

4. 创建 `src/WcsDemo.Infrastructure/Persistence/Repositories/SettingsRepositories.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class ChargingPolicyRepository(WcsDbContext db) : IChargingPolicyRepository
{
    public Task<ChargingPolicy?> GetGlobalAsync(CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == null, cancellationToken);

    public Task<ChargingPolicy?> GetByDeviceAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.ChargingPolicies.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    public async Task<IReadOnlyList<ChargingPolicy>> ListAllAsync(
        CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies
            .OrderBy(x => x.DeviceId != null)
            .ThenBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(ChargingPolicy policy, CancellationToken cancellationToken = default) =>
        await db.ChargingPolicies.AddAsync(policy, cancellationToken);
}

public sealed class SimulationSettingRepository(WcsDbContext db) : ISimulationSettingRepository
{
    public Task<SimulationSetting?> GetAsync(CancellationToken cancellationToken = default) =>
        db.SimulationSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(SimulationSetting setting, CancellationToken cancellationToken = default) =>
        await db.SimulationSettings.AddAsync(setting, cancellationToken);
}
```

5. 补齐 `InventoryRepositories.cs`、`OrderRepositories.cs`、`MoveOrderRepository.cs`、`TaskRepositories.cs`、`LayoutRepository.cs` 中的新增方法：
- `ItemRepository.ListAsync`：按 `Sku` 升序。
- `LocationRepository.ListAllAsync`（按 `Layer, Row, Column` 升序）、`ListByIdsAsync`（先判空集合返回 `[]`，再 `Where(x => idSet.Contains(x.Id))`）、`RemoveAllAsync`（`db.Locations.RemoveRange(await db.Locations.ToListAsync(ct))`）。
- `ContainerRepository.ListAllAsync`（按 `Id` 升序）、`ListByItemAsync`（按 `Id` 升序）、`AnyActiveAsync`（`AnyAsync(x => x.Status != ContainerStatus.Outbound)`）。
- `InventoryTransactionRepository.ListRecentAsync`（校验 `take > 0`，按 `OccurredAt`、`Id` 降序）。
- `InboundOrderRepository` / `OutboundOrderRepository` 的 `GetByIdAsync`、`ListAsync(status?)`（均 `.Include(x => x.Lines)`，按 `Id` 降序）。
- `MoveOrderRepository.ListAllAsync(status?)`（`.Include(x => x.Lines)`，按 `Id` 降序）。
- `TransferTaskRepository.ListAllAsync(status?, type?, take)`（校验 `take > 0`，按 `Id` 降序）、`AnyActiveAsync`（`AnyAsync(x => x.Status == TransferTaskStatus.Queued || x.Status == TransferTaskStatus.Executing)`）。
- `LayoutRepository`：`GetDefaultWarehouseAsync`（`OrderBy(x => x.Id).FirstOrDefaultAsync`）、`AddWarehouseAsync`、`GetCurrentVersionAsync`（查询仓库 `CurrentVersionNumber > 0` 对应版本）、`ListVersionsAsync`（按 `VersionNumber` 降序）、`AddGridCellsAsync`/`ListGridCellsAsync`（按 `Layer, Row, Column`）、`AddDeviceInstancesAsync`/`ListDeviceInstancesAsync`（按 `Port, DeviceId`）、`AddChargingStationsAsync`/`ListChargingStationsAsync`（按 `Layer`）、`AddBufferPositionsAsync`/`ListBufferPositionsAsync`（按 `Layer, Row, Column`）。

6. 修改 `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`：
- 注册 `IChargingPolicyRepository`、`ISimulationSettingRepository`。
- 增加 `AddWcsIdentity(this IServiceCollection services)` 扩展方法（在 `Infrastructure` 中配置 `AddIdentityCore<ApplicationUser>` + `AddRoles<IdentityRole>` + `AddEntityFrameworkStores<WcsDbContext>()` + `AddDefaultTokenProviders()`，方便 `WebApi` 与测试统一调用，且无需 `Infrastructure` 依赖完整 MVC）。

7. 生成 EF Core 迁移（先全量 build 再 `--no-build`）：

```powershell
dotnet build WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -eq 0) {
    dotnet ef migrations add AddIdentityTables --project src/WcsDemo.Infrastructure --startup-project src/WcsDemoWebApi --output-dir Persistence/Migrations --no-build
}
if ($LASTEXITCODE -eq 0) {
    dotnet build WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
}
if ($LASTEXITCODE -eq 0) {
    dotnet ef migrations has-pending-model-changes --project src/WcsDemo.Infrastructure --startup-project src/WcsDemoWebApi --no-build
}
```

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj; if ($LASTEXITCODE -eq 0) { dotnet test tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj }
```
Expected: `Domain.Tests` 与 `Infrastructure.Tests` 全部通过（含新增的 `Phase4RepositoryAndIdentityTests` 与既有 `MigrationTests` / `DbContextModelTests`），且 `has-pending-model-changes` 退出码为 0。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Infrastructure tests/WcsDemo.Infrastructure.Tests
git commit -m "feat: 实现阶段 4 仓储扩展、Identity 集成与数据库迁移"
```

---

### Task 3: WMS 网格图、载货可达性校验与 0-1 BFS 清障规划

**Files:**
- Modify: `src/WcsDemo.Wms/WcsDemo.Wms.csproj`
- Modify: `tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj`
- Create: `src/WcsDemo.Wms/Grid/WmsGridGraph.cs`
- Create: `src/WcsDemo.Wms/Services/ReachabilityService.cs`
- Create: `tests/WcsDemo.Wms.Tests/TestDoubles/InMemoryWmsTestContext.cs`
- Create: `tests/WcsDemo.Wms.Tests/ReachabilityServiceTests.cs`

**Interfaces:**
- Consumes: `ILayoutRepository`、`ILocationRepository`、`IContainerRepository`。
- Produces:
  - `LocationCode.Format(int row, int column, int layer)` → `"R1-C05-L03"`
  - `GridCoord(int Layer, int Row, int Column)`
  - `WmsGridGraph`（`BuildFromDatabase`、`GetHoistAccessCoords(int layer)`、`FindEmptyPath`、`FindLoadedPath`、`FindMinBlockerPath`）
  - `ClearanceStepPlan(long ContainerId, long SourceLocationId, long TargetBufferId, int Layer)`
  - `ReachabilityPlanResult(bool IsDirectlyReachable, IReadOnlyList<ClearanceStepPlan> ClearanceSteps)`
  - `IReachabilityService`:
    - `Task<bool> IsLocationDirectlyReachableForInboundAsync(Location target, CancellationToken ct = default)`
    - `Task<ReachabilityPlanResult> PlanForInboundOrOutboundAsync(Location target, IReadOnlySet<long>? extraBlockedLocationIds = null, CancellationToken ct = default)`
    - `Task<ReachabilityPlanResult> PlanForMoveAsync(Location source, Location target, CancellationToken ct = default)`
    - `Task<bool> CanRestoreFromBufferAsync(long bufferPositionId, Location originalLocation, IReadOnlySet<long>? extraBlockedLocationIds = null, CancellationToken ct = default)`

- [x] **Step 1: 写失败测试**

1. 先更新 `tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj`，加入对 `WcsDemo.Infrastructure` 和 `Microsoft.EntityFrameworkCore.InMemory` `9.0.23` 的引用（仅用于测试双替身内存上下文）：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.collector" Version="6.0.4" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" Version="9.0.23" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="10.0.1" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <xunit.runner.visualstudio />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>
  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\WcsDemo.Wms\WcsDemo.Wms.csproj" />
    <ProjectReference Include="..\..\src\WcsDemo.Infrastructure\WcsDemo.Infrastructure.csproj" />
  </ItemGroup>
</Project>
```

（注意：实际 XML 中仅保留 `<PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />`，不要有无效的 `<xunit.runner.visualstudio />` 标签。）

2. 创建 `tests/WcsDemo.Wms.Tests/TestDoubles/InMemoryWmsTestContext.cs`（构造带 3×4×2 标准网格、2 台提升机、1 台输送线、2 层桩位与缓冲位的完整内存数据库与全部仓储实例）：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Persistence;
using WcsDemo.Infrastructure.Persistence.Repositories;

namespace WcsDemo.Wms.Tests.TestDoubles;

internal sealed class InMemoryWmsTestContext : IAsyncDisposable
{
    public WcsDbContext Db { get; }
    public IUnitOfWork UnitOfWork => Db;
    public IItemRepository Items { get; }
    public ILocationRepository Locations { get; }
    public IContainerRepository Containers { get; }
    public IInventoryTransactionRepository Transactions { get; }
    public IMoveOrderRepository MoveOrders { get; }
    public IInboundOrderRepository InboundOrders { get; }
    public IOutboundOrderRepository OutboundOrders { get; }
    public ITransferTaskRepository Tasks { get; }
    public ITaskStepRepository TaskSteps { get; }
    public ITaskEventRepository TaskEvents { get; }
    public IDeviceStateSnapshotRepository Snapshots { get; }
    public ILayoutRepository Layouts { get; }
    public IChargingPolicyRepository ChargingPolicies { get; }
    public ISimulationSettingRepository SimulationSettings { get; }
    public IOperationLogRepository OperationLogs { get; }

    public InMemoryWmsTestContext()
    {
        var options = new DbContextOptionsBuilder<WcsDbContext>()
            .UseInMemoryDatabase($"wms-tests-{Guid.NewGuid():N}")
            .Options;
        Db = new WcsDbContext(options);
        Items = new ItemRepository(Db);
        Locations = new LocationRepository(Db);
        Containers = new ContainerRepository(Db);
        Transactions = new InventoryTransactionRepository(Db);
        MoveOrders = new MoveOrderRepository(Db);
        InboundOrders = new InboundOrderRepository(Db);
        OutboundOrders = new OutboundOrderRepository(Db);
        Tasks = new TransferTaskRepository(Db);
        TaskSteps = new TaskStepRepository(Db);
        TaskEvents = new TaskEventRepository(Db);
        Snapshots = new DeviceStateSnapshotRepository(Db);
        Layouts = new LayoutRepository(Db);
        ChargingPolicies = new ChargingPolicyRepository(Db);
        SimulationSettings = new SimulationSettingRepository(Db);
        OperationLogs = new OperationLogRepository(Db);
    }

    /// <summary>
    /// 初始化 3×4×2 网格：
    /// Row 1: (1,1)HoistAccess - (1,2)Aisle - (1,3)ChargingStation - (1,4)HoistAccess
    /// Row 2: (2,1..4) Location（仅与北侧联通或左右串联；参数 singleEntryRow2=true 时仅 (2,1) 连 (1,1)，形成深巷道阻塞测试场景）
    /// Row 3: (3,1)Aisle - (3,2)Aisle - (3,3)Buffer - (3,4)Buffer
    /// </summary>
    public async Task<long> SeedStandardLayoutAsync(
        bool singleEntryRow2 = false,
        int bufferCapacity = 1,
        int buffersPerLayer = 2)
    {
        var warehouse = new Warehouse("测试仓", 3, 4, 2);
        await Layouts.AddWarehouseAsync(warehouse);
        await Db.SaveChangesAsync();

        var version = new LayoutVersion(warehouse.Id, 1, """{"version":1}""");
        await Layouts.AddVersionAsync(version);
        await Db.SaveChangesAsync();
        warehouse.SetCurrentVersion(1);

        var cells = new List<GridCell>();
        var buffers = new List<BufferPosition>();
        var stations = new List<ChargingStation>();
        var locations = new List<Location>();

        for (var layer = 1; layer <= 2; layer++)
        {
            cells.Add(new GridCell(version.Id, layer, 1, 1, GridCellKind.HoistAccess,
                GridDirection.East | GridDirection.South));
            cells.Add(new GridCell(version.Id, layer, 1, 2, GridCellKind.Aisle,
                singleEntryRow2
                    ? GridDirection.East | GridDirection.West
                    : GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 3, GridCellKind.ChargingStation,
                singleEntryRow2
                    ? GridDirection.East | GridDirection.West
                    : GridDirection.East | GridDirection.South | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 1, 4, GridCellKind.HoistAccess,
                singleEntryRow2
                    ? GridDirection.West
                    : GridDirection.South | GridDirection.West));

            if (singleEntryRow2)
            {
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.East | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.West));
            }
            else
            {
                cells.Add(new GridCell(version.Id, layer, 2, 1, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South));
                cells.Add(new GridCell(version.Id, layer, 2, 2, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 3, GridCellKind.Location, GridDirection.North | GridDirection.East | GridDirection.South | GridDirection.West));
                cells.Add(new GridCell(version.Id, layer, 2, 4, GridCellKind.Location, GridDirection.North | GridDirection.South | GridDirection.West));
            }

            cells.Add(new GridCell(version.Id, layer, 3, 1, GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East : GridDirection.North | GridDirection.East));
            cells.Add(new GridCell(version.Id, layer, 3, 2, GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East | GridDirection.West : GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 3,
                buffersPerLayer >= 1 ? GridCellKind.Buffer : GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.East | GridDirection.West : GridDirection.North | GridDirection.East | GridDirection.West));
            cells.Add(new GridCell(version.Id, layer, 3, 4,
                buffersPerLayer >= 2 ? GridCellKind.Buffer : GridCellKind.Aisle,
                singleEntryRow2 ? GridDirection.West : GridDirection.North | GridDirection.West));

            stations.Add(new ChargingStation(version.Id, $"CHG-L{layer}", layer, 1, 3));
            if (buffersPerLayer >= 1)
                buffers.Add(new BufferPosition(version.Id, $"BUF-L{layer}-R3-C3", layer, 3, 3, bufferCapacity));
            if (buffersPerLayer >= 2)
                buffers.Add(new BufferPosition(version.Id, $"BUF-L{layer}-R3-C4", layer, 3, 4, bufferCapacity));

            for (var col = 1; col <= 4; col++)
                locations.Add(new Location($"R2-C{col:D2}-L{layer:D2}", 2, col, layer));
        }

        // 若 singleEntryRow2，使缓冲位所在第3行经 (1,1)-(2,1) 外另一条过道连到 (3,1) 避免死路：
        // 这里保持第1行 (1,2) 连到 (3,2) 不方便，直接让 (1,1) 为提升机、(3,1) 连 (1,1)? 不，测试里把通道设为 (1,1) -> (1,2) -> (3,2) 需要跨过 Row2；
        // 更清晰：singleEntryRow2 场景下让缓冲位放在 Row1 Column2，即把 Row1(1,2) 改为 Buffer 或扩展为 4x4。
        await Layouts.AddGridCellsAsync(cells);
        await Layouts.AddChargingStationsAsync(stations);
        if (buffers.Count > 0)
            await Layouts.AddBufferPositionsAsync(buffers);
        await Layouts.AddDeviceInstancesAsync(
        [
            new DeviceInstance(version.Id, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 2, 1, 80),
            new DeviceInstance(version.Id, "CONVEYOR-01", DeviceKind.Conveyor, 5201, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-01", DeviceKind.Lift, 5301, 1, 1, 1),
            new DeviceInstance(version.Id, "LIFT-02", DeviceKind.Lift, 5302, 1, 4, 1),
        ]);
        await Locations.AddRangeAsync(locations);
        await ChargingPolicies.AddAsync(new ChargingPolicy());
        await SimulationSettings.AddAsync(new SimulationSetting());
        await Db.SaveChangesAsync();
        return version.Id;
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
```

（注：为了在 `ReachabilityServiceTests` 中精确构造「提升机口 → 过道 → 缓冲位」与「提升机口 → 阻塞库位链 → 目标库位」互相不堵死缓冲位通路的拓扑，`SeedBlindAlleyLayoutAsync` 辅助方法可在 `InMemoryWmsTestContext` 中单独构造一个 3×4×1 盲巷道布局：
- Row 1（过道层）：`(1,1)HoistAccess` — `(1,2)Aisle` — `(1,3)ChargingStation` — `(1,4)Buffer`
- Row 2（单向深巷道，仅 `(2,1)` 连 `(1,1)`）：`(2,1)Location` — `(2,2)Location` — `(2,3)Location` — `(2,4)Location`
- 这样 `(1,4)` 缓冲位始终可通过过道 `(1,1)-(1,2)-(1,3)-(1,4)` 访问，而进入 Row 2 深处 `(2,3)` 必须依次清障 `(2,1)`、`(2,2)`！请在计划代码示例中把 `SeedBlindAlleyLayoutAsync` 写完整。）

3. 创建 `tests/WcsDemo.Wms.Tests/ReachabilityServiceTests.cs`（覆盖直达、单阻挡、链式顺序由近及远清障、缓冲位不足抛 `DomainException`、目标库位无路抛 `DomainException`、已有暂存容器占用缓冲位时跳过该缓冲位、同层移库）。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter ReachabilityServiceTests
```
Expected: 编译失败，缺少 `ReachabilityService` 与 `WmsGridGraph`。

- [x] **Step 3: 实现 `WmsGridGraph` 与 `ReachabilityService`**

1. 修改 `src/WcsDemo.Wms/WcsDemo.Wms.csproj`，加入 `Microsoft.Extensions.DependencyInjection.Abstractions` `10.0.1`。

2. 创建 `src/WcsDemo.Wms/Grid/WmsGridGraph.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wms.Grid;

/// <summary>统一库位编码与网格坐标定义。</summary>
public static class LocationCode
{
    public static string Format(int row, int column, int layer) =>
        $"R{row}-C{column:D2}-L{layer:D2}";
}

public readonly record struct GridCoord(int Layer, int Row, int Column);

/// <summary>WMS 侧内存网格拓扑：用于可达性校验与 0-1 BFS 清障规划。</summary>
public sealed class WmsGridGraph
{
    private readonly Dictionary<GridCoord, GridCell> _cells;
    private readonly Dictionary<GridCoord, long> _locationIdByCoord;
    private readonly Dictionary<GridCoord, long> _bufferIdByCoord;
    private readonly Dictionary<int, List<GridCoord>> _hoistAccessByLayer;

    private WmsGridGraph(
        int rows,
        int columns,
        int layers,
        Dictionary<GridCoord, GridCell> cells,
        Dictionary<GridCoord, long> locationIdByCoord,
        Dictionary<GridCoord, long> bufferIdByCoord,
        Dictionary<int, List<GridCoord>> hoistAccessByLayer)
    {
        Rows = rows;
        Columns = columns;
        Layers = layers;
        _cells = cells;
        _locationIdByCoord = locationIdByCoord;
        _bufferIdByCoord = bufferIdByCoord;
        _hoistAccessByLayer = hoistAccessByLayer;
    }

    public int Rows { get; }
    public int Columns { get; }
    public int Layers { get; }

    public static WmsGridGraph Build(
        Warehouse warehouse,
        IEnumerable<GridCell> cells,
        IEnumerable<Domain.Wms.Location> locations,
        IEnumerable<BufferPosition> buffers)
    {
        var cellMap = cells.ToDictionary(c => new GridCoord(c.Layer, c.Row, c.Column));
        var locMap = locations.ToDictionary(l => new GridCoord(l.Layer, l.Row, l.Column), l => l.Id);
        var bufMap = buffers.ToDictionary(b => new GridCoord(b.Layer, b.Row, b.Column), b => b.Id);
        var hoistMap = cellMap.Values
            .Where(c => c.Kind == GridCellKind.HoistAccess)
            .GroupBy(c => c.Layer)
            .ToDictionary(
                g => g.Key,
                g => g.Select(c => new GridCoord(c.Layer, c.Row, c.Column)).ToList());

        return new WmsGridGraph(
            warehouse.Rows, warehouse.Columns, warehouse.Layers,
            cellMap, locMap, bufMap, hoistMap);
    }

    public IReadOnlyList<GridCoord> GetHoistAccessCoords(int layer) =>
        _hoistAccessByLayer.TryGetValue(layer, out var list) ? list : [];

    public bool TryGetLocationId(GridCoord coord, out long locationId) =>
        _locationIdByCoord.TryGetValue(coord, out locationId);

    public bool TryGetBufferId(GridCoord coord, out long bufferId) =>
        _bufferIdByCoord.TryGetValue(coord, out bufferId);

    public IEnumerable<GridCoord> GetNeighbors(GridCoord coord)
    {
        if (!_cells.TryGetValue(coord, out var cell))
            yield break;

        if (cell.Connectivity.HasFlag(GridDirection.North))
        {
            var n = coord with { Row = coord.Row - 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.East))
        {
            var n = coord with { Column = coord.Column + 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.South))
        {
            var n = coord with { Row = coord.Row + 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
        if (cell.Connectivity.HasFlag(GridDirection.West))
        {
            var n = coord with { Column = coord.Column - 1 };
            if (_cells.ContainsKey(n)) yield return n;
        }
    }

    /// <summary>空车视角（不避让有货库位）BFS 寻路，用于布局可达校验与清障车前往阻挡格校验。</summary>
    public bool CanEmptyShuttleReach(IReadOnlyList<GridCoord> starts, GridCoord target)
    {
        if (starts.Count == 0 || !_cells.ContainsKey(target))
            return false;

        var visited = new HashSet<GridCoord>();
        var queue = new Queue<GridCoord>();
        foreach (var start in starts)
        {
            if (!_cells.ContainsKey(start))
                continue;
            if (start == target)
                return true;
            if (visited.Add(start))
                queue.Enqueue(start);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in GetNeighbors(current))
            {
                if (next == target)
                    return true;
                if (visited.Add(next))
                    queue.Enqueue(next);
            }
        }
        return false;
    }

    /// <summary>
    /// 0-1 BFS：计算载货穿梭车从 <paramref name="starts"/> 到 <paramref name="target"/>
    /// 最少需要清除的阻挡库位（按从起点到终点顺序返回 LocationId）。
    /// 有货缓冲位视为不可穿越障碍；返回 null 表示拓扑不可达。
    /// </summary>
    public IReadOnlyList<long>? FindMinBlockerChain(
        IReadOnlyList<GridCoord> starts,
        GridCoord target,
        IReadOnlySet<long> blockedLocationIds,
        IReadOnlySet<long> blockedBufferIds)
    {
        if (starts.Count == 0 || !_cells.ContainsKey(target))
            return null;

        var dist = new Dictionary<GridCoord, int>();
        var parent = new Dictionary<GridCoord, GridCoord>();
        var deque = new LinkedList<GridCoord>();

        foreach (var start in starts)
        {
            if (!_cells.ContainsKey(start))
                continue;
            if (blockedBufferIds.Contains(GetBufferOrZero(start)) && start != target)
                continue;

            var startCost = start != target && IsBlockedLocation(start, blockedLocationIds) ? 1 : 0;
            dist[start] = startCost;
            if (startCost == 0)
                deque.AddFirst(start);
            else
                deque.AddLast(start);
        }

        while (deque.Count > 0)
        {
            var current = deque.First!.Value;
            deque.RemoveFirst();
            var currentDist = dist[current];

            if (current == target)
                return ReconstructBlockers(target, parent, blockedLocationIds);

            foreach (var next in GetNeighbors(current))
            {
                if (next != target && blockedBufferIds.Contains(GetBufferOrZero(next)))
                    continue;

                var stepCost = next != target && IsBlockedLocation(next, blockedLocationIds) ? 1 : 0;
                var candidate = currentDist + stepCost;
                if (dist.TryGetValue(next, out var prevDist) && prevDist <= candidate)
                    continue;

                dist[next] = candidate;
                parent[next] = current;
                if (stepCost == 0)
                    deque.AddFirst(next);
                else
                    deque.AddLast(next);
            }
        }

        return null;
    }

    private long GetBufferOrZero(GridCoord coord) =>
        _bufferIdByCoord.TryGetValue(coord, out var id) ? id : 0;

    private bool IsBlockedLocation(GridCoord coord, IReadOnlySet<long> blockedLocationIds) =>
        _locationIdByCoord.TryGetValue(coord, out var locId) && blockedLocationIds.Contains(locId);

    private IReadOnlyList<long> ReconstructBlockers(
        GridCoord target,
        IReadOnlyDictionary<GridCoord, GridCoord> parent,
        IReadOnlySet<long> blockedLocationIds)
    {
        var path = new List<GridCoord>();
        var cursor = target;
        path.Add(cursor);
        while (parent.TryGetValue(cursor, out var prev))
        {
            cursor = prev;
            path.Add(cursor);
        }
        path.Reverse();

        var blockers = new List<long>();
        foreach (var coord in path)
        {
            if (coord == target)
                continue;
            if (_locationIdByCoord.TryGetValue(coord, out var locId) && blockedLocationIds.Contains(locId))
                blockers.Add(locId);
        }
        return blockers;
    }
}
```

3. 创建 `src/WcsDemo.Wms/Services/ReachabilityService.cs`：
实现 `IReachabilityService` 与 `ReachabilityService`：
- 从 `ILayoutRepository` 读取默认仓库与当前发布版本（`GetCurrentVersionAsync`），若未发布抛 `DomainException("仓库尚未发布有效布局")`。
- 加载 `GridCell`、`BufferPosition`、`Location`（所有有货/锁定/预留库位：`Occupied`、`Locked`、`Reserved`）、以及当前 `ContainerStatus.Staged` 的容器。
- 建立内存态集合：
  - `blockedLocationIds`：状态为 `Occupied` / `Locked` / `Reserved` 的库位集合（叠加 `extraBlockedLocationIds`）。
  - `bufferOccupancy`：每个 `BufferPosition.Id` 当前被占用的计数（来自 `Containers` 中 `Status == Staged` 的 `StagingBufferId`）。
  - `blockedBufferIds`：当前占用数 > 0 的缓冲位。
- 在内存循环规划清障步骤（上限 64 步防死循环）：
  1. 用 `graph.FindMinBlockerChain(starts, targetCoord, blockedLocationIds, blockedBufferIds)` 求最少阻挡链。
  2. 返回 `null` → 抛 `DomainException($"目标库位 {target.Code} 拓扑不可达")`。
  3. 阻挡链为空 → 规划完成，返回 `ReachabilityPlanResult(steps.Count == 0, steps)`。
  4. 取链中第一个阻挡库位 `blockerLocId`（最靠近入口，实现「由近及远」）：
     - 查其当前库位实体与在库容器（若为 `Locked` 等无容器占据，抛 `DomainException($"阻挡库位 {blockerLoc.Code} 当前处于锁定态，无法自动清障")`）。
     - 校验空车可从本层起点到达 `blockerLoc`（`graph.CanEmptyShuttleReach(starts, blockerCoord)`）。
     - 在本层所有剩余容量 > 0 的 `BufferPosition` 中，挑选一个**载货车可无阻挡到达**（`FindMinBlockerChain([blockerCoord], bufferCoord, blockedWithoutBlocker, blockedBufferIds)` 返回空链）的缓冲位；找不到则抛 `DomainException($"第 {target.Layer} 层可用缓冲位不足或通路受阻，无法清障")`。
     - 在内存中更新：`blockedLocationIds.Remove(blockerLocId)`、`bufferOccupancy[chosenBuf.Id]++`、`blockedBufferIds.Add(chosenBuf.Id)`，向 `steps` 追加 `ClearanceStepPlan(container.Id, blockerLocId, chosenBuf.Id, target.Layer)`，继续下一轮迭代。
- `CanRestoreFromBufferAsync(bufferPositionId, originalLocation, extraBlockedLocationIds, ct)`：构建当前图后检查 `FindMinBlockerChain([bufferCoord], originalCoord, blockedLocationIds, blockedBufferWithoutSelf)` 是否返回非空且长度为 0 的直达路径（排除自身所在缓冲位，但保留其他被占缓冲位）。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter ReachabilityServiceTests
```
Expected: `ReachabilityServiceTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Wms tests/WcsDemo.Wms.Tests
git commit -m "feat: 实现 WMS 网格图与 0-1 BFS 载货可达性及清障规划"
```

---

### Task 4: 仓库布局发布、版本回滚与充电/仿真参数服务

**Files:**
- Create: `src/WcsDemo.Wms/Services/LayoutModels.cs`
- Create: `src/WcsDemo.Wms/Services/WmsLayoutValidator.cs`
- Create: `src/WcsDemo.Wms/Services/LayoutService.cs`
- Create: `src/WcsDemo.Wms/Services/SettingsService.cs`
- Create: `tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs`

**Interfaces:**
- Consumes: `ILayoutRepository`、`ILocationRepository`、`IContainerRepository`、`ITransferTaskRepository`、`IChargingPolicyRepository`、`ISimulationSettingRepository`、`IOperationLogRepository`、`IUnitOfWork`。
- Produces:
  - `LayoutDraft` / `LayoutCellDraft` / `LayoutDeviceDraft` / `LayoutChargingStationDraft` / `LayoutBufferDraft`
  - `PublishedLayoutView` / `LayoutVersionSummary` / `SimulatorLayoutExportDto`
  - `WmsLayoutValidator.Validate(LayoutDraft draft)`（双向对称、特殊格至少 1 个连通方向且不得放于 Location 格、每层恰好 1 个充电桩、井道口与 Lift 一一对应且覆盖所有层、每台设备 ID/端口全局唯一、坐标不越界、空车从提升机口可达每个 Location 格）
  - `ILayoutService`: `GetCurrentLayoutAsync`、`ListVersionsAsync`、`GetVersionAsync`、`PublishAsync`、`RollbackAsync`、`ExportForSimulatorAsync`
  - `ISettingsService`: `GetGlobalChargingPolicyAsync`、`ListChargingPoliciesAsync`、`UpdateGlobalChargingPolicyAsync`、`UpsertDeviceChargingPolicyAsync`、`GetSimulationSettingAsync`、`UpdateSimulationSettingAsync`

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Wms.Tests/LayoutAndSettingsServiceTests.cs`，覆盖：
1. 发布合法布局 → 生成版本 1、`Warehouse.CurrentVersionNumber == 1`、按 `GridCellKind.Location` 自动生成 `Locations`（编码 `R2-C01-L01` 等）、写入 `OperationLog`。
2. 存在在库容器或排队/执行中任务时发布新布局或回滚 → 抛 `InvalidOperationException`（映射 HTTP 409）。
3. 网格连通不对称、缺少充电桩、井道口与提升机不匹配、存在孤立不可达库位 → 抛 `DomainException`。
4. 发布版本 2 后回滚到版本 1 → `CurrentVersionNumber == 1`、`Locations` 重建为版本 1 库位集合、但 `GetLatestVersionAsync` 仍返回版本 2（验证已延后技术债区分）。
5. 修改全局 `ChargingPolicy.TargetChargeLevel = 88` → `SimulationSetting.TargetChargeLevel` 同步为 88；导出 `ExportForSimulatorAsync()` 时 `Simulation.TargetChargeLevel == 88`。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter LayoutAndSettingsServiceTests
```
Expected: 编译失败，缺少 `LayoutService`、`SettingsService` 与 `WmsLayoutValidator`。

- [x] **Step 3: 实现布局服务、校验器与设置服务**

1. 创建 `src/WcsDemo.Wms/Services/LayoutModels.cs`（含请求草稿模型 `LayoutDraft`、视图模型 `PublishedLayoutView`、以及与模拟器 `SimulatorLayout` JSON 契约字段完全对齐的 `SimulatorLayoutExportDto`：`Version`、`Warehouse`、`Grid`、`Devices`、`ChargingStations`、`Simulation`，其中 `GridCellType`、`GridDirection`、`DeviceType` 均以字符串枚举名称输出）。

```csharp
using WcsDemo.Domain.Layout;

namespace WcsDemo.Wms.Services;

public sealed record LayoutCellDraft(
    int Layer,
    int Row,
    int Column,
    GridCellKind Kind,
    GridDirection Connectivity);

public sealed record LayoutDeviceDraft(
    string DeviceId,
    DeviceKind Kind,
    int Port,
    int Row,
    int Column,
    int Layer,
    double? InitialBattery);

public sealed record LayoutChargingStationDraft(
    string Code,
    int Layer,
    int Row,
    int Column);

public sealed record LayoutBufferDraft(
    string Code,
    int Layer,
    int Row,
    int Column,
    int Capacity);

public sealed record LayoutDraft(
    string WarehouseName,
    int Rows,
    int Columns,
    int Layers,
    IReadOnlyList<LayoutCellDraft> Cells,
    IReadOnlyList<LayoutDeviceDraft> Devices,
    IReadOnlyList<LayoutChargingStationDraft>? ChargingStations = null,
    IReadOnlyList<LayoutBufferDraft>? Buffers = null);

public sealed record LayoutVersionSummary(
    long Id,
    int VersionNumber,
    DateTime PublishedAt);

public sealed record PublishedLayoutView(
    long WarehouseId,
    string WarehouseName,
    int Rows,
    int Columns,
    int Layers,
    int CurrentVersionNumber,
    DateTime PublishedAt,
    IReadOnlyList<LayoutCellDraft> Cells,
    IReadOnlyList<LayoutDeviceDraft> Devices,
    IReadOnlyList<LayoutChargingStationDraft> ChargingStations,
    IReadOnlyList<LayoutBufferDraft> Buffers);

public sealed record SimulatorWarehouseDto(int Rows, int Columns, int Layers);

public sealed record SimulatorGridCellDto(
    int Layer,
    int Row,
    int Column,
    string Type,
    IReadOnlyList<string> Connectivity);

public sealed record SimulatorGridDto(
    string DefaultType,
    IReadOnlyList<string> DefaultConnectivity,
    IReadOnlyList<SimulatorGridCellDto> Cells);

public sealed record SimulatorDeviceDto(
    string DeviceId,
    string DeviceType,
    int Port,
    int Row,
    int Column,
    int Layer,
    double InitialBattery);

public sealed record SimulatorChargingStationDto(int Layer, int Column, int Row);

public sealed record SimulatorFaultInjectionDto(double RandomFailureRate, int FailOnTaskNumber);

public sealed record SimulatorSimulationDto(
    double TravelSecondsPerCell,
    double ForkSecondsPerOperation,
    double ConveyorSecondsPerSegment,
    double LiftSecondsPerLayer,
    double BatteryDrainPerCell,
    double ForkBatteryDrain,
    double ChargeRatePerSecond,
    double TargetChargeLevel,
    int StatusReportIntervalSeconds,
    SimulatorFaultInjectionDto FaultInjection);

public sealed record SimulatorLayoutExportDto(
    int Version,
    SimulatorWarehouseDto Warehouse,
    SimulatorGridDto Grid,
    IReadOnlyList<SimulatorDeviceDto> Devices,
    IReadOnlyList<SimulatorChargingStationDto> ChargingStations,
    SimulatorSimulationDto Simulation);
```

2. 创建 `src/WcsDemo.Wms/Services/WmsLayoutValidator.cs`：
- 校验维度 `Rows/Columns/Layers >= 1`、`Cells.Count == Rows * Columns * Layers`（禁止重复或缺失网格，保证画布提交完整网格）。
- 校验连通方向双向对称（A 有 `East` 则东侧格必须存在且有 `West`，依次校验四向；指向边界外抛 `DomainException`）。
- 校验每层 `GridCellKind.ChargingStation` 恰好 1 个；所有特殊格（`ChargingStation` / `Buffer` / `HoistAccess`）`Connectivity != GridDirection.None`。
- 若传入 `ChargingStations` / `Buffers`，校验其坐标与 `Cells` 中对应 `ChargingStation` / `Buffer` 格一一匹配；若未传则自动从 `Cells` 提取并生成标准编号 `CHG-L{layer}` / `BUF-L{layer}-R{row}-C{col}`（容量默认 1）。
- 校验 `Devices` 非空、DeviceId 唯一、Port 1–65535 唯一、坐标在仓库范围内；每台 `DeviceKind.Lift` 在每一层 `(layer, lift.Row, lift.Column)` 必须对应 `HoistAccess` 格，且每个 `HoistAccess` 格必须归属某台 `Lift`；`Shuttle` 初始电量 `0..100`。
- 若存在 `Lift`，使用 `WmsGridGraph.CanEmptyShuttleReach` 校验每层每个 `GridCellKind.Location` 格至少可从本层一台提升机井道口空车到达。

3. 创建 `src/WcsDemo.Wms/Services/LayoutService.cs`：
- `PublishAsync(LayoutDraft draft, string? operatorName, CancellationToken ct)`：
  1. 校验空仓约束：若 `await containers.AnyActiveAsync(ct)` 或 `await tasks.AnyActiveAsync(ct)`，抛 `InvalidOperationException("存在在库/暂存容器或未完成任务，禁止发布新布局")`（API 映射 409）。
  2. 调用 `WmsLayoutValidator.Validate(draft)` 得到归一化后的 cells/devices/stations/buffers。
  3. 获取或创建默认仓库（`GetDefaultWarehouseAsync`），更新维度；计算新版本号 `(await layouts.GetLatestVersionAsync(...)?.VersionNumber ?? 0) + 1`。
  4. 将归一化后的 `LayoutDraft` 序列化为 `SnapshotJson`，创建 `LayoutVersion` 并先 `SaveChangesAsync` 获取 `version.Id`；批量写入 `GridCells`、`DeviceInstances`、`ChargingStations`、`BufferPositions`。
  5. 清空旧库位（`await locations.RemoveAllAsync(ct)`），按 `GridCellKind.Location` 批量生成新 `Location(LocationCode.Format(c.Row, c.Column, c.Layer), c.Row, c.Column, c.Layer)`；更新 `warehouse.SetCurrentVersion(version.VersionNumber)`；写入 `OperationLog("Layout", ...)`；`SaveChangesAsync`。
- `RollbackAsync(int versionNumber, string? operatorName, CancellationToken ct)`：
  1. 同样的空仓与无活跃任务校验（抛 `InvalidOperationException`）。
  2. 查询目标 `LayoutVersion`（不存在抛 `KeyNotFoundException`），读取其子表 `GridCells`（从数据库查，不依赖反序列化猜测），重建 `Locations` 集合，`warehouse.SetCurrentVersion(versionNumber)`，记 `OperationLog`，保存并返回 `PublishedLayoutView`。
- `ExportForSimulatorAsync(CancellationToken ct)`：
  - 若尚未发布布局返回 `null`。
  - 读取当前生效版本的 `GridCells`、`DeviceInstances`、`ChargingStations`；读取 `SimulationSetting`（无则用默认值）与全局 `ChargingPolicy`（无则用默认值）。
  - 构造 `SimulatorLayoutExportDto`：
    - `Version = version.VersionNumber`
    - `Simulation.TargetChargeLevel = globalPolicy.TargetChargeLevel`（单一事实来源）
    - `Grid.Cells` 中 `Connectivity` 拆分为 `["North", "East", ...]` 字符串数组。
    - `Devices` 中 `DeviceType` 转为 `Shuttle` / `Conveyor` / `Lift` 字符串。

4. 创建 `src/WcsDemo.Wms/Services/SettingsService.cs`：
- `GetGlobalChargingPolicyAsync` / `GetSimulationSettingAsync`：不存在时自动创建默认实体（或返回只读默认视图并在首次更新时插入）。
- `UpdateGlobalChargingPolicyAsync(...)`：更新（或插入）全局 `ChargingPolicy`，同时获取（或创建）`SimulationSetting` 并将其 `TargetChargeLevel` 同步为 `policy.TargetChargeLevel`；记 `OperationLog("Settings", ...)`。
- `UpdateSimulationSettingAsync(...)`：更新（或插入）`SimulationSetting`，同时获取（或创建）全局 `ChargingPolicy` 并将其 `TargetChargeLevel` 同步为 `setting.TargetChargeLevel`（校验满足 `Critical <= Low <= Target`）；记 `OperationLog("Settings", ...)`。
- `UpsertDeviceChargingPolicyAsync(string deviceId, ...)`：创建或更新单车覆写策略（不改全局 `SimulationSetting`）。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter LayoutAndSettingsServiceTests
```
Expected: `LayoutAndSettingsServiceTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Wms tests/WcsDemo.Wms.Tests
git commit -m "feat: 实现布局发布回滚与仿真/充电策略配置服务"
```

---

### Task 5: 物料、库位分配策略与库存查询服务

**Files:**
- Create: `src/WcsDemo.Wms/Services/ItemService.cs`
- Create: `src/WcsDemo.Wms/Services/ILocationAllocationStrategy.cs`
- Create: `src/WcsDemo.Wms/Services/DefaultLocationAllocationStrategy.cs`
- Create: `src/WcsDemo.Wms/Services/LocationService.cs`
- Create: `src/WcsDemo.Wms/Services/InventoryService.cs`
- Create: `tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`

**Interfaces:**
- Consumes: `IItemRepository`、`ILocationRepository`、`IContainerRepository`、`IInventoryTransactionRepository`、`IOperationLogRepository`、`IReachabilityService`、`IUnitOfWork`。
- Produces:
  - `IItemService`: `CreateAsync`、`UpdateAsync`、`GetByIdAsync`、`ListAsync`
  - `ILocationAllocationStrategy`: `Task<Location?> AllocateAsync(long itemId, IReadOnlySet<long>? excludedLocationIds = null, CancellationToken ct = default)`
  - `ILocationService`: `ListAsync`、`GetByIdAsync`、`EnableAsync`、`DisableAsync`、`AllocateForInboundAsync`
  - `IInventoryService`: `ListContainersAsync`、`GetContainerByIdAsync`、`ListTransactionsAsync`

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Wms.Tests/ItemLocationInventoryServiceTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;
using Xunit;

namespace WcsDemo.Wms.Tests;

public class ItemLocationInventoryServiceTests
{
    [Fact]
    public async Task ItemService_CreateDuplicateSku_ThrowsInvalidOperationException()
    {
        await using var ctx = new InMemoryWmsTestContext();
        var service = new ItemService(ctx.Items, ctx.OperationLogs, ctx.UnitOfWork);

        var created = await service.CreateAsync("SKU-A", "测试物料", "箱装", "admin");
        Assert.Equal("SKU-A", created.Sku);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync("SKU-A", "重复物料", null, "admin"));
    }

    [Fact]
    public async Task DefaultAllocationStrategy_PrefersDirectlyReachableAndSameSkuNearby()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();

        var itemA = new Item("SKU-A", "物料A");
        await ctx.Items.AddAsync(itemA);
        await ctx.Db.SaveChangesAsync();

        // 在 L2 R2-C04-L02 放一个同 SKU 容器，L1 与 L2 空位中应优先同 SKU 且最近邻层/排/列
        var locOccupiedL2 = await ctx.Locations.GetByCodeAsync("R2-C04-L02");
        locOccupiedL2!.Occupy();
        await ctx.Containers.AddAsync(new Container("PAL-EXIST", itemA.Id, 10, locOccupiedL2.Id));
        await ctx.Db.SaveChangesAsync();

        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(
            ctx.Locations, ctx.Containers, reachability);

        var chosen = await strategy.AllocateAsync(itemA.Id);

        Assert.NotNull(chosen);
        // 第 2 层距离 R2-C04-L02 最近的空闲直达库位为 R2-C03-L02
        Assert.Equal("R2-C03-L02", chosen!.Code);
    }

    [Fact]
    public async Task LocationService_DisableAndEnable_AuditsOperationLog()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var service = new LocationService(ctx.Locations, strategy, ctx.OperationLogs, ctx.UnitOfWork);

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        var disabled = await service.DisableAsync(loc!.Id, "admin");
        Assert.Equal(LocationStatus.Disabled, disabled.Status);

        var enabled = await service.EnableAsync(loc.Id, "admin");
        Assert.Equal(LocationStatus.Free, enabled.Status);
        Assert.Equal(2, (await ctx.OperationLogs.ListRecentAsync(10)).Count);
    }

    [Fact]
    public async Task InventoryService_ListsContainersAndTransactions()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-1", "物料1");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        loc!.Occupy();
        var container = new Container("PAL-01", item.Id, 20, loc.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        await ctx.Transactions.AddAsync(new InventoryTransaction(
            InventoryTransactionType.Inbound, item.Id, 20, container.Id, null, loc.Id, "IN-001"));
        await ctx.Db.SaveChangesAsync();

        var service = new InventoryService(ctx.Containers, ctx.Items, ctx.Locations, ctx.Transactions);
        var list = await service.ListContainersAsync(itemId: item.Id);
        var txList = await service.ListTransactionsAsync(container.Id);

        Assert.Single(list);
        Assert.Equal("R2-C01-L01", list[0].LocationCode);
        Assert.Single(txList);
        Assert.Equal(InventoryTransactionType.Inbound, txList[0].Type);
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter ItemLocationInventoryServiceTests
```
Expected: 编译失败，缺少 `ItemService`、`DefaultLocationAllocationStrategy`、`LocationService`、`InventoryService`。

- [x] **Step 3: 实现物料、库位分配与库存服务**

1. 创建 `src/WcsDemo.Wms/Services/ItemService.cs`：
- `CreateAsync(string sku, string name, string? specification, string? operatorName, CancellationToken ct)`：检查 `GetBySkuAsync` 已存在则抛 `InvalidOperationException($"SKU {sku} 已存在")`；构造 `Item`、写入 `OperationLog("Item", ...)`、`SaveChangesAsync`。
- `UpdateAsync(long id, string name, string? specification, string? operatorName, CancellationToken ct)`：不存在抛 `KeyNotFoundException`；调用 `item.Update`、记日志、`SaveChangesAsync`。
- `GetByIdAsync`、`ListAsync`。

2. 创建 `src/WcsDemo.Wms/Services/ILocationAllocationStrategy.cs` 与 `DefaultLocationAllocationStrategy.cs`：

```csharp
using WcsDemo.Domain.Wms;

namespace WcsDemo.Wms.Services;

/// <summary>入库空库位分配策略。</summary>
public interface ILocationAllocationStrategy
{
    Task<Location?> AllocateAsync(
        long itemId,
        IReadOnlySet<long>? excludedLocationIds = null,
        CancellationToken cancellationToken = default);
}
```

`DefaultLocationAllocationStrategy` 分配排序原则（对齐 Spec 4.1）：
1. 查询全部 `LocationStatus.Free` 库位，排除 `excludedLocationIds`。
2. 查询该 `itemId` 当前在库容器所在库位列表作为同 SKU 参考点。
3. 将候选库位按以下优先级排序：
   - 第一优先：若存在同 SKU 在库容器，按距最近同 SKU 库位的曼哈顿距离（`Math.Abs(Layer - r.Layer) * 100 + Math.Abs(Row - r.Row) + Math.Abs(Column - r.Column)`）；否则全部为 `0`。
   - 第二优先：`Row`、`Column`、`Layer` 升序（对齐 Spec 4.1「排/列/层顺序分配」）。
4. 逐个调用 `reachabilityService.IsLocationDirectlyReachableForInboundAsync(candidate, ct)`：优先返回首个直接载货可达的空库位；若全部空位均不直达（需要清障），返回排序最靠前且拓扑可达（即清障规划可成功，若均不可清障则返回 null 由上层按需处理）的空库位。

3. 创建 `src/WcsDemo.Wms/Services/LocationService.cs`：
- `ListAsync(LocationStatus? status = null, int? layer = null)`、`GetByIdAsync(long id)`、`EnableAsync(long id, string? operatorName)`、`DisableAsync(long id, string? operatorName)`、`AllocateForInboundAsync(...)`。

4. 创建 `src/WcsDemo.Wms/Services/InventoryService.cs`：
- 聚合 `Container` + `Item`（SKU、Name）+ `Location`（Code、Row、Column、Layer）返回只读 `ContainerView`；支持按 `sku`、`itemId`、`status` 过滤；提供 `ListTransactionsAsync(long? containerId = null, int take = 100)` 返回 `InventoryTransactionView`。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter ItemLocationInventoryServiceTests
```
Expected: `ItemLocationInventoryServiceTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Wms tests/WcsDemo.Wms.Tests
git commit -m "feat: 实现物料、默认库位分配策略与库存查询服务"
```

---

### Task 6: 移库、清障编排与 WCS 任务完成/失败回调

**Files:**
- Create: `src/WcsDemo.Wms/Services/RelocationService.cs`
- Create: `src/WcsDemo.Wms/Services/WmsTaskCompletionCallback.cs`
- Create: `tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`

**Interfaces:**
- Consumes: `IMoveOrderRepository`、`IContainerRepository`、`ILocationRepository`、`ILayoutRepository`、`ITransferTaskRepository`、`ITaskEventRepository`、`IInventoryTransactionRepository`、`IOperationLogRepository`、`IReachabilityService`、`IUnitOfWork`。
- Produces:
  - `IRelocationService`:
    - `Task<MoveOrder> CreateAndStartAsync(long containerId, long targetLocationId, string? operatorName, CancellationToken ct = default)`
    - `Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken ct = default)`
    - `Task<IReadOnlyList<MoveOrder>> ListAsync(MoveOrderStatus? status = null, CancellationToken ct = default)`
    - `Task ScheduleClearanceAsync(TransferTask parentTask, IReadOnlyList<ClearanceStepPlan> clearanceSteps, string? operatorName, CancellationToken ct = default)`
    - `Task TryTriggerRestoreAsync(TransferTask parentTask, CancellationToken ct = default)`
  - `WmsTaskCompletionCallback : ITaskCompletionCallback`

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Wms.Tests/RelocationAndCallbackTests.cs`，覆盖以下核心场景：
1. **直达业务移库 + 完成回调**：
   - `CreateAndStartAsync` 校验源库位 `Occupied`、目标库位 `Free`，将源库位置 `Reserved`、目标库位置 `Locked`，创建 `MoveOrder(Executing)` 与 `TransferTask(Move, Queued)`。
   - 调用 `WmsTaskCompletionCallback.OnTaskCompletedAsync(task.Id)`：目标库位变 `Occupied`、源库位变 `Free`、`Container.LocationId` 更新为目标库位、写 `InventoryTransaction(Move)`、`MoveOrder.Status == Completed`。
2. **需要清障的业务移库 → 清障完成解除父任务等待 → 父任务完成 → LIFO 恢复原位**：
   - 构造盲巷道阻挡链 `(2,1)` 与 `(2,2)` 挡住目标或源库位。
   - `CreateAndStartAsync` 先触发 `ScheduleClearanceAsync`：生成 2 条清障 `MoveOrder`（`ParentTaskId == parentTask.Id`）和 2 个 `TransferTask(Clearance, Priority = parentPriority + 30)`，父任务 `WaitingForClearance == true`，阻挡源库位均置为 `Reserved`，写入 `TaskEvent(Clearance)`。
   - 依次回调第 1、第 2 个清障任务完成：各自容器 `StageTo(bufferId, origLocId, parentTask.Id)`，各自原库位 `Release()`，写 `InventoryTransaction(Clearance)`；第 1 个完成后父任务仍为 `WaitingForClearance == true`，第 2 个完成后父任务解除等待（`WaitingForClearance == false`）。
   - 父任务完成后回调 `OnTaskCompletedAsync(parentTask.Id)`：原业务移库落账完成，同时按 **LIFO（后移入缓冲位的先恢复）** 生成恢复 `MoveOrder`（`AddRestoreLine`）与 `TransferTask(Restore, Priority = 70)`，记录 `TaskEvent(Restore)`；验证恢复任务顺序为第 2 个阻挡货先恢复、第 1 个阻挡货后恢复。
   - 依次回调恢复任务完成：容器 `RestoreTo(origLocId)`、原库位 `Occupy()`、写 `InventoryTransaction(Restore)`。
3. **恢复不可达 / 原库位不可用时**：父任务保持 `Completed`，写入 `TaskEvent(Fault)` 与 `OperationLog`，或恢复任务被标记 `Failed("RESTORE_BLOCKED")`，不回滚已完成的父任务与已完成的清障移库。
4. **清障任务失败回调**：`OnTaskFailedAsync(clearanceTaskId, "DEVICE_FAULT")` 将对应清障 `MoveOrder` 标记 `Failed`，写 `TaskEvent(Fault)` 与 `OperationLog`，不回滚其他已完成的清障。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter RelocationAndCallbackTests
```
Expected: 编译失败，缺少 `RelocationService` 与 `WmsTaskCompletionCallback`。

- [x] **Step 3: 实现 `RelocationService` 与 `WmsTaskCompletionCallback`**

关键实现细节（全部写入计划代码块）：
1. 编号生成工具方法（如 `OrderNoGenerator.Next(string prefix)`）：使用 `$"{prefix}-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"`（长度 ≤ 27，严格满足 `varchar(32)` 限制）。
2. `RelocationService.CreateAndStartAsync`：
   - 校验容器存在且 `Status == ContainerStatus.InStock`、`LocationId is not null`。
   - 校验源库位 `Status == LocationStatus.Occupied`、目标库位 `Status == LocationStatus.Free`。
   - 调用 `reachability.PlanForMoveAsync(sourceLoc, targetLoc, ct)`（若无法清障，此处直接抛 `DomainException`，尚未修改任何实体状态！）。
   - `sourceLoc.Reserve()`、`targetLoc.Lock()`。
   - 创建 `MoveOrder`、`AddLine(container.Id, sourceLoc.Id, targetLoc.Id)`、`Start()`。
   - 创建 `TransferTask(OrderNoGenerator.Next("TSK"), TransferTaskType.Move, priority: 50, sourceLoc.Code, targetLoc.Code, moveOrder.OrderNo)`。
   - `SaveChangesAsync`（获取 `parentTask.Id`）。
   - 若 `plan.ClearanceSteps.Count > 0`，调用 `ScheduleClearanceAsync(parentTask, plan.ClearanceSteps, operatorName, ct)` 并 `SaveChangesAsync`。
3. `RelocationService.ScheduleClearanceAsync`：
   - 对每个 `ClearanceStepPlan`：
     - 读取源库位与缓冲位（从当前生效版本 `ListBufferPositionsAsync` 匹配 `step.TargetBufferId`）。
     - 若源库位当前为 `Occupied` 则调用 `sourceLoc.Reserve()`（注意：若源库位已被同一事务锁定不重复调用）。
     - 生成清障 `MoveOrder(OrderNoGenerator.Next("CLR"), parentTask.Id)`、`AddClearanceLine(step.ContainerId, step.SourceLocationId, step.TargetBufferId)`、`Start()`。
     - 生成清障 `TransferTask(OrderNoGenerator.Next("TSK"), TransferTaskType.Clearance, parentTask.Priority + 30, sourceLoc.Code, buffer.Code, clrOrder.OrderNo, parentTask.Id)`。
   - 调用 `parentTask.MarkWaitingForClearance()`，并记录 `TaskEvent(parentTask.Id, TaskEventType.Clearance, $"生成 {clearanceSteps.Count} 个清障任务")` 与 `OperationLog`。
4. `WmsTaskCompletionCallback`：
   - 注入 `ITransferTaskRepository`、`IInboundOrderRepository`、`IOutboundOrderRepository`、`IMoveOrderRepository`、`IContainerRepository`、`ILocationRepository`、`ILayoutRepository`、`IInventoryTransactionRepository`、`ITaskEventRepository`、`IOperationLogRepository`、`IRelocationService`、`IUnitOfWork`。
   - `OnTaskCompletedAsync(long transferTaskId, CancellationToken ct)`：
     - `TransferTaskType.Inbound`：按 `OrderNo` 查 `InboundOrder`，遍历或按目标库位编码匹配明细（每条明细一个入库任务，源=输送线、目标=库位编码），找到目标 `Location`，调用 `loc.Occupy()`，创建 `Container(Barcode = $"PAL-{order.OrderNo}-{loc.Code}", line.ItemId, line.Quantity, loc.Id)` 并写 `InventoryTransaction(Inbound)`；若同一 `InboundOrder` 关联的所有库位都已落地完成，则 `order.Complete()`；最后调用 `relocation.TryTriggerRestoreAsync(task, ct)`。
     - `TransferTaskType.Outbound`：按 `OrderNo` 查 `OutboundOrder`，找到 `SourceLocationId` 匹配的明细与 `Container`，调用 `container.Ship()`、`sourceLoc.Release()`、写 `InventoryTransaction(Outbound)`；若该单所有关联出库任务/明细均完成，则 `order.Complete()`；最后调用 `relocation.TryTriggerRestoreAsync(task, ct)`。
     - `TransferTaskType.Move`：按 `OrderNo` 查 `MoveOrder`，取 `line`，更新 `container.MoveTo(targetLocId)`、`sourceLoc.Release()`、`targetLoc.Occupy()`、写 `InventoryTransaction(Move)`、`moveOrder.Complete()`；调用 `relocation.TryTriggerRestoreAsync(task, ct)`。
     - `TransferTaskType.Clearance`：按 `OrderNo` 查 `MoveOrder`，调用 `container.StageTo(targetBufferId, sourceLocId, parentTaskId)`、`sourceLoc.Release()`、写 `InventoryTransaction(Clearance, ..., toBufferId: targetBufferId)`、`moveOrder.Complete()`；检查同 `ParentTaskId` 下所有 `Clearance` 类型子任务是否均已 `Completed`，若是则查出父任务并调用 `parentTask.ClearanceFinished()`。
     - `TransferTaskType.Restore`：按 `OrderNo` 查 `MoveOrder`，调用 `container.RestoreTo(targetLocId)`、`targetLoc.Occupy()`、写 `InventoryTransaction(Restore, ..., fromBufferId: sourceBufferId)`、`moveOrder.Complete()`。
     - `TransferTaskType.Charge` / `TransferTaskType.LeaveCharger`：无 WMS 单据，直接忽略返回。
   - `RelocationService.TryTriggerRestoreAsync(TransferTask parentTask, CancellationToken ct)`：
     - 查询 `containers.ListStagedByParentTaskAsync(parentTask.Id, ct)`，按 `Id` **降序**排列（LIFO：后暂存者自增 `Id` 更大，优先恢复）。
     - 若为空直接返回。
     - 逐个校验原库位仍存在且状态为 `Free`（若不可用或 `reachability.CanRestoreFromBufferAsync` 返回 `false`），创建恢复 `MoveOrder` 后直接标 `Fail()`，创建恢复 `TransferTask` 先 `Fail("RESTORE_BLOCKED")`（或由领域 `TransferTask.Fail("RESTORE_BLOCKED")` 从 `Queued` 失败，保留现场等待人工介入），同时写 `TaskEvent(Fault)` 与 `OperationLog`；若可达，则预锁原库位 `origLoc.Lock()`，创建 `MoveOrder`（`AddRestoreLine`、`Start()`）与 `TransferTask(Restore, priority: 70, buffer.Code, origLoc.Code, rstOrder.OrderNo, parentTask.Id)`，写 `TaskEvent(Restore)`。
   - `OnTaskFailedAsync(long transferTaskId, string errorCode, CancellationToken ct)`：
     - 记录 `TaskEvent(transferTaskId, TaskEventType.Fault, errorCode)` 与 `OperationLog("TaskFault", ...)`。
     - 若为 `Move` / `Clearance` / `Restore`，将对应 `MoveOrder.Fail()`。
     - 不回滚任何已完成的清障移库，保留现场（对齐 Spec 7.3）。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter RelocationAndCallbackTests
```
Expected: `RelocationAndCallbackTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Wms tests/WcsDemo.Wms.Tests
git commit -m "feat: 实现移库、清障编排、LIFO 恢复与任务完成回调"
```

---

### Task 7: 入库与出库业务服务及 WMS 模块 DI 注册

**Files:**
- Create: `src/WcsDemo.Wms/Services/InboundService.cs`
- Create: `src/WcsDemo.Wms/Services/OutboundService.cs`
- Create: `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`
- Create: `tests/WcsDemo.Wms.Tests/InboundOutboundServiceTests.cs`

**Interfaces:**
- Consumes: `IInboundOrderRepository`、`IOutboundOrderRepository`、`IItemRepository`、`ILocationRepository`、`IContainerRepository`、`ILayoutRepository`、`ITransferTaskRepository`、`ILocationService`、`IReachabilityService`、`IRelocationService`、`IOperationLogRepository`、`IUnitOfWork`。
- Produces:
  - `OrderLineInput(long ItemId, int Quantity)`
  - `IInboundService`: `CreateAsync`、`ReceiveAsync`、`CancelAsync`、`GetByNoAsync`、`ListAsync`
  - `IOutboundService`: `CreateAsync`、`AllocateAsync`、`StartPickingAsync`、`CancelAsync`、`GetByNoAsync`、`ListAsync`
  - `WmsServiceCollectionExtensions.AddWcsWms(this IServiceCollection services)`（注册全部 WMS 服务、策略与 `ITaskCompletionCallback`）

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Wms.Tests/InboundOutboundServiceTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Wms.Services;
using WcsDemo.Wms.Tests.TestDoubles;
using Xunit;

namespace WcsDemo.Wms.Tests;

public class InboundOutboundServiceTests
{
    private static (InboundService inbound, OutboundService outbound, WmsTaskCompletionCallback callback) BuildServices(
        InMemoryWmsTestContext ctx)
    {
        var reachability = new ReachabilityService(ctx.Layouts, ctx.Locations, ctx.Containers);
        var strategy = new DefaultLocationAllocationStrategy(ctx.Locations, ctx.Containers, reachability);
        var locationService = new LocationService(ctx.Locations, strategy, ctx.OperationLogs, ctx.UnitOfWork);
        var relocation = new RelocationService(
            ctx.MoveOrders, ctx.Containers, ctx.Locations, ctx.Layouts, ctx.Tasks,
            ctx.TaskEvents, ctx.OperationLogs, reachability, ctx.UnitOfWork);
        var callback = new WmsTaskCompletionCallback(
            ctx.Tasks, ctx.InboundOrders, ctx.OutboundOrders, ctx.MoveOrders,
            ctx.Containers, ctx.Locations, ctx.Layouts, ctx.Transactions,
            ctx.TaskEvents, ctx.OperationLogs, relocation, ctx.UnitOfWork);
        var inbound = new InboundService(
            ctx.InboundOrders, ctx.Items, ctx.Layouts, ctx.Tasks,
            locationService, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);
        var outbound = new OutboundService(
            ctx.OutboundOrders, ctx.Items, ctx.Containers, ctx.Locations, ctx.Layouts,
            ctx.Tasks, reachability, relocation, ctx.OperationLogs, ctx.UnitOfWork);

        return (inbound, outbound, callback);
    }

    [Fact]
    public async Task Inbound_CreateReceiveAndComplete_CreatesContainerAndCompletesOrder()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-IN", "标准料箱");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var (inbound, _, callback) = BuildServices(ctx);

        var order = await inbound.CreateAsync(null, [new OrderLineInput(item.Id, 10)], "admin");
        Assert.Equal(InboundOrderStatus.Created, order.Status);

        var receiving = await inbound.ReceiveAsync(order.OrderNo, "admin");
        Assert.Equal(InboundOrderStatus.Receiving, receiving.Status);
        var assignedLocId = receiving.Lines.Single().TargetLocationId!.Value;
        var loc = await ctx.Locations.GetByIdAsync(assignedLocId);
        Assert.Equal(LocationStatus.Locked, loc!.Status);

        var task = (await ctx.Tasks.ListQueuedAsync()).Single();
        Assert.Equal(TransferTaskType.Inbound, task.Type);
        Assert.Equal("CONVEYOR-01", task.SourceCode);
        Assert.Equal(loc.Code, task.TargetCode);

        task.Start();
        task.Complete();
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(task.Id);

        var updatedOrder = await inbound.GetByNoAsync(order.OrderNo);
        Assert.Equal(InboundOrderStatus.Completed, updatedOrder!.Status);
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(assignedLocId))!.Status);
        Assert.Single(await ctx.Containers.ListByItemAsync(item.Id));
        Assert.Single(await ctx.Transactions.ListRecentAsync(10));
    }

    [Fact]
    public async Task Outbound_ExactPalletMatch_AllocatePickCompleteAndCancelReleasesReservation()
    {
        await using var ctx = new InMemoryWmsTestContext();
        await ctx.SeedStandardLayoutAsync();
        var item = new Item("SKU-OUT", "整托物料");
        await ctx.Items.AddAsync(item);
        await ctx.Db.SaveChangesAsync();

        var loc = await ctx.Locations.GetByCodeAsync("R2-C01-L01");
        loc!.Occupy();
        var container = new Container("PAL-OUT-01", item.Id, 25, loc.Id);
        await ctx.Containers.AddAsync(container);
        await ctx.Db.SaveChangesAsync();

        var (_, outbound, callback) = BuildServices(ctx);

        // 非整托数量（20 != 25）应拒绝分配
        var mismatchOrder = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 20)], "admin");
        await Assert.ThrowsAsync<DomainException>(() => outbound.AllocateAsync(mismatchOrder.OrderNo, "admin"));

        // 取消后验证整托分配与取消释放预留
        await outbound.CancelAsync(mismatchOrder.OrderNo, "admin");

        var order1 = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 25)], "admin");
        await outbound.AllocateAsync(order1.OrderNo, "admin");
        Assert.Equal(LocationStatus.Reserved, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);

        await outbound.CancelAsync(order1.OrderNo, "admin");
        Assert.Equal(LocationStatus.Occupied, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);

        var order2 = await outbound.CreateAsync(null, [new OrderLineInput(item.Id, 25)], "admin");
        await outbound.AllocateAsync(order2.OrderNo, "admin");
        await outbound.StartPickingAsync(order2.OrderNo, "admin");

        var task = (await ctx.Tasks.ListQueuedAsync()).Single();
        Assert.Equal(TransferTaskType.Outbound, task.Type);
        Assert.Equal(loc.Code, task.SourceCode);
        Assert.Equal("CONVEYOR-01", task.TargetCode);

        task.Start();
        task.Complete();
        await ctx.Db.SaveChangesAsync();

        await callback.OnTaskCompletedAsync(task.Id);

        var completed = await outbound.GetByNoAsync(order2.OrderNo);
        Assert.Equal(OutboundOrderStatus.Completed, completed!.Status);
        Assert.Equal(ContainerStatus.Outbound, (await ctx.Containers.GetByIdAsync(container.Id))!.Status);
        Assert.Equal(LocationStatus.Free, (await ctx.Locations.GetByIdAsync(loc.Id))!.Status);
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj --filter InboundOutboundServiceTests
```
Expected: 编译失败，缺少 `InboundService`、`OutboundService`、`WmsServiceCollectionExtensions`。

- [x] **Step 3: 实现 `InboundService`、`OutboundService` 与 `WmsServiceCollectionExtensions`**

1. 创建 `src/WcsDemo.Wms/Services/InboundService.cs`：
- `CreateAsync(string? orderNo, IReadOnlyList<OrderLineInput> lines, string? operatorName, CancellationToken ct)`：校验 `lines.Count > 0`，逐行校验 `Item` 存在、生成默认单号 `IN-...`（若指定则校验唯一不重复）、`AddLine`、记 `OperationLog`、保存。
- `ReceiveAsync(string orderNo, string? operatorName, CancellationToken ct)`：
  1. 查询入库单（不存在抛 `KeyNotFoundException`），若 `Status != Created` 交由 `order.StartReceiving()` 校验（提前不乱锁库位）；校验明细非空。
  2. 先只读分配目标库位（维护本地 `chosenLocationIds` 集合避免多行分配同一库位），找不到空闲库位抛 `DomainException("可用空闲库位不足")`；逐条调用 `reachability.PlanForInboundOrOutboundAsync(loc, chosenLocationIds, ct)` 预规划清障（若任一行无法清障则提前抛 `DomainException`，保证前序无脏锁）。
  3. 确定输送线起点编号（从当前布局首个 `DeviceKind.Conveyor` 取 `DeviceId`，缺省 `"CONVEYOR-01"`）。
  4. 调用 `order.StartReceiving()`，为每行执行 `targetLoc.Lock()`、`line.AssignTarget(targetLoc.Id)`、创建 `TransferTask(Inbound, priority: 50, conveyorCode, targetLoc.Code, order.OrderNo)` 并先 `SaveChangesAsync` 取得 `task.Id`；若对应行有清障步骤则调用 `relocation.ScheduleClearanceAsync(task, plan.ClearanceSteps, operatorName, ct)`，最后记日志并 `SaveChangesAsync`。
- `CancelAsync`：校验仅 `Created` 或未生成已完成库存的 `Receiving` 可取消；若在 `Receiving` 取消且无已完成行（若已有 `Occupied` 行或活跃清障，抛 `InvalidOperationException("存在已执行或清障中任务，不能直接取消")`），否则释放已锁目标库位并将关联 `Queued` 任务标记失败或仅在 `Created` 状态允许取消（建议严格对齐现实仓储：**仅 `Created` 状态允许取消入库单**，或 `Receiving` 且无已开始任务；为稳妥起见，若 `Status == Receiving` 检查关联任务无 `Executing`/`Completed` 时释放锁位并将排队任务 `Fail("ORDER_CANCELLED")`，否则抛 `InvalidOperationException`）。

2. 创建 `src/WcsDemo.Wms/Services/OutboundService.cs`：
- `CreateAsync`：校验明细与物料存在，创建 `OutboundOrder`。
- `AllocateAsync(string orderNo, string? operatorName, CancellationToken ct)`：
  1. 校验单据为 `Created` 且明细非空。
  2. 加载所有 `InStock` 容器与所有 `Occupied` 库位，按「同层/排/列升序」匹配**整托**：`c.ItemId == line.ItemId && c.Status == ContainerStatus.InStock && c.Quantity == line.Quantity && loc.Status == LocationStatus.Occupied`，且未被本单前序行选中；匹配不到抛 `DomainException($"物料 {item.Sku} 缺少数量为 {line.Quantity} 的可用整托库存")`。
  3. 全部明细匹配成功后再统一执行：`order.Allocate()`、逐行 `line.Reserve(container.Id, loc.Id)` 与 `loc.Reserve()`、记日志并 `SaveChangesAsync`。
- `StartPickingAsync(string orderNo, string? operatorName, CancellationToken ct)`：
  1. 校验单据为 `Allocated`。
  2. 对每条明细的 `SourceLocationId` 查询 `Location`，调用 `reachability.PlanForInboundOrOutboundAsync(sourceLoc, null, ct)`（预规划全部明细的可达性与清障步骤）。
  3. 取输送线终点编号，调用 `order.StartPicking()`，为每条明细创建 `TransferTask(Outbound, priority: 60, sourceLoc.Code, conveyorCode, order.OrderNo)` 并 `SaveChangesAsync`，有清障步骤则调用 `relocation.ScheduleClearanceAsync(...)`，记日志并 `SaveChangesAsync`。
- `CancelAsync(string orderNo, string? operatorName, CancellationToken ct)`：
  - 若 `Status == Allocated`，先将每条明细 `SourceLocationId` 对应的 `Location.CancelReservation()` 释放预留，再 `order.Cancel()`；`Created` 直接 `order.Cancel()`；`Picking` 及之后状态由 `order.Cancel()` 抛 `DomainException`。

3. 创建 `src/WcsDemo.Wms/WmsServiceCollectionExtensions.cs`：

```csharp
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Wcs;
using WcsDemo.Wms.Services;

namespace WcsDemo.Wms;

/// <summary>WMS 模块服务注册。</summary>
public static class WmsServiceCollectionExtensions
{
    public static IServiceCollection AddWcsWms(this IServiceCollection services)
    {
        services.AddScoped<IReachabilityService, ReachabilityService>();
        services.AddScoped<ILayoutService, LayoutService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IItemService, ItemService>();
        services.AddScoped<ILocationAllocationStrategy, DefaultLocationAllocationStrategy>();
        services.AddScoped<ILocationService, LocationService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<IRelocationService, RelocationService>();
        services.AddScoped<IInboundService, InboundService>();
        services.AddScoped<IOutboundService, OutboundService>();
        services.AddScoped<ITaskCompletionCallback, WmsTaskCompletionCallback>();
        return services;
    }
}
```

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.Wms.Tests/WcsDemo.Wms.Tests.csproj
```
Expected: `WcsDemo.Wms.Tests` 全部测试通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.Wms tests/WcsDemo.Wms.Tests
git commit -m "feat: 实现入库/出库业务服务与 WMS 模块依赖注入扩展"
```

---

### Task 8: WebApi 基础设施、JWT 认证、RBAC 授权与用户/角色管理

**Files:**
- Modify: `src/WcsDemoWebApi/WcsDemoWebApi.csproj`
- Modify: `src/WcsDemoWebApi/appsettings.json`
- Modify: `src/WcsDemoWebApi/appsettings.Development.json`
- Modify: `src/WcsDemoWebApi/Program.cs`
- Create: `src/WcsDemoWebApi/Common/ApiResponse.cs`
- Create: `src/WcsDemoWebApi/Common/GlobalExceptionHandler.cs`
- Create: `src/WcsDemoWebApi/Auth/JwtOptions.cs`
- Create: `src/WcsDemoWebApi/Auth/JwtTokenService.cs`
- Create: `src/WcsDemoWebApi/Auth/AuthPolicies.cs`
- Create: `src/WcsDemoWebApi/Auth/SimulatorApiKeyOptions.cs`
- Create: `src/WcsDemoWebApi/Controllers/AuthController.cs`
- Create: `src/WcsDemoWebApi/Controllers/UsersController.cs`
- Create: `src/WcsDemoWebApi/Controllers/RolesController.cs`
- Create: `src/WcsDemoWebApi/Controllers/OperationLogsController.cs`
- Modify: `tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj`
- Create: `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs`
- Create: `tests/WcsDemoWebApi.Tests/AuthAndUserTests.cs`

**Interfaces:**
- Consumes: `WcsDbContext`、`ApplicationUser`、`AppRoles`、`IdentitySeeder`、`IOperationLogRepository`、`IUnitOfWork`、`AddWcsInfrastructure`、`AddWcsIdentity`、`AddWcsWms`。
- Produces:
  - `ApiResponse<T>(bool Success, T? Data, string? Message = null)`
  - `GlobalExceptionHandler : IExceptionHandler`（`DomainException` → 400，`KeyNotFoundException` → 404，`InvalidOperationException` → 409，`UnauthorizedAccessException` → 401，兜底 500）
  - `AuthPolicies`:
    - `ViewerOrAbove`（`Admin`, `Operator`, `Viewer`）
    - `OperatorOrAbove`（`Admin`, `Operator`）
    - `AdminOnly`（`Admin`）
  - `POST /api/v1/auth/login`（匿名）、`GET /api/v1/auth/me`（认证）
  - `GET/POST /api/v1/users`、`PUT /api/v1/users/{id}`、`PUT /api/v1/users/{id}/roles`、`PUT /api/v1/users/{id}/password`（`AdminOnly`）
  - `GET /api/v1/roles`（`AdminOnly`）、`GET /api/v1/operation-logs`（`ViewerOrAbove`）
  - `/health`（健康检查，匿名可访问）

- [x] **Step 1: 写失败测试**

1. 修改 `tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj`，加入：
```xml
<PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.1" />
<PackageReference Include="Microsoft.EntityFrameworkCore.InMemory" Version="9.0.23" />
```

2. 创建 `tests/WcsDemoWebApi.Tests/WcsWebApiFactory.cs`：
- 继承 `WebApplicationFactory<Program>`，在 `ConfigureWebHost` 中设置：
  - `Jwt:SigningKey`（测试用 32+ 字节密钥）、`Jwt:Issuer`、`Jwt:Audience`
  - `Serilog` 仅输出控制台（避免测试占用日志文件锁）
  - 使用独立内存库名 `_dbName = $"webapi-tests-{Guid.NewGuid():N}"`
  - **关键 EF Core 9 清理**：移除所有 `DbContextOptions<WcsDbContext>`、通用 `DbContextOptions` 以及 `Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<WcsDbContext>` 注册，再注册 `services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(_dbName))`。
- 公开辅助方法 `CreateAuthenticatedClientAsync(string userName, string password)`、`SeedUserAsync(string userName, string password, string role)`。

3. 创建 `tests/WcsDemoWebApi.Tests/AuthAndUserTests.cs`：
- `admin / Admin@123` 登录返回非空 JWT，访问 `/api/v1/auth/me` 返回 `UserName = "admin"` 与 `Roles = ["Admin"]`。
- 错误密码登录返回 401 ProblemDetails；停用用户登录返回 401。
- `Viewer` 用户访问 `/api/v1/users` 返回 403 Forbidden；匿名访问 `/api/v1/auth/me` 返回 401 Unauthorized；匿名访问 `/health` 返回 200。
- `Admin` 创建 `Operator` 用户、修改角色、查询操作日志正常。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter AuthAndUserTests
```
Expected: 编译失败，`Program` 未声明为 public partial class，且缺少认证与响应基础设施。

- [x] **Step 3: 实现 WebApi 基础设施与认证/用户控制器**

1. 更新 `src/WcsDemoWebApi/WcsDemoWebApi.csproj`，引入：
- `Microsoft.AspNetCore.Authentication.JwtBearer` `10.0.1`
- `Serilog.AspNetCore` `10.0.0`
- `Serilog.Sinks.File` `7.0.0`

2. 更新 `src/WcsDemoWebApi/appsettings.json`（保留 `ConnectionStrings:WcsDatabase`，新增 `Jwt`（`Issuer`、`Audience`、`SigningKey`、`ExpireMinutes`）、`Identity:SeedDefaultAdmin: true`、`SimulatorAuth:ApiKey: ""` 与 `Serilog` 配置节，滚动日志文件写入 `logs/wcs-.log`）。

3. 创建 `src/WcsDemoWebApi/Common/ApiResponse.cs` 与 `GlobalExceptionHandler.cs`：

```csharp
// src/WcsDemoWebApi/Common/ApiResponse.cs
namespace WcsDemoWebApi.Common;

public sealed record ApiResponse<T>(bool Success, T? Data, string? Message = null)
{
    public static ApiResponse<T> Ok(T data, string? message = null) => new(true, data, message);
}
```

```csharp
// src/WcsDemoWebApi/Common/GlobalExceptionHandler.cs
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using WcsDemo.Domain.Common;

namespace WcsDemoWebApi.Common;

public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            DomainException => (StatusCodes.Status400BadRequest, "业务规则校验失败"),
            ArgumentException => (StatusCodes.Status400BadRequest, "请求参数无效"),
            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "未授权访问"),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "目标资源不存在"),
            InvalidOperationException => (StatusCodes.Status409Conflict, "当前状态冲突"),
            _ => (StatusCodes.Status500InternalServerError, "服务器内部错误"),
        };

        if (status >= 500)
            logger.LogError(exception, "未处理异常：{Path}", httpContext.Request.Path);
        else
            logger.LogWarning("业务异常 {Status}：{Message}", status, exception.Message);

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = status >= 500 ? "服务器处理请求时发生异常，请查看日志" : exception.Message,
            Instance = httpContext.Request.Path,
        };
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
```

4. 创建 `src/WcsDemoWebApi/Auth/JwtOptions.cs`、`JwtTokenService.cs`、`AuthPolicies.cs`、`SimulatorApiKeyOptions.cs`：
- `JwtTokenService` 使用 `JwtSecurityTokenHandler` 与 `SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey))` 签发包含 `sub`、`unique_name`、`jti` 及每个角色 `ClaimTypes.Role` 的 Token。
- `AuthPolicies` 定义：
  - `ViewerOrAbove`：要求角色 `Admin`, `Operator`, `Viewer`
  - `OperatorOrAbove`：要求角色 `Admin`, `Operator`
  - `AdminOnly`：要求角色 `Admin`

5. 创建 `AuthController`、`UsersController`、`RolesController`、`OperationLogsController`：
- 所有控制器均带 `[ApiController]`、`[Route("api/v1/...")]`，正常结果包装为 `ApiResponse<T>.Ok(...)`。
- `AuthController.Login` 校验 `UserManager.FindByNameAsync`、`user.IsActive`、`UserManager.CheckPasswordAsync`，失败统一抛 `UnauthorizedAccessException("用户名或密码错误")` 或 `"账号已停用"`，成功记录 `OperationLog("Auth", ...)` 并返回 `{ Token, ExpiresAt, UserName, DisplayName, Roles }`。
- `UsersController`（`[Authorize(Policy = AuthPolicies.AdminOnly)]`）支持用户列表、创建（校验角色存在于 `AppRoles.All`）、修改显示名与启用状态、重置角色、重置密码，并写入 `OperationLog`。

6. 更新 `src/WcsDemoWebApi/Program.cs`：
- 注册 `Serilog`、`AddProblemDetails`、`AddExceptionHandler<GlobalExceptionHandler>()`、`AddControllers`（JSON 序列化采用 `JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)` + camelCase）、`AddOpenApi`、`AddWcsInfrastructure`、`AddWcsIdentity`、`AddWcsWms`、JWT Bearer 认证与 `Authorization` 策略、健康检查（`AddHealthChecks().AddDbContextCheck<WcsDbContext>("database")` 或自定义轻量 DbContext 连通检查）。
- 中间件顺序：`UseExceptionHandler()` → `UseSerilogRequestLogging()` → `UseAuthentication()` → `UseAuthorization()` → `MapControllers()` → `MapHealthChecks("/health")`（允许匿名）。
- 启动时若配置 `Identity:SeedDefaultAdmin == true`（默认 true），执行 `await IdentitySeeder.SeedAsync(app.Services)`。
- 文件末尾添加 `public partial class Program;` 供 `WebApplicationFactory<Program>` 使用。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter AuthAndUserTests
```
Expected: `AuthAndUserTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemoWebApi tests/WcsDemoWebApi.Tests
git commit -m "feat: 实现 WebApi 全局异常处理、Serilog、JWT 认证与用户角色管理"
```

---

### Task 9: WebApi 布局、仿真与充电策略控制器

**Files:**
- Create: `src/WcsDemoWebApi/Controllers/LayoutsController.cs`
- Create: `src/WcsDemoWebApi/Controllers/SettingsController.cs`
- Create: `tests/WcsDemoWebApi.Tests/LayoutsAndSettingsApiTests.cs`

**Interfaces:**
- Consumes: `ILayoutService`、`ISettingsService`、`SimulatorApiKeyOptions`、`AuthPolicies`、`ApiResponse<T>`。
- Produces:
  - `GET /api/v1/layouts/current`（`ViewerOrAbove`）
  - `GET /api/v1/layouts/versions`（`ViewerOrAbove`）
  - `GET /api/v1/layouts/versions/{version:int}`（`ViewerOrAbove`）
  - `POST /api/v1/layouts/publish`（`AdminOnly`）
  - `POST /api/v1/layouts/rollback/{version:int}`（`AdminOnly`）
  - `GET /api/v1/layouts/simulator`（`AllowAnonymous` + 可选 `X-Simulator-Key` 校验，**返回裸 `SimulatorLayoutExportDto` JSON** 以便模拟器直接反序列化；未发布时返回 404 ProblemDetails）
  - `GET /api/v1/settings/charging-policies`（`ViewerOrAbove`）
  - `PUT /api/v1/settings/charging-policy`（`AdminOnly`）
  - `PUT /api/v1/settings/charging-policies/{deviceId}`（`AdminOnly`）
  - `GET /api/v1/settings/simulation`（`ViewerOrAbove`）
  - `PUT /api/v1/settings/simulation`（`AdminOnly`）

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemoWebApi.Tests/LayoutsAndSettingsApiTests.cs`，覆盖：
1. 权限矩阵：`Operator` 调用 `POST /api/v1/layouts/publish` 与 `PUT /api/v1/settings/simulation` 返回 403；`Admin` 返回 200。
2. `Admin` 发布有效 3×4×2 布局后：
   - `GET /api/v1/layouts/current` 返回 `CurrentVersionNumber == 1`；
   - `GET /api/v1/layouts/simulator` 匿名访问返回 200 且反序列化为完整布局 JSON（`version == 1`、`devices`、`grid.cells`、`simulation`）；
   - 当配置 `SimulatorAuth:ApiKey = "sim-secret"` 时，无头返回 401，携带 `X-Simulator-Key: sim-secret` 返回 200。
3. 发布非法布局（如连通不对称）返回 400 ProblemDetails；存在库内容器时再次发布返回 409 ProblemDetails。
4. `PUT /api/v1/settings/charging-policy` 更新 `TargetChargeLevel = 85` 后，`GET /api/v1/settings/simulation` 与 `GET /api/v1/layouts/simulator` 均同步返回 `85`。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter LayoutsAndSettingsApiTests
```
Expected: 测试失败（404，尚无 `LayoutsController` 与 `SettingsController`）。

- [x] **Step 3: 实现 `LayoutsController` 与 `SettingsController`**

1. 创建 `src/WcsDemoWebApi/Controllers/LayoutsController.cs`：

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using WcsDemo.Wms.Services;
using WcsDemoWebApi.Auth;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Controllers;

[ApiController]
[Route("api/v1/layouts")]
public sealed class LayoutsController(
    ILayoutService layoutService,
    IOptions<SimulatorApiKeyOptions> simulatorKeyOptions) : ControllerBase
{
    [HttpGet("current")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> GetCurrent(
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.GetCurrentLayoutAsync(cancellationToken)
            ?? throw new KeyNotFoundException("仓库尚未发布有效布局");
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout));
    }

    [HttpGet("versions")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LayoutVersionSummary>>>> ListVersions(
        CancellationToken cancellationToken)
    {
        var versions = await layoutService.ListVersionsAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<LayoutVersionSummary>>.Ok(versions));
    }

    [HttpGet("versions/{version:int}")]
    [Authorize(Policy = AuthPolicies.ViewerOrAbove)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> GetVersion(
        int version,
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.GetVersionAsync(version, cancellationToken)
            ?? throw new KeyNotFoundException($"布局版本 {version} 不存在");
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout));
    }

    [HttpPost("publish")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> Publish(
        [FromBody] LayoutDraft request,
        CancellationToken cancellationToken)
    {
        var published = await layoutService.PublishAsync(
            request, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<PublishedLayoutView>.Ok(published, "布局发布成功"));
    }

    [HttpPost("rollback/{version:int}")]
    [Authorize(Policy = AuthPolicies.AdminOnly)]
    public async Task<ActionResult<ApiResponse<PublishedLayoutView>>> Rollback(
        int version,
        CancellationToken cancellationToken)
    {
        var layout = await layoutService.RollbackAsync(
            version, User.Identity?.Name, cancellationToken);
        return Ok(ApiResponse<PublishedLayoutView>.Ok(layout, $"已回滚至版本 {version}"));
    }

    /// <summary>供 DeviceSimulator ApiLayoutSource 轮询拉取的裸 JSON 契约接口。</summary>
    [HttpGet("simulator")]
    [AllowAnonymous]
    public async Task<ActionResult<SimulatorLayoutExportDto>> ExportForSimulator(
        CancellationToken cancellationToken)
    {
        var expectedKey = simulatorKeyOptions.Value.ApiKey;
        if (!string.IsNullOrWhiteSpace(expectedKey))
        {
            if (!Request.Headers.TryGetValue("X-Simulator-Key", out var provided)
                || !string.Equals(provided.ToString(), expectedKey, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("模拟器访问密钥无效或缺失");
            }
        }

        var export = await layoutService.ExportForSimulatorAsync(cancellationToken)
            ?? throw new KeyNotFoundException("仓库尚未发布有效布局");
        return Ok(export);
    }
}
```

2. 创建 `src/WcsDemoWebApi/Controllers/SettingsController.cs`：
- 提供 `UpdateChargingPolicyRequest`（`LowBatteryThreshold`, `CriticalBatteryThreshold`, `TargetChargeLevel`, `AllowChargeDuringTask`, `ChargeTaskPriority`）与 `UpdateSimulationSettingRequest`（对应 `SimulationSetting` 全部 13 个参数）。
- 所有修改接口标注 `[Authorize(Policy = AuthPolicies.AdminOnly)]`，读取接口标注 `[Authorize(Policy = AuthPolicies.ViewerOrAbove)]`，传入 `User.Identity?.Name` 用于操作审计。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter LayoutsAndSettingsApiTests
```
Expected: `LayoutsAndSettingsApiTests` 全部通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemoWebApi tests/WcsDemoWebApi.Tests
git commit -m "feat: 实现布局发布回滚与仿真充电策略 API 控制器"
```

---

### Task 10: WebApi WMS 业务与任务只读控制器

**Files:**
- Create: `src/WcsDemoWebApi/Controllers/ItemsController.cs`
- Create: `src/WcsDemoWebApi/Controllers/LocationsController.cs`
- Create: `src/WcsDemoWebApi/Controllers/InventoryController.cs`
- Create: `src/WcsDemoWebApi/Controllers/InboundOrdersController.cs`
- Create: `src/WcsDemoWebApi/Controllers/OutboundOrdersController.cs`
- Create: `src/WcsDemoWebApi/Controllers/MoveOrdersController.cs`
- Create: `src/WcsDemoWebApi/Controllers/TasksController.cs`
- Create: `tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs`

**Interfaces:**
- Consumes: `IItemService`、`ILocationService`、`IInventoryService`、`IInboundService`、`IOutboundService`、`IRelocationService`、`ITransferTaskRepository`、`ITaskStepRepository`、`ITaskEventRepository`、`AuthPolicies`、`ApiResponse<T>`。
- Produces:
  - `/api/v1/items`（`GET`, `POST`, `GET /{id}`, `PUT /{id}`）
  - `/api/v1/locations`（`GET`, `GET /{id}`, `POST /{id}/enable`, `POST /{id}/disable`）
  - `/api/v1/inventory/containers`（`GET`, `GET /{id}`）、`/api/v1/inventory/transactions`（`GET`）
  - `/api/v1/inbound-orders`（`GET`, `POST`, `GET /{orderNo}`, `POST /{orderNo}/receive`, `POST /{orderNo}/cancel`）
  - `/api/v1/outbound-orders`（`GET`, `POST`, `GET /{orderNo}`, `POST /{orderNo}/allocate`, `POST /{orderNo}/pick`, `POST /{orderNo}/cancel`）
  - `/api/v1/move-orders`（`GET`, `POST`, `GET /{orderNo}`）
  - `/api/v1/tasks`（`GET`, `GET /{taskNo}`, `GET /{id}/steps`, `GET /{id}/events`）

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemoWebApi.Tests/WmsWorkflowApiTests.cs`，走真实 HTTP 端到端链路验证：
1. `Admin` 发布布局 → 创建 `Operator` 与 `Viewer` 账号并登录。
2. `Viewer` 尝试创建物料返回 403；`Operator` 创建物料 → 创建并收货入库单 → 查询 `/api/v1/tasks` 见到 `Inbound` `Queued` 任务 → 查询库位状态为 `Locked`。
3. 在测试内部获取 scoped `ITaskCompletionCallback`（模拟阶段 5 引擎回调）将任务推进至完成并回调 `OnTaskCompletedAsync` → 通过 HTTP 查询 `/api/v1/inventory/containers` 确认容器在库、`/api/v1/inbound-orders/{orderNo}` 状态为 `Completed`、`/api/v1/inventory/transactions` 有 `Inbound` 流水。
4. `Operator` 发起移库单 `POST /api/v1/move-orders` → 完成后容器移至新库位。
5. `Operator` 创建出库单 → 分配 → 开始拣货 → 模拟任务完成回调 → 查询 `/api/v1/outbound-orders/{orderNo}` 状态 `Completed`、库位变 `Free`。
6. 在库位被占用时禁用库位返回 400 ProblemDetails；查询不存在订单号返回 404 ProblemDetails。

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj --filter WmsWorkflowApiTests
```
Expected: 测试失败（404，尚未创建业务控制器）。

- [x] **Step 3: 实现 7 个 WMS 与任务只读控制器**

逐一创建控制器文件，统一约定：
- 查询接口使用 `[Authorize(Policy = AuthPolicies.ViewerOrAbove)]`；写操作（创建/编辑/启停/收货/分配/拣货/移库/取消）使用 `[Authorize(Policy = AuthPolicies.OperatorOrAbove)]`。
- `InboundOrdersController` / `OutboundOrdersController` 返回明确的订单 DTO（含 `OrderNo`, `Status`, `CreatedAt`, `Lines`），`MoveOrdersController` 返回移库单 DTO（含 `OrderNo`, `Status`, `ParentTaskId`, `CreatedAt`, `Lines`）。
- `TasksController` 提供：
  - `GET /api/v1/tasks?status=&type=&take=200`（调用 `ITransferTaskRepository.ListAllAsync`）
  - `GET /api/v1/tasks/{taskNo}`（不存在抛 `KeyNotFoundException`）
  - `GET /api/v1/tasks/{id:long}/steps`（校验任务存在后查 `ITaskStepRepository.ListByTaskAsync`）
  - `GET /api/v1/tasks/{id:long}/events`（校验任务存在后查 `ITaskEventRepository.ListByTaskAsync`）

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemoWebApi.Tests/WcsDemoWebApi.Tests.csproj
```
Expected: `WcsDemoWebApi.Tests` 全部测试通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemoWebApi tests/WcsDemoWebApi.Tests
git commit -m "feat: 实现 WMS 业务与 WCS 任务只读 REST API 控制器"
```

---

### Task 11: 设备模拟器 `ApiLayoutSource` 接入、校验下沉与热重载增强

**Files:**
- Modify: `src/WcsDemo.DeviceSimulator/Layout/DeviceSpec.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Layout/FileLayoutSource.cs`
- Modify: `src/WcsDemo.DeviceSimulator/Devices/DeviceFactory.cs`
- Create: `src/WcsDemo.DeviceSimulator/Layout/ApiLayoutSource.cs`
- Modify: `src/WcsDemo.DeviceSimulator/SimulatorOptions.cs`
- Modify: `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`
- Modify: `src/WcsDemo.DeviceSimulator/SimulatorServiceCollectionExtensions.cs`
- Modify: `src/WcsDemo.DeviceSimulator/appsettings.json`
- Create: `tests/WcsDemo.DeviceSimulator.Tests/ApiLayoutSourceTests.cs`

**Interfaces:**
- Consumes: `WcsDemoWebApi` `GET /api/v1/layouts/simulator` 契约格式（`SimulatorLayoutExportDto`）。
- Produces:
  - `DeviceSpec`：`[property: JsonRequired] string DeviceId`、`[property: JsonRequired] DeviceType DeviceType`、`[property: JsonRequired] int Port`（缺失字段在 JSON 反序列化时显式抛 `JsonException`，不再静默默认 `Shuttle`）。
  - `LayoutValidator.NormalizeAndValidate(SimulatorLayout layout)`：统一将 `ChargingStations`、`Simulation`、`Simulation.FaultInjection` 的 `null` 归一化下沉到 `LayoutValidator`（`FileLayoutSource`、`ApiLayoutSource` 与 `DeviceFactory` 共用）。
  - `ApiLayoutSource(HttpClient httpClient, string endpointUrl, string? apiKey = null) : ILayoutSource`（404 返回 `null`；401/5xx 抛 `HttpRequestException`；合法 200 反序列化并调用 `NormalizeAndValidate`）。
  - `LayoutSourceOptions` 新增 `EndpointUrl` 与 `ApiKey`，支持 `Type = "File" | "Api"`。
  - `SimulatorHostedService`：
    - 启动等待首次布局（`Api` 模式下若 WebApi 尚未发布返回 `null` 或暂时不可达，按 `LayoutPollIntervalSeconds` 重试直至拿到首个布局或取消）；
    - `TryReloadLayoutAsync` 捕获 `HttpRequestException` / `TaskCanceledException` 保留当前布局并打警告；
    - 布局版本号或 `SimulationParameters` 变化均触发热重载（不仅比较 `_layoutVersion`，还比较 `_currentLayout.Simulation != layout.Simulation`）。

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.DeviceSimulator.Tests/ApiLayoutSourceTests.cs`：

```csharp
using System.Net;
using System.Text;
using System.Text.Json;
using WcsDemo.Contracts.Devices;
using WcsDemo.DeviceSimulator.Layout;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class ApiLayoutSourceTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(handler(request));
        }
    }

    [Fact]
    public async Task LoadAsync_ValidApiResponse_ReturnsNormalizedAndValidatedLayout()
    {
        const string json = """
            {
              "version": 2,
              "warehouse": { "rows": 2, "columns": 5, "layers": 1 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "deviceType": "Shuttle", "port": 5101, "row": 1, "column": 1, "layer": 1, "initialBattery": 85 },
                { "deviceId": "LIFT-01", "deviceType": "Lift", "port": 5301, "row": 1, "column": 5, "layer": 1 }
              ],
              "chargingStations": null,
              "simulation": null
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        var client = new HttpClient(handler);
        var source = new ApiLayoutSource(client, "http://localhost:5000/api/v1/layouts/simulator", "sim-key");

        var layout = await source.LoadAsync();

        Assert.NotNull(layout);
        Assert.Equal(2, layout!.Version);
        Assert.NotNull(layout.GridMap);
        Assert.NotNull(layout.ChargingStations);
        Assert.NotNull(layout.Simulation);
        Assert.NotNull(layout.Simulation.FaultInjection);
        Assert.True(handler.LastRequest!.Headers.TryGetValues("X-Simulator-Key", out var keys));
        Assert.Equal("sim-key", keys!.Single());
    }

    [Fact]
    public async Task LoadAsync_NotFound_ReturnsNull()
    {
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var source = new ApiLayoutSource(new HttpClient(handler), "http://localhost:5000/api/v1/layouts/simulator");

        var layout = await source.LoadAsync();

        Assert.Null(layout);
    }

    [Fact]
    public async Task LoadAsync_MissingDeviceType_ThrowsJsonException()
    {
        const string json = """
            {
              "version": 1,
              "warehouse": { "rows": 1, "columns": 3, "layers": 1 },
              "devices": [
                { "deviceId": "SHUTTLE-01", "port": 5101 }
              ],
              "chargingStations": []
            }
            """;

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        var source = new ApiLayoutSource(new HttpClient(handler), "http://localhost:5000/api/v1/layouts/simulator");

        await Assert.ThrowsAsync<JsonException>(() => source.LoadAsync());
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run:
```powershell
dotnet test tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj --filter ApiLayoutSourceTests
```
Expected: 编译失败，缺少 `ApiLayoutSource`。

- [x] **Step 3: 实现校验下沉、`ApiLayoutSource` 与热重载增强**

1. 修改 `src/WcsDemo.DeviceSimulator/Layout/DeviceSpec.cs`：

```csharp
using System.Text.Json.Serialization;
using WcsDemo.Contracts.Devices;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>布局中的单个设备定义。</summary>
public sealed record DeviceSpec(
    [property: JsonRequired] string DeviceId,
    [property: JsonRequired] DeviceType DeviceType,
    [property: JsonRequired] int Port,
    int Row = 1,
    int Column = 1,
    int Layer = 1,
    double InitialBattery = 100);
```

（注意：若已有 `FileLayoutSourceTests` 或其他代码在 JSON 中省略了这 3 个字段，检查现有测试确认所有 JSON 均已包含 `deviceId`、`deviceType`、`port`。）

2. 修改 `src/WcsDemo.DeviceSimulator/Layout/LayoutValidator.cs`：新增 `NormalizeAndValidate(SimulatorLayout layout)` 静态方法，将 `FileLayoutSource` 原有的 `ChargingStations` / `Simulation` / `FaultInjection` 空值归一化逻辑下沉至此，并构建赋值 `GridMap` 返回新 `SimulatorLayout`；`FileLayoutSource`、`ApiLayoutSource` 与 `DeviceFactory.Create` 统一调用。

3. 创建 `src/WcsDemo.DeviceSimulator/Layout/ApiLayoutSource.cs`：

```csharp
using System.Net;
using System.Text.Json;

namespace WcsDemo.DeviceSimulator.Layout;

/// <summary>从 WebApi /api/v1/layouts/simulator 轮询拉取布局与仿真参数。</summary>
public sealed class ApiLayoutSource(
    HttpClient httpClient,
    string endpointUrl,
    string? apiKey = null) : ILayoutSource
{
    public async Task<SimulatorLayout?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new InvalidOperationException("Api 布局来源未配置 EndpointUrl");

        using var request = new HttpRequestMessage(HttpMethod.Get, endpointUrl);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("X-Simulator-Key", apiKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var layout = await JsonSerializer.DeserializeAsync<SimulatorLayout>(
            stream, LayoutJson.Options, cancellationToken);
        if (layout is null)
            throw new InvalidDataException("API 返回的布局内容为空");

        return LayoutValidator.NormalizeAndValidate(layout);
    }
}
```

4. 修改 `SimulatorOptions.cs` 与 `SimulatorServiceCollectionExtensions.cs`：
- `LayoutSourceOptions` 增加 `EndpointUrl`（默认 `"http://localhost:5000/api/v1/layouts/simulator"`）与 `ApiKey`（可空）。
- `SimulatorServiceCollectionExtensions.AddDeviceSimulator` 根据 `options.Layout.Type`（不区分大小写 `"Api"` vs `"File"`）注入对应 `ILayoutSource`（`Api` 模式使用 `new HttpClient { Timeout = TimeSpan.FromSeconds(5) }` 或 `AddHttpClient`）。

5. 修改 `src/WcsDemo.DeviceSimulator/SimulatorHostedService.cs`：
- 启动加载逻辑：若 `_layoutSource.LoadAsync` 返回 `null` 或抛出 `HttpRequestException`（如 API 尚未启动或仓库尚未发布首个布局），每 `LayoutPollIntervalSeconds` 重试等待直至拿到有效布局；`File` 模式仍保留清晰日志提示。
- `TryReloadLayoutAsync` 捕获 `HttpRequestException` / `TaskCanceledException`（`!stoppingToken.IsCancellationRequested`）；且判断变化条件改为 `layout.Version != _layoutVersion || _currentLayout?.Simulation != layout.Simulation`，确保后台仅修改仿真/充电参数时也能自动热重载（或要求 `SettingsService` 也可同时刷新，这里模拟器双重保险：即使版本号未递增，参数变更同样触发热重载）。

- [x] **Step 4: 运行测试确认通过**

Run（`BypassSandbox: true`）:
```powershell
dotnet test tests/WcsDemo.DeviceSimulator.Tests/WcsDemo.DeviceSimulator.Tests.csproj
```
Expected: `DeviceSimulator.Tests` 全部测试通过。

- [x] **Step 5: 提交**

```powershell
git add src/WcsDemo.DeviceSimulator tests/WcsDemo.DeviceSimulator.Tests
git commit -m "feat: 实现设备模拟器 ApiLayoutSource 接入与校验下沉"
```

---

## 阶段终审与自检清单

### 1. 规格覆盖与技术债核对
- **Spec 4.1（WMS 模块）**：`InboundService`、`OutboundService`、`InventoryService`、`LocationService`、`RelocationService`、`ILocationAllocationStrategy`、`DefaultLocationAllocationStrategy` → Tasks 5, 6, 7。
- **Spec 4.3（WMS/WCS 解耦）**：`ITaskCompletionCallback` + `WmsTaskCompletionCallback`，由 WebApi 组装 → Tasks 1, 6, 7, 8。
- **Spec 5.8.6 & 7.3（载货可达性与清障/LIFO 恢复）**：`WmsGridGraph` + `ReachabilityService`（0-1 BFS + 纯内存预规划）+ `RelocationService` + `WmsTaskCompletionCallback` → Tasks 3, 6。
- **Spec 6.1 & 6.3（布局发布、回滚、仿真/充电配置）**：`WmsLayoutValidator`、`LayoutService`、`SettingsService`、`LayoutsController`、`SettingsController`、`ApiLayoutSource` → Tasks 4, 9, 11。
- **Spec 9（JWT、RBAC、统一包装、ProblemDetails、Serilog、`/health`、OpenAPI）**：Task 8。
- **阶段 3 / 3.5 延后技术债消化**：Identity 表（Task 2）、`SimulationSettings` & `TargetChargeLevel` 同步（Tasks 4, 9）、`ApiLayoutSource` 与 `DeviceSpec` 校验下沉（Task 11）、布局仓储补齐与区分 `GetCurrentVersionAsync` / `GetLatestVersionAsync`（Tasks 1, 2, 4）、领域长度守卫与整托校验（Tasks 1, 7）。

### 2. 全量构建、迁移与测试验证命令（最终收尾执行）

```powershell
# 1. 全量编译（沙箱内可加 -p:UseSharedCompilation=false -m:1）
dotnet build WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1

# 2. 检查无未生成迁移的模型漂移（先完成 build 再 --no-build）
if ($LASTEXITCODE -eq 0) {
    dotnet ef migrations has-pending-model-changes --project src/WcsDemo.Infrastructure --startup-project src/WcsDemoWebApi --no-build
}

# 3. 全量单元测试与 WebApi 集成测试（沙箱外执行 BypassSandbox: true）
if ($LASTEXITCODE -eq 0) {
    dotnet test WcsDemoSolution.slnx --no-build
}
```

### 3. 阶段收尾文档同步（全部 Task 审查与测试全绿并合并 `main` 后）
- 更新 `WcsDemoSolution/docs/progress.md`：将阶段 4 状态标为 ✅，记录最终提交哈希、各测试项目通过数量、关键裁决与留待阶段 5/8 的延后项。
- 更新 `CLAUDE.md` 的「当前阶段」节。
