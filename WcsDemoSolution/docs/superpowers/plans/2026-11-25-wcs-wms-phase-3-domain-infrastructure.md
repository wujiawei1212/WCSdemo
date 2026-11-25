# 阶段 3：Domain + Infrastructure + 数据库迁移实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 建立零依赖的领域模型（库位、容器暂存、移库/入出库单据、WCS 任务与步骤、网格布局快照、仿真设置）与 EF Core 基础设施（MySQL 8 + Pomelo、仓储实现、初始迁移），为阶段 4（WMS API）与阶段 5（WCS 引擎）提供数据与领域基础。

**Architecture:** `WcsDemo.Domain` 只含实体、枚举、领域状态迁移方法与仓储接口，零包依赖；`WcsDemo.Infrastructure` 依赖 Domain，提供 `WcsDbContext`、逐实体 EF 配置、仓储实现、设计时工厂与 DI 扩展。领域规则（状态机、暂存/恢复、父子任务）在实体方法中强制，违反时抛 `DomainException`；数据库只做持久化，不承载业务规则。

**Tech Stack:** .NET 10、EF Core 9.0.23、Pomelo.EntityFrameworkCore.MySql 9.0.0、MySQL 8、xUnit、EF Core InMemory（仅仓储单测）、dotnet-ef 9.0.23（本地工具）。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 3、4.1–4.3、6.3、7.3–7.5、11）

## Global Constraints

- 目标框架 `net10.0`；`WcsDemo.Domain` 零包依赖、零项目依赖；依赖只指向内侧：`Infrastructure → Domain`、`Wms → Domain`、`Wcs → Domain + Contracts`、`WebApi → Wms + Wcs + Infrastructure`。
- **版本裁决（Spec 12 风险预案）**：Pomelo 当前最高 `9.0.0`，只支持 EF Core 9；库使用 `Microsoft.EntityFrameworkCore` / `Microsoft.EntityFrameworkCore.Design` **9.0.23** 与 `Pomelo.EntityFrameworkCore.MySql` **9.0.0**，在 `net10.0` 上运行。Pomelo 支持 EF Core 10 后再升级。
- 数据库：MySQL 8；枚举一律以字符串存储（`HasConversion<string>()`），长度 `varchar(32)`；JSON 字段用 `longtext`；时间用 UTC `DateTime` 映射 `datetime(6)`。
- 主键：所有聚合实体用 `long` 自增主键（基类 `Entity.Id`）；业务号（单号/任务号）为唯一字符串，最长 32。`DeviceStateSnapshot` 用设备号字符串作主键。
- 状态迁移只允许经由实体方法；非法迁移抛 `WcsDemo.Domain.Common.DomainException`。实体属性对外只读（`private set`），EF 通过私有无参构造函数与私有 setter 物化。
- 删除行为：领域内聚合子表用 `Cascade`；引用主数据/父任务用 `Restrict`；不启用级联删除跨聚合。
- 并发控制：本阶段不加行版本/乐观锁（演示规模，阶段 5 为单调度循环）；记为技术债。
- 布局数据模型裁决：**不单列 `Hoists` 表**。提升机由 `DeviceInstances`（`Kind = Lift`，坐标即井道位置）+ `GridCells`（`HoistAccess`）表达，避免同一设备两处主数据；若后续需要轿厢参数再扩展。
- 认证/Identity 表延后到阶段 4；本阶段只建 `OperationLogs`。
- 文档与代码注释使用中文；提交信息使用中文；日期格式 `YYYY年MM月DD日`。
- 测试分层：领域状态机用纯单测；仓储用 EF Core InMemory；MySQL 真实集成测试延后到阶段 8（Docker），本阶段不依赖本机 MySQL。

## 本阶段范围与延后项

- 纳入：`Items`、`Locations`、`Containers`（含清障暂存字段）、`InboundOrders/Lines`、`OutboundOrders/Lines`、`MoveOrders/Lines`、`InventoryTransactions`、`TransferTasks`、`TaskSteps`、`TaskEvents`、`DeviceStateSnapshots`、`Warehouses`、`LayoutVersions`、`GridCells`、`DeviceInstances`、`ChargingStations`、`BufferPositions`、`ChargingPolicies`、`SimulationSettings`、`OperationLogs`（共 23 张表）。
- 延后：ASP.NET Core Identity 表（阶段 4）、真实 MySQL 集成测试与 Docker（阶段 8）、行版本并发控制（阶段 5 评估）、每车充电策略覆写（阶段 4 设备管理页）。

---

## 文件结构

**修改**
- `WcsDemoSolution.slnx` — 增加两个测试项目
- `src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj` — EF/Pomelo/Design/DI 包
- `src/WcsDemoWebApi/WcsDemoWebApi.csproj` — 无需改（已引用 Infrastructure）
- `src/WcsDemoWebApi/Program.cs` — 注册 Infrastructure
- `src/WcsDemoWebApi/appsettings.json` — 连接串
- `.config/dotnet-tools.json` — 本地 dotnet-ef 工具清单（仓库根）

**新增（Domain）**
- `src/WcsDemo.Domain/Common/Entity.cs`
- `src/WcsDemo.Domain/Common/DomainException.cs`
- `src/WcsDemo.Domain/Common/IUnitOfWork.cs`
- `src/WcsDemo.Domain/Wms/LocationStatus.cs`、`Location.cs`
- `src/WcsDemo.Domain/Wms/Item.cs`
- `src/WcsDemo.Domain/Wms/ContainerStatus.cs`、`Container.cs`
- `src/WcsDemo.Domain/Wms/MoveOrderStatus.cs`、`MoveOrder.cs`、`MoveOrderLine.cs`
- `src/WcsDemo.Domain/Wms/InventoryTransactionType.cs`、`InventoryTransaction.cs`
- `src/WcsDemo.Domain/Wms/InboundOrderStatus.cs`、`InboundOrder.cs`、`InboundOrderLine.cs`
- `src/WcsDemo.Domain/Wms/OutboundOrderStatus.cs`、`OutboundOrder.cs`、`OutboundOrderLine.cs`
- `src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`
- `src/WcsDemo.Domain/Wms/Repositories/MoveOrderRepository.cs`（接口 `IMoveOrderRepository`）
- `src/WcsDemo.Domain/Wms/Repositories/OrderRepositories.cs`
- `src/WcsDemo.Domain/Wcs/TransferTaskType.cs`、`TransferTaskStatus.cs`、`TaskStepStatus.cs`、`TaskEventType.cs`、`DeviceRunState.cs`
- `src/WcsDemo.Domain/Wcs/TransferTask.cs`、`TaskStep.cs`、`TaskEvent.cs`、`DeviceStateSnapshot.cs`
- `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`、`DeviceStateSnapshotRepository.cs`
- `src/WcsDemo.Domain/Layout/DeviceKind.cs`、`GridCellKind.cs`、`GridDirection.cs`、`ChargingPriority.cs`
- `src/WcsDemo.Domain/Layout/Warehouse.cs`、`LayoutVersion.cs`、`GridCell.cs`、`DeviceInstance.cs`
- `src/WcsDemo.Domain/Layout/ChargingStation.cs`、`BufferPosition.cs`、`ChargingPolicy.cs`、`SimulationSetting.cs`
- `src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs`
- `src/WcsDemo.Domain/System/OperationLog.cs`、`System/Repositories/IOperationLogRepository.cs`

**新增（Infrastructure）**
- `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs`
- `src/WcsDemo.Infrastructure/Persistence/WcsDbContextFactory.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/DbTypes.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/MoveOrderConfiguration.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/OrderConfigurations.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/TaskConfigurations.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/DeviceStateSnapshotConfiguration.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/LayoutConfigurations.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs`
- `src/WcsDemo.Infrastructure/Persistence/Configurations/OperationLogConfiguration.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/InventoryRepositories.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/MoveOrderRepository.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/OrderRepositories.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/DeviceStateSnapshotRepository.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs`
- `src/WcsDemo.Infrastructure/Persistence/Repositories/OperationLogRepository.cs`
- `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
- `src/WcsDemo.Infrastructure/Persistence/Migrations/*`（由 `dotnet ef` 生成）

**新增（测试）**
- `tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj` 与 6 个测试文件
- `tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj`、`TestDbContexts.cs` 与 6 个测试文件

---

### Task 1: 领域基础与库位状态机

**Files:**
- Create: `src/WcsDemo.Domain/Common/Entity.cs`
- Create: `src/WcsDemo.Domain/Common/DomainException.cs`
- Create: `src/WcsDemo.Domain/Wms/LocationStatus.cs`
- Create: `src/WcsDemo.Domain/Wms/Location.cs`
- Create: `src/WcsDemo.Domain/System/OperationLog.cs`
- Create: `tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj`
- Create: `tests/WcsDemo.Domain.Tests/LocationTests.cs`
- Create: `tests/WcsDemo.Domain.Tests/OperationLogTests.cs`
- Modify: `WcsDemoSolution.slnx`

**Interfaces:**
- Produces: `Entity`（`long Id { get; protected set; }`）、`DomainException(string message)`、`LocationStatus { Free, Occupied, Locked, Disabled }`、`Location(string code, int row, int column, int layer)` 与 `Lock/Occupy/Release/Disable/Enable`、`OperationLog(string category, string message, string? userName = null)`。后续任务全部继承 `Entity`（`DeviceStateSnapshot` 除外）。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj`：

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
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\WcsDemo.Domain\WcsDemo.Domain.csproj" />
  </ItemGroup>

</Project>
```

创建 `tests/WcsDemo.Domain.Tests/LocationTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class LocationTests
{
    [Fact]
    public void Constructor_CreatesFreeLocation()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Equal("R1-C01-L1", location.Code);
        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Fact]
    public void Lock_ThenOccupy_EndsOccupied()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        location.Lock();
        location.Occupy();

        Assert.Equal(LocationStatus.Occupied, location.Status);
    }

    [Fact]
    public void Occupy_WhenDisabled_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Disable();

        Assert.Throws<DomainException>(() => location.Occupy());
    }

    [Fact]
    public void Release_FromOccupied_BecomesFree()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);
        location.Occupy();

        location.Release();

        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Fact]
    public void Release_FromFree_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Throws<DomainException>(() => location.Release());
    }

    [Fact]
    public void Enable_FromFree_Throws()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        Assert.Throws<DomainException>(() => location.Enable());
    }

    [Fact]
    public void Disable_ThenEnable_ReturnsToFree()
    {
        var location = new Location("R1-C01-L1", 1, 1, 1);

        location.Disable();
        location.Enable();

        Assert.Equal(LocationStatus.Free, location.Status);
    }

    [Theory]
    [InlineData("", 1, 1, 1)]
    [InlineData("  ", 1, 1, 1)]
    [InlineData("R1-C01-L1", 0, 1, 1)]
    [InlineData("R1-C01-L1", 1, 0, 1)]
    [InlineData("R1-C01-L1", 1, 1, 0)]
    public void Constructor_InvalidArguments_Throws(string code, int row, int column, int layer)
    {
        Assert.Throws<DomainException>(() => new Location(code, row, column, layer));
    }
}
```

创建 `tests/WcsDemo.Domain.Tests/OperationLogTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.System;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class OperationLogTests
{
    [Fact]
    public void Constructor_KeepsFields()
    {
        var log = new OperationLog("Clearance", "清障完成", "admin");

        Assert.Equal("Clearance", log.Category);
        Assert.Equal("清障完成", log.Message);
        Assert.Equal("admin", log.UserName);
        Assert.Equal(DateTimeKind.Utc, log.OccurredAt.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_InvalidCategory_Throws(string category)
    {
        Assert.Throws<DomainException>(() => new OperationLog(category, "消息"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_InvalidMessage_Throws(string message)
    {
        Assert.Throws<DomainException>(() => new OperationLog("Clearance", message));
    }
}
```

在 `WcsDemoSolution.slnx` 的 `tests` 节点中增加一行（放在 Contracts.Tests 之后）：

```xml
  <Project Path="tests/WcsDemo.Domain.Tests/WcsDemo.Domain.Tests.csproj" />
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter LocationTests`
Expected: 编译失败（`WcsDemo.Domain.Common`、`WcsDemo.Domain.Wms`、`Location` 不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Common/Entity.cs`：

```csharp
namespace WcsDemo.Domain.Common;

/// <summary>领域实体基类：统一的自增主键。</summary>
public abstract class Entity
{
    public long Id { get; protected set; }
}
```

`src/WcsDemo.Domain/Common/DomainException.cs`：

```csharp
namespace WcsDemo.Domain.Common;

/// <summary>违反领域规则时抛出。</summary>
public sealed class DomainException(string message) : Exception(message);
```

`src/WcsDemo.Domain/Wms/LocationStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>库位状态：空闲/占用/锁定/禁用。</summary>
public enum LocationStatus
{
    Free,
    Occupied,
    Locked,
    Disabled,
}
```

`src/WcsDemo.Domain/Wms/Location.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>仓库库位。状态迁移必须经由本类方法。</summary>
public sealed class Location : Entity
{
    private Location()
    {
    }

    public Location(string code, int row, int column, int layer)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("库位编码不能为空");
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("库位坐标必须从 1 开始");

        Code = code;
        Row = row;
        Column = column;
        Layer = layer;
    }

    public string Code { get; private set; } = null!;

    public int Row { get; private set; }

    public int Column { get; private set; }

    public int Layer { get; private set; }

    public LocationStatus Status { get; private set; } = LocationStatus.Free;

    /// <summary>分配锁位：仅空闲库位可锁定。</summary>
    public void Lock()
    {
        Require(LocationStatus.Free, "锁定");
        Status = LocationStatus.Locked;
    }

    /// <summary>放置容器：空闲或已锁定的库位可占用。</summary>
    public void Occupy()
    {
        if (Status is not (LocationStatus.Free or LocationStatus.Locked))
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能占用");
        Status = LocationStatus.Occupied;
    }

    /// <summary>释放库位：占用或已锁定的库位可释放。</summary>
    public void Release()
    {
        if (Status is not (LocationStatus.Occupied or LocationStatus.Locked))
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能释放");
        Status = LocationStatus.Free;
    }

    /// <summary>禁用库位：仅空闲库位可禁用。</summary>
    public void Disable()
    {
        Require(LocationStatus.Free, "禁用");
        Status = LocationStatus.Disabled;
    }

    /// <summary>启用库位：仅禁用的库位可启用。</summary>
    public void Enable()
    {
        Require(LocationStatus.Disabled, "启用");
        Status = LocationStatus.Free;
    }

    private void Require(LocationStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"库位 {Code} 当前状态 {Status} 不能{action}");
    }
}
```

`src/WcsDemo.Domain/System/OperationLog.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.System;

/// <summary>操作日志（审计）。</summary>
public sealed class OperationLog : Entity
{
    private OperationLog()
    {
    }

    public OperationLog(string category, string message, string? userName = null)
    {
        if (string.IsNullOrWhiteSpace(category))
            throw new DomainException("操作日志分类不能为空");
        if (string.IsNullOrWhiteSpace(message))
            throw new DomainException("操作日志内容不能为空");

        Category = category;
        Message = message;
        UserName = userName;
        OccurredAt = DateTime.UtcNow;
    }

    public string Category { get; private set; } = null!;

    public string Message { get; private set; } = null!;

    public string? UserName { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（16 个用例）。

- [ ] **Step 5: 提交**

```bash
git add WcsDemoSolution.slnx src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加领域实体基类、库位与操作日志模型"
```

---

### Task 2: 物料与容器暂存状态机

**Files:**
- Create: `src/WcsDemo.Domain/Wms/Item.cs`
- Create: `src/WcsDemo.Domain/Wms/ContainerStatus.cs`
- Create: `src/WcsDemo.Domain/Wms/Container.cs`
- Create: `tests/WcsDemo.Domain.Tests/ContainerTests.cs`

**Interfaces:**
- Consumes: `Entity`、`DomainException`。
- Produces: `Item(string sku, string name, string? specification = null)`；`ContainerStatus { InStock, Staged, InTransit, Outbound }`；`Container(string barcode, long itemId, int quantity, long locationId)` 与 `MoveTo(long)/StageTo(long bufferLocationId, long originalLocationId, long parentTaskId)/RestoreTo(long)/Ship()`；属性 `LocationId/StagingLocationId/OriginalLocationId/StagedByTaskId`。阶段 4 清障编排与阶段 5 恢复任务依赖这些字段。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Domain.Tests/ContainerTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class ContainerTests
{
    [Fact]
    public void Constructor_StartsInStockAtLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingLocationId);
    }

    [Fact]
    public void StageTo_SetsStagingFieldsAndLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.StageTo(99, 5, 42);

        Assert.Equal(ContainerStatus.Staged, container.Status);
        Assert.Equal(99L, container.LocationId);
        Assert.Equal(99L, container.StagingLocationId);
        Assert.Equal(5L, container.OriginalLocationId);
        Assert.Equal(42L, container.StagedByTaskId);
    }

    [Fact]
    public void RestoreTo_ClearsStagingFields()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        container.RestoreTo(5);

        Assert.Equal(ContainerStatus.InStock, container.Status);
        Assert.Equal(5L, container.LocationId);
        Assert.Null(container.StagingLocationId);
        Assert.Null(container.OriginalLocationId);
        Assert.Null(container.StagedByTaskId);
    }

    [Fact]
    public void StageTo_WhenAlreadyStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.StageTo(98, 5, 43));
    }

    [Fact]
    public void RestoreTo_WhenNotStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        Assert.Throws<DomainException>(() => container.RestoreTo(5));
    }

    [Fact]
    public void MoveTo_ChangesLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.MoveTo(7);

        Assert.Equal(7L, container.LocationId);
    }

    [Fact]
    public void Ship_FromStaged_Throws()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);
        container.StageTo(99, 5, 42);

        Assert.Throws<DomainException>(() => container.Ship());
    }

    [Fact]
    public void Ship_ClearsLocation()
    {
        var container = new Container("TRAY-0001", 1, 10, 5);

        container.Ship();

        Assert.Equal(ContainerStatus.Outbound, container.Status);
        Assert.Null(container.LocationId);
    }

    [Theory]
    [InlineData("", 1, 10, 5)]
    [InlineData("TRAY-0001", 1, 0, 5)]
    [InlineData("TRAY-0001", 1, -1, 5)]
    [InlineData("TRAY-0001", 1, 10, 0)]
    public void Constructor_InvalidArguments_Throws(string barcode, long itemId, int quantity, long locationId)
    {
        Assert.Throws<DomainException>(() => new Container(barcode, itemId, quantity, locationId));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter ContainerTests`
Expected: 编译失败（`Container`、`ContainerStatus` 不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Wms/Item.cs`：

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
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("物料名称不能为空");

        Sku = sku;
        Name = name;
        Specification = specification;
    }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Specification { get; private set; }
}
```

`src/WcsDemo.Domain/Wms/ContainerStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>容器状态：在库/清障暂存/移库途中/已出库。</summary>
public enum ContainerStatus
{
    InStock,
    Staged,
    InTransit,
    Outbound,
}
```

`src/WcsDemo.Domain/Wms/Container.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>容器（托盘/料箱）。清障期间可暂存到缓冲位并记录原位。</summary>
public sealed class Container : Entity
{
    private Container()
    {
    }

    public Container(string barcode, long itemId, int quantity, long locationId)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            throw new DomainException("容器条码不能为空");
        if (itemId < 1)
            throw new DomainException("容器必须关联物料");
        if (quantity <= 0)
            throw new DomainException("容器数量必须大于 0");
        if (locationId < 1)
            throw new DomainException("容器必须位于库位");

        Barcode = barcode;
        ItemId = itemId;
        Quantity = quantity;
        LocationId = locationId;
    }

    public string Barcode { get; private set; } = null!;

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public ContainerStatus Status { get; private set; } = ContainerStatus.InStock;

    /// <summary>当前所在库位；出库后为空。</summary>
    public long? LocationId { get; private set; }

    /// <summary>清障暂存缓冲位；恢复后清空。</summary>
    public long? StagingLocationId { get; private set; }

    /// <summary>清障前的原库位；恢复后清空。</summary>
    public long? OriginalLocationId { get; private set; }

    /// <summary>触发清障的父任务编号；恢复后清空。</summary>
    public long? StagedByTaskId { get; private set; }

    /// <summary>业务移库：更新当前库位。</summary>
    public void MoveTo(long locationId)
    {
        RequireInStock("移动");
        if (locationId < 1)
            throw new DomainException("目标库位无效");
        LocationId = locationId;
    }

    /// <summary>清障移库：货物从原位移入同层缓冲位。</summary>
    public void StageTo(long bufferLocationId, long originalLocationId, long parentTaskId)
    {
        RequireInStock("暂存");
        if (bufferLocationId < 1 || originalLocationId < 1 || parentTaskId < 1)
            throw new DomainException("暂存参数无效");

        Status = ContainerStatus.Staged;
        LocationId = bufferLocationId;
        StagingLocationId = bufferLocationId;
        OriginalLocationId = originalLocationId;
        StagedByTaskId = parentTaskId;
    }

    /// <summary>恢复移库完成：货物回到原库位，关闭暂存记录。</summary>
    public void RestoreTo(long locationId)
    {
        if (Status != ContainerStatus.Staged)
            throw new DomainException($"容器 {Barcode} 未处于暂存状态，不能恢复");
        if (locationId < 1)
            throw new DomainException("恢复库位无效");

        Status = ContainerStatus.InStock;
        LocationId = locationId;
        StagingLocationId = null;
        OriginalLocationId = null;
        StagedByTaskId = null;
    }

    /// <summary>出库完成：容器离开仓库。</summary>
    public void Ship()
    {
        RequireInStock("出库");
        Status = ContainerStatus.Outbound;
        LocationId = null;
    }

    private void RequireInStock(string action)
    {
        if (Status != ContainerStatus.InStock)
            throw new DomainException($"容器 {Barcode} 当前状态 {Status} 不能{action}");
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（11 + 12 = 23 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加物料与容器暂存状态机"
```

---

### Task 3: 移库单与库存流水

**Files:**
- Create: `src/WcsDemo.Domain/Wms/MoveOrderStatus.cs`
- Create: `src/WcsDemo.Domain/Wms/MoveOrder.cs`
- Create: `src/WcsDemo.Domain/Wms/MoveOrderLine.cs`
- Create: `src/WcsDemo.Domain/Wms/InventoryTransactionType.cs`
- Create: `src/WcsDemo.Domain/Wms/InventoryTransaction.cs`
- Create: `tests/WcsDemo.Domain.Tests/MoveOrderTests.cs`
- Create: `tests/WcsDemo.Domain.Tests/InventoryTransactionTests.cs`

**Interfaces:**
- Consumes: `Entity`、`DomainException`。
- Produces: `MoveOrderStatus { Created, Executing, Completed, Failed, Cancelled }`；`MoveOrder(string orderNo, long? parentTaskId = null)` 与 `AddLine(long containerId, long sourceLocationId, long targetLocationId)/Start()/Complete()/Fail()/Cancel()`、`Lines`；`InventoryTransactionType { Inbound, Outbound, Move, Clearance, Restore }`；`InventoryTransaction(InventoryTransactionType type, long itemId, int quantity, long? containerId, long? fromLocationId, long? toLocationId, string? orderNo, DateTime? occurredAt = null)`。阶段 4 移库与清障编排依赖这些类型。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Domain.Tests/MoveOrderTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class MoveOrderTests
{
    [Fact]
    public void AddLine_RequiresCreatedStatus()
    {
        var order = new MoveOrder("MV-0001");
        order.Start();

        Assert.Throws<DomainException>(() => order.AddLine(1, 2, 3));
    }

    [Fact]
    public void AddLine_AppendsLine()
    {
        var order = new MoveOrder("MV-0001");

        var line = order.AddLine(10, 5, 7);

        Assert.Single(order.Lines);
        Assert.Same(line, order.Lines.Single());
        Assert.Equal(10L, line.ContainerId);
        Assert.Equal(5L, line.SourceLocationId);
        Assert.Equal(7L, line.TargetLocationId);
    }

    [Fact]
    public void Start_ThenComplete_Succeeds()
    {
        var order = new MoveOrder("MV-0001");

        order.Start();
        order.Complete();

        Assert.Equal(MoveOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Complete_FromCreated_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.Complete());
    }

    [Fact]
    public void Cancel_FromExecuting_Succeeds()
    {
        var order = new MoveOrder("MV-0001");
        order.Start();

        order.Cancel();

        Assert.Equal(MoveOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Fail_FromCompleted_Throws()
    {
        var order = new MoveOrder("MV-0001");
        order.Start();
        order.Complete();

        Assert.Throws<DomainException>(() => order.Fail());
    }

    [Fact]
    public void ParentTaskId_IsKeptForClearanceOrders()
    {
        var order = new MoveOrder("MV-0002", parentTaskId: 42);

        Assert.Equal(42L, order.ParentTaskId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Constructor_InvalidOrderNo_Throws(string orderNo)
    {
        Assert.Throws<DomainException>(() => new MoveOrder(orderNo));
    }

    [Fact]
    public void AddLine_InvalidIds_Throws()
    {
        var order = new MoveOrder("MV-0001");

        Assert.Throws<DomainException>(() => order.AddLine(0, 5, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 0, 7));
        Assert.Throws<DomainException>(() => order.AddLine(10, 5, 0));
    }
}
```

创建 `tests/WcsDemo.Domain.Tests/InventoryTransactionTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class InventoryTransactionTests
{
    [Fact]
    public void Constructor_KeepsAllFields()
    {
        var occurredAt = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 10, 100, 5, 99, "MV-0001", occurredAt);

        Assert.Equal(InventoryTransactionType.Clearance, transaction.Type);
        Assert.Equal(1L, transaction.ItemId);
        Assert.Equal(10, transaction.Quantity);
        Assert.Equal(100L, transaction.ContainerId);
        Assert.Equal(5L, transaction.FromLocationId);
        Assert.Equal(99L, transaction.ToLocationId);
        Assert.Equal("MV-0001", transaction.OrderNo);
        Assert.Equal(occurredAt, transaction.OccurredAt);
    }

    [Fact]
    public void Constructor_DefaultOccurredAt_IsUtcNow()
    {
        var before = DateTime.UtcNow;

        var transaction = new InventoryTransaction(
            InventoryTransactionType.Move, 1, 1, null, 2, 3, null);

        Assert.InRange(transaction.OccurredAt, before, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, transaction.OccurredAt.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Constructor_NonPositiveQuantity_Throws(int quantity)
    {
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Inbound, 1, quantity, null, null, 5, null));
    }

    [Fact]
    public void Constructor_InvalidItem_Throws()
    {
        Assert.Throws<DomainException>(() => new InventoryTransaction(
            InventoryTransactionType.Inbound, 0, 1, null, null, 5, null));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter "MoveOrderTests|InventoryTransactionTests"`
Expected: 编译失败（类型不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Wms/MoveOrderStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>移库单状态。</summary>
public enum MoveOrderStatus
{
    Created,
    Executing,
    Completed,
    Failed,
    Cancelled,
}
```

`src/WcsDemo.Domain/Wms/MoveOrderLine.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单明细：一个容器的源库位与目标库位。</summary>
public sealed class MoveOrderLine : Entity
{
    private MoveOrderLine()
    {
    }

    internal MoveOrderLine(long containerId, long sourceLocationId, long targetLocationId)
    {
        if (containerId < 1 || sourceLocationId < 1 || targetLocationId < 1)
            throw new DomainException("移库明细参数无效");

        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
        TargetLocationId = targetLocationId;
    }

    public long MoveOrderId { get; private set; }

    public long ContainerId { get; private set; }

    public long SourceLocationId { get; private set; }

    public long TargetLocationId { get; private set; }
}
```

`src/WcsDemo.Domain/Wms/MoveOrder.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>移库单：业务移库与清障移库共用。</summary>
public sealed class MoveOrder : Entity
{
    private readonly List<MoveOrderLine> _lines = [];

    private MoveOrder()
    {
    }

    public MoveOrder(string orderNo, long? parentTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("移库单号不能为空");

        OrderNo = orderNo;
        ParentTaskId = parentTaskId;
        CreatedAt = DateTime.UtcNow;
    }

    public string OrderNo { get; private set; } = null!;

    public MoveOrderStatus Status { get; private set; } = MoveOrderStatus.Created;

    /// <summary>清障移库关联的父任务；业务移库为空。</summary>
    public long? ParentTaskId { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<MoveOrderLine> Lines => _lines;

    public MoveOrderLine AddLine(long containerId, long sourceLocationId, long targetLocationId)
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 已开始执行，不能再添加明细");

        var line = new MoveOrderLine(containerId, sourceLocationId, targetLocationId);
        _lines.Add(line);
        return line;
    }

    public void Start()
    {
        if (Status != MoveOrderStatus.Created)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能开始执行");
        Status = MoveOrderStatus.Executing;
    }

    public void Complete()
    {
        if (Status != MoveOrderStatus.Executing)
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = MoveOrderStatus.Completed;
    }

    public void Fail()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能标记失败");
        Status = MoveOrderStatus.Failed;
    }

    public void Cancel()
    {
        if (Status is not (MoveOrderStatus.Created or MoveOrderStatus.Executing))
            throw new DomainException($"移库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = MoveOrderStatus.Cancelled;
    }
}
```

`src/WcsDemo.Domain/Wms/InventoryTransactionType.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>库存流水类型。</summary>
public enum InventoryTransactionType
{
    Inbound,
    Outbound,
    Move,
    Clearance,
    Restore,
}
```

`src/WcsDemo.Domain/Wms/InventoryTransaction.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>库存流水（审计与对账）。</summary>
public sealed class InventoryTransaction : Entity
{
    private InventoryTransaction()
    {
    }

    public InventoryTransaction(
        InventoryTransactionType type,
        long itemId,
        int quantity,
        long? containerId,
        long? fromLocationId,
        long? toLocationId,
        string? orderNo,
        DateTime? occurredAt = null)
    {
        if (itemId < 1)
            throw new DomainException("库存流水必须关联物料");
        if (quantity <= 0)
            throw new DomainException("库存流水数量必须大于 0");

        Type = type;
        ItemId = itemId;
        Quantity = quantity;
        ContainerId = containerId;
        FromLocationId = fromLocationId;
        ToLocationId = toLocationId;
        OrderNo = orderNo;
        OccurredAt = occurredAt ?? DateTime.UtcNow;
    }

    public InventoryTransactionType Type { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? ContainerId { get; private set; }

    public long? FromLocationId { get; private set; }

    public long? ToLocationId { get; private set; }

    public string? OrderNo { get; private set; }

    public DateTime OccurredAt { get; private set; }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（23 + 15 = 38 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加移库单与库存流水模型"
```

---

### Task 4: 入库单与出库单

**Files:**
- Create: `src/WcsDemo.Domain/Wms/InboundOrderStatus.cs`
- Create: `src/WcsDemo.Domain/Wms/InboundOrder.cs`
- Create: `src/WcsDemo.Domain/Wms/InboundOrderLine.cs`
- Create: `src/WcsDemo.Domain/Wms/OutboundOrderStatus.cs`
- Create: `src/WcsDemo.Domain/Wms/OutboundOrder.cs`
- Create: `src/WcsDemo.Domain/Wms/OutboundOrderLine.cs`
- Create: `tests/WcsDemo.Domain.Tests/InboundOutboundOrderTests.cs`

**Interfaces:**
- Consumes: `Entity`、`DomainException`。
- Produces: `InboundOrderStatus { Created, Receiving, Completed, Cancelled }`、`OutboundOrderStatus { Created, Allocated, Picking, Completed, Cancelled }`；`InboundOrder(string orderNo)` + `AddLine(long itemId, int quantity)`、`StartReceiving()/Complete()/Cancel()`；`InboundOrderLine.AssignTarget(long locationId)`；`OutboundOrder(string orderNo)` + `AddLine(long itemId, int quantity)`、`Allocate()/StartPicking()/Complete()/Cancel()`；`OutboundOrderLine.Reserve(long containerId, long sourceLocationId)`。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Domain.Tests/InboundOutboundOrderTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wms;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class InboundOutboundOrderTests
{
    [Fact]
    public void Inbound_AddLine_ThenAssignTarget()
    {
        var order = new InboundOrder("IN-0001");
        var line = order.AddLine(itemId: 1, quantity: 12);

        line.AssignTarget(9);

        Assert.Single(order.Lines);
        Assert.Equal(9L, line.TargetLocationId);
    }

    [Fact]
    public void Inbound_AddLine_AfterReceiving_Throws()
    {
        var order = new InboundOrder("IN-0001");
        order.StartReceiving();

        Assert.Throws<DomainException>(() => order.AddLine(1, 1));
    }

    [Fact]
    public void Inbound_TransitionsInOrder()
    {
        var order = new InboundOrder("IN-0001");

        order.StartReceiving();
        order.Complete();

        Assert.Equal(InboundOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Inbound_CompleteFromCreated_Throws()
    {
        var order = new InboundOrder("IN-0001");

        Assert.Throws<DomainException>(() => order.Complete());
    }

    [Fact]
    public void Inbound_CancelFromCompleted_Throws()
    {
        var order = new InboundOrder("IN-0001");
        order.StartReceiving();
        order.Complete();

        Assert.Throws<DomainException>(() => order.Cancel());
    }

    [Fact]
    public void InboundLine_AssignTargetTwice_Throws()
    {
        var order = new InboundOrder("IN-0001");
        var line = order.AddLine(1, 1);
        line.AssignTarget(9);

        Assert.Throws<DomainException>(() => line.AssignTarget(10));
    }

    [Fact]
    public void Outbound_TransitionsInOrder()
    {
        var order = new OutboundOrder("OUT-0001");

        order.Allocate();
        order.StartPicking();
        order.Complete();

        Assert.Equal(OutboundOrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Outbound_PickingFromCreated_Throws()
    {
        var order = new OutboundOrder("OUT-0001");

        Assert.Throws<DomainException>(() => order.StartPicking());
    }

    [Fact]
    public void Outbound_CancelFromAllocated_Succeeds()
    {
        var order = new OutboundOrder("OUT-0001");
        order.Allocate();

        order.Cancel();

        Assert.Equal(OutboundOrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Outbound_AddLine_AfterAllocate_Throws()
    {
        var order = new OutboundOrder("OUT-0001");
        order.Allocate();

        Assert.Throws<DomainException>(() => order.AddLine(1, 1));
    }

    [Fact]
    public void OutboundLine_Reserve_SetsContainerAndSource()
    {
        var order = new OutboundOrder("OUT-0001");
        var line = order.AddLine(1, 5);

        line.Reserve(containerId: 10, sourceLocationId: 3);

        Assert.Equal(10L, line.ContainerId);
        Assert.Equal(3L, line.SourceLocationId);
    }

    [Fact]
    public void OutboundLine_ReserveTwice_Throws()
    {
        var order = new OutboundOrder("OUT-0001");
        var line = order.AddLine(1, 5);
        line.Reserve(10, 3);

        Assert.Throws<DomainException>(() => line.Reserve(11, 4));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Orders_InvalidOrderNo_Throw(string orderNo)
    {
        Assert.Throws<DomainException>(() => new InboundOrder(orderNo));
        Assert.Throws<DomainException>(() => new OutboundOrder(orderNo));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 0)]
    [InlineData(0, -2)]
    public void OrderLines_InvalidArguments_Throw(long itemId, int quantity)
    {
        var inbound = new InboundOrder("IN-0001");
        var outbound = new OutboundOrder("OUT-0001");

        Assert.Throws<DomainException>(() => inbound.AddLine(itemId, quantity));
        Assert.Throws<DomainException>(() => outbound.AddLine(itemId, quantity));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter InboundOutboundOrderTests`
Expected: 编译失败（类型不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Wms/InboundOrderStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>入库单状态。</summary>
public enum InboundOrderStatus
{
    Created,
    Receiving,
    Completed,
    Cancelled,
}
```

`src/WcsDemo.Domain/Wms/InboundOrderLine.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>入库单明细：物料、数量与目标库位。</summary>
public sealed class InboundOrderLine : Entity
{
    private InboundOrderLine()
    {
    }

    internal InboundOrderLine(long itemId, int quantity)
    {
        if (itemId < 1)
            throw new DomainException("入库明细必须关联物料");
        if (quantity <= 0)
            throw new DomainException("入库数量必须大于 0");

        ItemId = itemId;
        Quantity = quantity;
    }

    public long InboundOrderId { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? TargetLocationId { get; private set; }

    /// <summary>分配目标库位；只允许分配一次。</summary>
    public void AssignTarget(long locationId)
    {
        if (TargetLocationId is not null)
            throw new DomainException("入库明细已分配目标库位");
        if (locationId < 1)
            throw new DomainException("目标库位无效");
        TargetLocationId = locationId;
    }
}
```

`src/WcsDemo.Domain/Wms/InboundOrder.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>入库单。</summary>
public sealed class InboundOrder : Entity
{
    private readonly List<InboundOrderLine> _lines = [];

    private InboundOrder()
    {
    }

    public InboundOrder(string orderNo)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("入库单号不能为空");

        OrderNo = orderNo;
        CreatedAt = DateTime.UtcNow;
    }

    public string OrderNo { get; private set; } = null!;

    public InboundOrderStatus Status { get; private set; } = InboundOrderStatus.Created;

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<InboundOrderLine> Lines => _lines;

    public InboundOrderLine AddLine(long itemId, int quantity)
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 已开始收货，不能再添加明细");

        var line = new InboundOrderLine(itemId, quantity);
        _lines.Add(line);
        return line;
    }

    public void StartReceiving()
    {
        if (Status != InboundOrderStatus.Created)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能开始收货");
        Status = InboundOrderStatus.Receiving;
    }

    public void Complete()
    {
        if (Status != InboundOrderStatus.Receiving)
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = InboundOrderStatus.Completed;
    }

    public void Cancel()
    {
        if (Status is not (InboundOrderStatus.Created or InboundOrderStatus.Receiving))
            throw new DomainException($"入库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = InboundOrderStatus.Cancelled;
    }
}
```

`src/WcsDemo.Domain/Wms/OutboundOrderStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wms;

/// <summary>出库单状态。</summary>
public enum OutboundOrderStatus
{
    Created,
    Allocated,
    Picking,
    Completed,
    Cancelled,
}
```

`src/WcsDemo.Domain/Wms/OutboundOrderLine.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>出库单明细：物料、数量与分配的容器/源库位。</summary>
public sealed class OutboundOrderLine : Entity
{
    private OutboundOrderLine()
    {
    }

    internal OutboundOrderLine(long itemId, int quantity)
    {
        if (itemId < 1)
            throw new DomainException("出库明细必须关联物料");
        if (quantity <= 0)
            throw new DomainException("出库数量必须大于 0");

        ItemId = itemId;
        Quantity = quantity;
    }

    public long OutboundOrderId { get; private set; }

    public long ItemId { get; private set; }

    public int Quantity { get; private set; }

    public long? ContainerId { get; private set; }

    public long? SourceLocationId { get; private set; }

    /// <summary>分配库存：绑定容器与源库位，只允许一次。</summary>
    public void Reserve(long containerId, long sourceLocationId)
    {
        if (ContainerId is not null)
            throw new DomainException("出库明细已分配库存");
        if (containerId < 1 || sourceLocationId < 1)
            throw new DomainException("分配参数无效");

        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
    }
}
```

`src/WcsDemo.Domain/Wms/OutboundOrder.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wms;

/// <summary>出库单。</summary>
public sealed class OutboundOrder : Entity
{
    private readonly List<OutboundOrderLine> _lines = [];

    private OutboundOrder()
    {
    }

    public OutboundOrder(string orderNo)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
            throw new DomainException("出库单号不能为空");

        OrderNo = orderNo;
        CreatedAt = DateTime.UtcNow;
    }

    public string OrderNo { get; private set; } = null!;

    public OutboundOrderStatus Status { get; private set; } = OutboundOrderStatus.Created;

    public DateTime CreatedAt { get; private set; }

    public IReadOnlyCollection<OutboundOrderLine> Lines => _lines;

    public OutboundOrderLine AddLine(long itemId, int quantity)
    {
        if (Status != OutboundOrderStatus.Created)
            throw new DomainException($"出库单 {OrderNo} 已分配，不能再添加明细");

        var line = new OutboundOrderLine(itemId, quantity);
        _lines.Add(line);
        return line;
    }

    public void Allocate()
    {
        if (Status != OutboundOrderStatus.Created)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能分配");
        Status = OutboundOrderStatus.Allocated;
    }

    public void StartPicking()
    {
        if (Status != OutboundOrderStatus.Allocated)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能开始拣货");
        Status = OutboundOrderStatus.Picking;
    }

    public void Complete()
    {
        if (Status != OutboundOrderStatus.Picking)
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能完成");
        Status = OutboundOrderStatus.Completed;
    }

    public void Cancel()
    {
        if (Status is not (OutboundOrderStatus.Created or OutboundOrderStatus.Allocated))
            throw new DomainException($"出库单 {OrderNo} 当前状态 {Status} 不能取消");
        Status = OutboundOrderStatus.Cancelled;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（38 + 17 = 55 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加入库单与出库单模型"
```

---

### Task 5: WCS 任务、步骤、事件与设备快照

**Files:**
- Create: `src/WcsDemo.Domain/Wcs/TransferTaskType.cs`
- Create: `src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs`
- Create: `src/WcsDemo.Domain/Wcs/TaskStepStatus.cs`
- Create: `src/WcsDemo.Domain/Wcs/TaskEventType.cs`
- Create: `src/WcsDemo.Domain/Wcs/DeviceRunState.cs`
- Create: `src/WcsDemo.Domain/Wcs/TransferTask.cs`
- Create: `src/WcsDemo.Domain/Wcs/TaskStep.cs`
- Create: `src/WcsDemo.Domain/Wcs/TaskEvent.cs`
- Create: `src/WcsDemo.Domain/Wcs/DeviceStateSnapshot.cs`
- Create: `tests/WcsDemo.Domain.Tests/TransferTaskTests.cs`
- Create: `tests/WcsDemo.Domain.Tests/TaskStepTests.cs`
- Create: `tests/WcsDemo.Domain.Tests/DeviceStateSnapshotTests.cs`

**Interfaces:**
- Consumes: `Entity`、`DomainException`。
- Produces: `TransferTaskType { Inbound, Outbound, Move, Clearance, Restore }`、`TransferTaskStatus { Queued, Executing, Completed, Failed }`、`TaskStepStatus { Pending, Dispatching, Accepted, Running, Completed, Failed, TimedOut }`、`TaskEventType { ReservationWait, Reroute, Clearance, Restore, Fault }`、`DeviceRunState { Idle, Busy, Charging, Fault, Offline }`；
  `TransferTask(string taskNo, TransferTaskType type, int priority, string sourceCode, string targetCode, string? orderNo = null, long? parentTaskId = null)` + `Start/Complete/Fail(string)/Requeue/MarkWaitingForClearance/ClearanceFinished/RecordReroute`；
  `TaskStep(long transferTaskId, string deviceId, string command, string argsJson, int segmentIndex, string? resourceKey, int? fromRow, int? fromColumn, int? fromLayer, int? toRow, int? toColumn, int? toLayer)` + `Dispatch/Accept/Start/Complete/Fail(string)/Timeout`；
  `TaskEvent(long transferTaskId, TaskEventType type, string detail)`；
  `DeviceStateSnapshot(string deviceId, DeviceKind kind)` + `Update(...)`（`DeviceKind` 在任务 6 定义，本任务的 `DeviceStateSnapshot` 依赖它——实现者需先完成任务 6 的枚举文件或在本任务内先创建 `DeviceKind.cs`；本计划将 `DeviceKind` 放在任务 6，执行顺序上**先做任务 6 的枚举文件**再编译任务 5 的测试，或在任务 5 中提前创建该文件并在任务 6 中跳过重复创建）。

> **执行顺序说明（裁决 R-D1）**：`DeviceStateSnapshot` 引用 `DeviceKind`，而 `DeviceKind` 属于布局枚举。为避免任务边界不自洽，**任务 5 执行时先创建 `src/WcsDemo.Domain/Layout/DeviceKind.cs`**（内容见任务 6 Step 3），任务 6 不再重复创建该文件。其余布局文件仍由任务 6 创建。

- [ ] **Step 1: 写失败测试**

先创建 `src/WcsDemo.Domain/Layout/DeviceKind.cs`（本任务只需该文件即可编译测试）：

```csharp
namespace WcsDemo.Domain.Layout;

/// <summary>设备种类（布局/快照使用，与 TCP 契约的 DeviceType 分离）。</summary>
public enum DeviceKind
{
    Shuttle,
    Conveyor,
    Lift,
}
```

创建 `tests/WcsDemo.Domain.Tests/TransferTaskTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class TransferTaskTests
{
    private static TransferTask NewTask() =>
        new("TASK-0001", TransferTaskType.Move, 10, "LOC-5", "LOC-7");

    [Fact]
    public void NewTask_IsQueued()
    {
        var task = NewTask();

        Assert.Equal(TransferTaskStatus.Queued, task.Status);
        Assert.False(task.WaitingForClearance);
        Assert.Equal(0, task.RerouteCount);
    }

    [Fact]
    public void Start_ThenComplete_Succeeds()
    {
        var task = NewTask();

        task.Start();
        task.Complete();

        Assert.Equal(TransferTaskStatus.Completed, task.Status);
        Assert.NotNull(task.StartedAt);
        Assert.NotNull(task.FinishedAt);
    }

    [Fact]
    public void Complete_FromQueued_Throws()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => task.Complete());
    }

    [Fact]
    public void Start_WhileWaitingForClearance_Throws()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();

        Assert.Throws<DomainException>(() => task.Start());
    }

    [Fact]
    public void ClearanceFinished_AllowsStart()
    {
        var task = NewTask();
        task.MarkWaitingForClearance();

        task.ClearanceFinished();
        task.Start();

        Assert.False(task.WaitingForClearance);
        Assert.Equal(TransferTaskStatus.Executing, task.Status);
    }

    [Fact]
    public void MarkWaitingForClearance_FromExecuting_Throws()
    {
        var task = NewTask();
        task.Start();

        Assert.Throws<DomainException>(() => task.MarkWaitingForClearance());
    }

    [Fact]
    public void Fail_ThenRequeue_ResetsExecutionFields()
    {
        var task = NewTask();
        task.Start();
        task.Fail("DEVICE_FAULT");

        Assert.Equal(TransferTaskStatus.Failed, task.Status);
        Assert.Equal("DEVICE_FAULT", task.ErrorCode);

        task.Requeue();

        Assert.Equal(TransferTaskStatus.Queued, task.Status);
        Assert.Null(task.ErrorCode);
        Assert.Null(task.StartedAt);
        Assert.Null(task.FinishedAt);
    }

    [Fact]
    public void Requeue_FromQueued_Throws()
    {
        var task = NewTask();

        Assert.Throws<DomainException>(() => task.Requeue());
    }

    [Fact]
    public void RecordReroute_Increments()
    {
        var task = NewTask();

        task.RecordReroute();
        task.RecordReroute();

        Assert.Equal(2, task.RerouteCount);
    }

    [Fact]
    public void ClearanceTask_KeepsParent()
    {
        var task = new TransferTask(
            "TASK-0002", TransferTaskType.Clearance, 100, "LOC-5", "BUF-1", parentTaskId: 42);

        Assert.Equal(42L, task.ParentTaskId);
        Assert.Equal(TransferTaskType.Clearance, task.Type);
    }

    [Theory]
    [InlineData("", 10, "A", "B")]
    [InlineData("TASK-1", -1, "A", "B")]
    [InlineData("TASK-1", 10, "", "B")]
    [InlineData("TASK-1", 10, "A", " ")]
    public void Constructor_InvalidArguments_Throw(string taskNo, int priority, string source, string target)
    {
        Assert.Throws<DomainException>(() =>
            new TransferTask(taskNo, TransferTaskType.Move, priority, source, target));
    }

    [Fact]
    public void Constructor_InvalidParent_Throws()
    {
        Assert.Throws<DomainException>(() =>
            new TransferTask("TASK-1", TransferTaskType.Clearance, 1, "A", "B", parentTaskId: 0));
    }
}
```

创建 `tests/WcsDemo.Domain.Tests/TaskStepTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class TaskStepTests
{
    private static TaskStep NewStep() =>
        new(1, "SHUTTLE-01", "MoveTo", """{"row":2,"column":3}""", 0, "L1-R2-C3",
            fromRow: 1, fromColumn: 1, fromLayer: 1,
            toRow: 2, toColumn: 3, toLayer: 1);

    [Fact]
    public void HappyPath_ReachesCompleted()
    {
        var step = NewStep();

        step.Dispatch();
        step.Accept();
        step.Start();
        step.Complete();

        Assert.Equal(TaskStepStatus.Completed, step.Status);
        Assert.NotNull(step.StartedAt);
        Assert.NotNull(step.FinishedAt);
    }

    [Fact]
    public void Start_FromPending_Throws()
    {
        var step = NewStep();

        Assert.Throws<DomainException>(() => step.Start());
    }

    [Fact]
    public void Fail_FromRunning_RecordsCode()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();
        step.Start();

        step.Fail("RANDOM_FAULT");

        Assert.Equal(TaskStepStatus.Failed, step.Status);
        Assert.Equal("RANDOM_FAULT", step.ErrorCode);
    }

    [Fact]
    public void Fail_FromCompleted_Throws()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();
        step.Start();
        step.Complete();

        Assert.Throws<DomainException>(() => step.Fail("X"));
    }

    [Fact]
    public void Timeout_FromAccepted_TimesOut()
    {
        var step = NewStep();
        step.Dispatch();
        step.Accept();

        step.Timeout();

        Assert.Equal(TaskStepStatus.TimedOut, step.Status);
    }

    [Fact]
    public void Timeout_FromDispatching_Throws()
    {
        var step = NewStep();
        step.Dispatch();

        Assert.Throws<DomainException>(() => step.Timeout());
    }

    [Theory]
    [InlineData("", "MoveTo", "{}", 0)]
    [InlineData("SHUTTLE-01", "", "{}", 0)]
    [InlineData("SHUTTLE-01", "MoveTo", "", 0)]
    [InlineData("SHUTTLE-01", "MoveTo", "{}", -1)]
    public void Constructor_InvalidArguments_Throw(string deviceId, string command, string args, int segment)
    {
        Assert.Throws<DomainException>(() =>
            new TaskStep(1, deviceId, command, args, segment, null, null, null, null, null, null, null));
    }

    [Fact]
    public void Constructor_InvalidCoordinate_Throws()
    {
        Assert.Throws<DomainException>(() =>
            new TaskStep(1, "SHUTTLE-01", "MoveTo", "{}", 0, null,
                fromRow: 0, fromColumn: 1, fromLayer: 1, toRow: 1, toColumn: 1, toLayer: 1));
    }
}
```

创建 `tests/WcsDemo.Domain.Tests/DeviceStateSnapshotTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Wcs;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class DeviceStateSnapshotTests
{
    [Fact]
    public void Update_SetsAllFields()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        snapshot.Update(
            DeviceRunState.Busy, 80.5, row: 2, column: 3, layer: 1,
            isLoaded: true, inHoist: true, hoistId: "LIFT-01");

        Assert.Equal(DeviceRunState.Busy, snapshot.State);
        Assert.Equal(80.5, snapshot.BatteryLevel);
        Assert.Equal(2, snapshot.Row);
        Assert.Equal(3, snapshot.Column);
        Assert.Equal(1, snapshot.Layer);
        Assert.True(snapshot.IsLoaded);
        Assert.True(snapshot.InHoist);
        Assert.Equal("LIFT-01", snapshot.HoistId);
    }

    [Fact]
    public void Update_LeavingHoist_ClearsHoistId()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        snapshot.Update(DeviceRunState.Busy, 80, 1, 1, 1, true, true, "LIFT-01");

        snapshot.Update(DeviceRunState.Idle, 80, 2, 1, 2, true, false, "LIFT-01");

        Assert.False(snapshot.InHoist);
        Assert.Null(snapshot.HoistId);
    }

    [Fact]
    public void Update_InHoistWithoutHoistId_Throws()
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        Assert.Throws<DomainException>(() =>
            snapshot.Update(DeviceRunState.Busy, 80, 1, 1, 1, true, true, null));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void Update_BatteryOutOfRange_Throws(double battery)
    {
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);

        Assert.Throws<DomainException>(() =>
            snapshot.Update(DeviceRunState.Idle, battery, 1, 1, 1, false, false, null));
    }

    [Fact]
    public void Constructor_InvalidDeviceId_Throws()
    {
        Assert.Throws<DomainException>(() => new DeviceStateSnapshot("", DeviceKind.Shuttle));
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter "TransferTaskTests|TaskStepTests|DeviceStateSnapshotTests"`
Expected: 编译失败（`TransferTask` 等不存在；`DeviceKind` 已由 Step 1 创建）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Wcs/TransferTaskType.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务类型。</summary>
public enum TransferTaskType
{
    Inbound,
    Outbound,
    Move,
    Clearance,
    Restore,
}
```

`src/WcsDemo.Domain/Wcs/TransferTaskStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 任务状态。</summary>
public enum TransferTaskStatus
{
    Queued,
    Executing,
    Completed,
    Failed,
}
```

`src/WcsDemo.Domain/Wcs/TaskStepStatus.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>任务步骤状态机。</summary>
public enum TaskStepStatus
{
    Pending,
    Dispatching,
    Accepted,
    Running,
    Completed,
    Failed,
    TimedOut,
}
```

`src/WcsDemo.Domain/Wcs/TaskEventType.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>任务事件类型（前端时间线与审计）。</summary>
public enum TaskEventType
{
    ReservationWait,
    Reroute,
    Clearance,
    Restore,
    Fault,
}
```

`src/WcsDemo.Domain/Wcs/DeviceRunState.cs`：

```csharp
namespace WcsDemo.Domain.Wcs;

/// <summary>设备运行状态。</summary>
public enum DeviceRunState
{
    Idle,
    Busy,
    Charging,
    Fault,
    Offline,
}
```

`src/WcsDemo.Domain/Wcs/TransferTask.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>WCS 传输任务：入库/出库/移库/清障/恢复。</summary>
public sealed class TransferTask : Entity
{
    private TransferTask()
    {
    }

    public TransferTask(
        string taskNo,
        TransferTaskType type,
        int priority,
        string sourceCode,
        string targetCode,
        string? orderNo = null,
        long? parentTaskId = null)
    {
        if (string.IsNullOrWhiteSpace(taskNo))
            throw new DomainException("任务号不能为空");
        if (priority < 0)
            throw new DomainException("任务优先级不能为负");
        if (string.IsNullOrWhiteSpace(sourceCode))
            throw new DomainException("任务起点不能为空");
        if (string.IsNullOrWhiteSpace(targetCode))
            throw new DomainException("任务终点不能为空");
        if (parentTaskId is <= 0)
            throw new DomainException("父任务编号无效");

        TaskNo = taskNo;
        Type = type;
        Priority = priority;
        SourceCode = sourceCode;
        TargetCode = targetCode;
        OrderNo = orderNo;
        ParentTaskId = parentTaskId;
        CreatedAt = DateTime.UtcNow;
    }

    public string TaskNo { get; private set; } = null!;

    public TransferTaskType Type { get; private set; }

    public int Priority { get; private set; }

    public TransferTaskStatus Status { get; private set; } = TransferTaskStatus.Queued;

    public string SourceCode { get; private set; } = null!;

    public string TargetCode { get; private set; } = null!;

    /// <summary>关联的业务单据号（入库/出库/移库单）。</summary>
    public string? OrderNo { get; private set; }

    /// <summary>清障/恢复任务关联的父任务；其余为空。</summary>
    public long? ParentTaskId { get; private set; }

    public int RerouteCount { get; private set; }

    /// <summary>父任务等待其清障子任务全部完成。</summary>
    public bool WaitingForClearance { get; private set; }

    public string? ErrorCode { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime? StartedAt { get; private set; }

    public DateTime? FinishedAt { get; private set; }

    public void Start()
    {
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能开始");
        if (WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 仍在等待清障完成");

        Status = TransferTaskStatus.Executing;
        StartedAt = DateTime.UtcNow;
    }

    public void Complete()
    {
        if (Status != TransferTaskStatus.Executing)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能完成");

        Status = TransferTaskStatus.Completed;
        FinishedAt = DateTime.UtcNow;
    }

    public void Fail(string errorCode)
    {
        if (Status is not (TransferTaskStatus.Queued or TransferTaskStatus.Executing))
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能标记失败");
        if (string.IsNullOrWhiteSpace(errorCode))
            throw new DomainException("失败必须记录故障码");

        Status = TransferTaskStatus.Failed;
        ErrorCode = errorCode;
        FinishedAt = DateTime.UtcNow;
    }

    /// <summary>人工清障后重新下发：失败 → 排队。</summary>
    public void Requeue()
    {
        if (Status != TransferTaskStatus.Failed)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能重新下发");

        Status = TransferTaskStatus.Queued;
        ErrorCode = null;
        StartedAt = null;
        FinishedAt = null;
    }

    /// <summary>父任务标记为等待清障，期间不允许开始。</summary>
    public void MarkWaitingForClearance()
    {
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能等待清障");
        if (WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 已在等待清障");

        WaitingForClearance = true;
    }

    /// <summary>清障任务全部完成后解除等待。</summary>
    public void ClearanceFinished()
    {
        if (!WaitingForClearance)
            throw new DomainException($"任务 {TaskNo} 未在等待清障");
        if (Status != TransferTaskStatus.Queued)
            throw new DomainException($"任务 {TaskNo} 当前状态 {Status} 不能解除清障等待");

        WaitingForClearance = false;
    }

    public void RecordReroute() => RerouteCount++;
}
```

`src/WcsDemo.Domain/Wcs/TaskStep.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>任务步骤：一条设备命令及其起终点。</summary>
public sealed class TaskStep : Entity
{
    private TaskStep()
    {
    }

    public TaskStep(
        long transferTaskId,
        string deviceId,
        string command,
        string argsJson,
        int segmentIndex,
        string? resourceKey,
        int? fromRow,
        int? fromColumn,
        int? fromLayer,
        int? toRow,
        int? toColumn,
        int? toLayer)
    {
        if (transferTaskId < 1)
            throw new DomainException("任务步骤必须关联任务");
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("任务步骤必须指定设备");
        if (string.IsNullOrWhiteSpace(command))
            throw new DomainException("任务步骤必须指定命令");
        if (argsJson is null)
            throw new DomainException("任务步骤参数不能为 null");
        if (segmentIndex < 0)
            throw new DomainException("分段序号不能为负");
        EnsureCoordinate(fromRow, "起点排");
        EnsureCoordinate(fromColumn, "起点列");
        EnsureCoordinate(fromLayer, "起点层");
        EnsureCoordinate(toRow, "终点排");
        EnsureCoordinate(toColumn, "终点列");
        EnsureCoordinate(toLayer, "终点层");

        TransferTaskId = transferTaskId;
        DeviceId = deviceId;
        Command = command;
        ArgsJson = argsJson;
        SegmentIndex = segmentIndex;
        ResourceKey = resourceKey;
        FromRow = fromRow;
        FromColumn = fromColumn;
        FromLayer = fromLayer;
        ToRow = toRow;
        ToColumn = toColumn;
        ToLayer = toLayer;
        CreatedAt = DateTime.UtcNow;
    }

    public long TransferTaskId { get; private set; }

    public string DeviceId { get; private set; } = null!;

    public string Command { get; private set; } = null!;

    public string ArgsJson { get; private set; } = null!;

    public int SegmentIndex { get; private set; }

    /// <summary>空间预约资源键（格/轿厢/井道口）。</summary>
    public string? ResourceKey { get; private set; }

    public int? FromRow { get; private set; }

    public int? FromColumn { get; private set; }

    public int? FromLayer { get; private set; }

    public int? ToRow { get; private set; }

    public int? ToColumn { get; private set; }

    public int? ToLayer { get; private set; }

    public TaskStepStatus Status { get; private set; } = TaskStepStatus.Pending;

    public string? ErrorCode { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime? StartedAt { get; private set; }

    public DateTime? FinishedAt { get; private set; }

    public void Dispatch()
    {
        Require(TaskStepStatus.Pending, "下发");
        Status = TaskStepStatus.Dispatching;
    }

    public void Accept()
    {
        Require(TaskStepStatus.Dispatching, "受理");
        Status = TaskStepStatus.Accepted;
    }

    public void Start()
    {
        Require(TaskStepStatus.Accepted, "开始执行");
        Status = TaskStepStatus.Running;
        StartedAt = DateTime.UtcNow;
    }

    public void Complete()
    {
        Require(TaskStepStatus.Running, "完成");
        Status = TaskStepStatus.Completed;
        FinishedAt = DateTime.UtcNow;
    }

    public void Fail(string errorCode)
    {
        if (Status is not (TaskStepStatus.Dispatching or TaskStepStatus.Accepted or TaskStepStatus.Running))
            throw new DomainException($"步骤当前状态 {Status} 不能标记失败");
        if (string.IsNullOrWhiteSpace(errorCode))
            throw new DomainException("失败必须记录故障码");

        Status = TaskStepStatus.Failed;
        ErrorCode = errorCode;
        FinishedAt = DateTime.UtcNow;
    }

    public void Timeout()
    {
        if (Status is not (TaskStepStatus.Accepted or TaskStepStatus.Running))
            throw new DomainException($"步骤当前状态 {Status} 不能超时");

        Status = TaskStepStatus.TimedOut;
        FinishedAt = DateTime.UtcNow;
    }

    private void Require(TaskStepStatus expected, string action)
    {
        if (Status != expected)
            throw new DomainException($"步骤当前状态 {Status} 不能{action}");
    }

    private static void EnsureCoordinate(int? value, string name)
    {
        if (value is < 1)
            throw new DomainException($"{name}必须从 1 开始");
    }
}
```

`src/WcsDemo.Domain/Wcs/TaskEvent.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Wcs;

/// <summary>任务事件（等待预约/改道/清障/恢复/故障），用于时间线与审计。</summary>
public sealed class TaskEvent : Entity
{
    private TaskEvent()
    {
    }

    public TaskEvent(long transferTaskId, TaskEventType type, string detail)
    {
        if (transferTaskId < 1)
            throw new DomainException("任务事件必须关联任务");
        if (detail is null)
            throw new DomainException("任务事件详情不能为 null");

        TransferTaskId = transferTaskId;
        Type = type;
        Detail = detail;
        OccurredAt = DateTime.UtcNow;
    }

    public long TransferTaskId { get; private set; }

    public TaskEventType Type { get; private set; }

    public string Detail { get; private set; } = null!;

    public DateTime OccurredAt { get; private set; }
}
```

`src/WcsDemo.Domain/Wcs/DeviceStateSnapshot.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Domain.Wcs;

/// <summary>设备最新状态快照（每台设备一行）。</summary>
public sealed class DeviceStateSnapshot
{
    private DeviceStateSnapshot()
    {
        DeviceId = null!;
    }

    public DeviceStateSnapshot(string deviceId, DeviceKind kind)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");

        DeviceId = deviceId;
        Kind = kind;
        State = DeviceRunState.Offline;
        UpdatedAt = DateTime.UtcNow;
    }

    public string DeviceId { get; private set; }

    public DeviceKind Kind { get; private set; }

    public DeviceRunState State { get; private set; }

    public double? BatteryLevel { get; private set; }

    public int? Row { get; private set; }

    public int? Column { get; private set; }

    public int? Layer { get; private set; }

    public bool IsLoaded { get; private set; }

    public bool InHoist { get; private set; }

    public string? HoistId { get; private set; }

    public DateTime UpdatedAt { get; private set; }

    public void Update(
        DeviceRunState state,
        double? batteryLevel,
        int? row,
        int? column,
        int? layer,
        bool isLoaded,
        bool inHoist,
        string? hoistId)
    {
        if (batteryLevel is < 0 or > 100)
            throw new DomainException("电量必须在 0–100 之间");
        if (row is < 1 || column is < 1 || layer is < 1)
            throw new DomainException("设备坐标必须从 1 开始");
        if (inHoist && string.IsNullOrWhiteSpace(hoistId))
            throw new DomainException("在轿厢内必须记录提升机编号");

        State = state;
        BatteryLevel = batteryLevel;
        Row = row;
        Column = column;
        Layer = layer;
        IsLoaded = isLoaded;
        InHoist = inHoist;
        HoistId = inHoist ? hoistId : null;
        UpdatedAt = DateTime.UtcNow;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（55 + 32 = 87 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加 WCS 任务、步骤、事件与设备快照模型"
```

---

### Task 6: 布局快照与仿真设置

**Files:**
- Create: `src/WcsDemo.Domain/Layout/DeviceKind.cs`（任务 5 已创建则跳过）
- Create: `src/WcsDemo.Domain/Layout/GridCellKind.cs`
- Create: `src/WcsDemo.Domain/Layout/GridDirection.cs`
- Create: `src/WcsDemo.Domain/Layout/ChargingPriority.cs`
- Create: `src/WcsDemo.Domain/Layout/Warehouse.cs`
- Create: `src/WcsDemo.Domain/Layout/LayoutVersion.cs`
- Create: `src/WcsDemo.Domain/Layout/GridCell.cs`
- Create: `src/WcsDemo.Domain/Layout/DeviceInstance.cs`
- Create: `src/WcsDemo.Domain/Layout/ChargingStation.cs`
- Create: `src/WcsDemo.Domain/Layout/BufferPosition.cs`
- Create: `src/WcsDemo.Domain/Layout/ChargingPolicy.cs`
- Create: `src/WcsDemo.Domain/Layout/SimulationSetting.cs`
- Create: `tests/WcsDemo.Domain.Tests/LayoutModelTests.cs`

**Interfaces:**
- Consumes: `Entity`、`DomainException`。
- Produces: `DeviceKind { Shuttle, Conveyor, Lift }`、`GridCellKind { Location, Aisle, ChargingStation, Buffer, HoistAccess }`、`[Flags] GridDirection { None, North, East, South, West }`、`ChargingPriority { Low, Normal, High }`；
  `Warehouse(string name, int rows, int columns, int layers)` + `SetCurrentVersion(int)`；
  `LayoutVersion(long warehouseId, int versionNumber, string snapshotJson)`；
  `GridCell(long layoutVersionId, int layer, int row, int column, GridCellKind kind, GridDirection connectivity)` + `Update(kind, connectivity)`；
  `DeviceInstance(long layoutVersionId, string deviceId, DeviceKind kind, int port, int row, int column, int layer, double? initialBattery = null)` + `MoveTo(int row, int column, int layer)`；
  `ChargingStation(long layoutVersionId, string code, int layer, int row, int column)`；
  `BufferPosition(long layoutVersionId, string code, int layer, int row, int column, int capacity)`；
  `ChargingPolicy(double low = 20, double critical = 10, double target = 90, bool allowDuringTask = false, ChargingPriority priority = ChargingPriority.High)` + `Update(...)`；
  `SimulationSetting()`（默认值）+ `Update(...)`。阶段 4 布局发布 API 与阶段 5 驱动依赖这些类型。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Domain.Tests/LayoutModelTests.cs`：

```csharp
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using Xunit;

namespace WcsDemo.Domain.Tests;

public class LayoutModelTests
{
    [Fact]
    public void Warehouse_DefaultsToNoVersion()
    {
        var warehouse = new Warehouse("一号库", 3, 4, 2);

        Assert.Equal(0, warehouse.CurrentVersionNumber);

        warehouse.SetCurrentVersion(3);

        Assert.Equal(3, warehouse.CurrentVersionNumber);
    }

    [Fact]
    public void Warehouse_InvalidDimensions_Throw()
    {
        Assert.Throws<DomainException>(() => new Warehouse("一号库", 0, 4, 2));
        Assert.Throws<DomainException>(() => new Warehouse("", 3, 4, 2));
    }

    [Fact]
    public void GridCell_Update_ReplacesKindAndConnectivity()
    {
        var cell = new GridCell(1, 1, 2, 3, GridCellKind.Location,
            GridDirection.East | GridDirection.West);

        cell.Update(GridCellKind.Buffer, GridDirection.North | GridDirection.South);

        Assert.Equal(GridCellKind.Buffer, cell.Kind);
        Assert.Equal(GridDirection.North | GridDirection.South, cell.Connectivity);
    }

    [Fact]
    public void DeviceInstance_ValidatesPortAndBattery()
    {
        Assert.Throws<DomainException>(() =>
            new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 0, 1, 1, 1));
        Assert.Throws<DomainException>(() =>
            new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, initialBattery: 101));

        var device = new DeviceInstance(1, "SHUTTLE-01", DeviceKind.Shuttle, 5101, 1, 1, 1, 80);
        device.MoveTo(2, 3, 2);

        Assert.Equal(2, device.Row);
        Assert.Equal(3, device.Column);
        Assert.Equal(2, device.Layer);
    }

    [Fact]
    public void BufferPosition_RequiresPositiveCapacity()
    {
        Assert.Throws<DomainException>(() =>
            new BufferPosition(1, "BUF-1", 1, 3, 4, capacity: 0));
    }

    [Fact]
    public void ChargingPolicy_RejectsInvalidThresholdOrdering()
    {
        Assert.Throws<DomainException>(() =>
            new ChargingPolicy(lowBatteryThreshold: 10, criticalBatteryThreshold: 20, targetChargeLevel: 90));

        var policy = new ChargingPolicy();

        Assert.Equal(20, policy.LowBatteryThreshold);
        Assert.Equal(10, policy.CriticalBatteryThreshold);
        Assert.Equal(90, policy.TargetChargeLevel);
        Assert.Equal(ChargingPriority.High, policy.ChargeTaskPriority);
    }

    [Fact]
    public void ChargingPolicy_Update_Validates()
    {
        var policy = new ChargingPolicy();

        Assert.Throws<DomainException>(() => policy.Update(30, 40, 90, false, ChargingPriority.Normal));

        policy.Update(25, 15, 95, true, ChargingPriority.Normal);

        Assert.True(policy.AllowChargeDuringTask);
        Assert.Equal(95, policy.TargetChargeLevel);
    }

    [Fact]
    public void SimulationSetting_HasSpecifiedDefaults()
    {
        var setting = new SimulationSetting();

        Assert.Equal(1.0, setting.TravelSecondsPerCell);
        Assert.Equal(2.0, setting.ForkSecondsPerOperation);
        Assert.Equal(1.5, setting.ConveyorSecondsPerSegment);
        Assert.Equal(4.0, setting.LiftSecondsPerLayer);
        Assert.Equal(0.2, setting.BatteryDrainPerCell);
        Assert.Equal(0.5, setting.ForkBatteryDrain);
        Assert.Equal(0.5, setting.ChargeRatePerSecond);
        Assert.Equal(90, setting.TargetChargeLevel);
        Assert.Equal(5, setting.StatusReportIntervalSeconds);
        Assert.Equal(0.01, setting.RandomFailureRate);
        Assert.Equal(0, setting.FailOnTaskNumber);
        Assert.Equal(60, setting.WaitTimeoutSeconds);
        Assert.Equal(1, setting.RerouteLimit);
    }

    [Fact]
    public void SimulationSetting_RejectsNonPositiveDurations()
    {
        Assert.Throws<DomainException>(() =>
            new SimulationSetting(travelSecondsPerCell: 0));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(liftSecondsPerLayer: -1));
    }

    [Fact]
    public void SimulationSetting_RejectsInvalidRatesAndThresholds()
    {
        Assert.Throws<DomainException>(() =>
            new SimulationSetting(randomFailureRate: 1.5));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(targetChargeLevel: 101));

        Assert.Throws<DomainException>(() =>
            new SimulationSetting(waitTimeoutSeconds: 0));
    }

    [Fact]
    public void LayoutVersion_ValidatesArguments()
    {
        Assert.Throws<DomainException>(() => new LayoutVersion(1, 0, "{}"));
        Assert.Throws<DomainException>(() => new LayoutVersion(1, 1, ""));

        var version = new LayoutVersion(1, 2, """{"version":2}""");

        Assert.Equal(2, version.VersionNumber);
        Assert.NotEqual(default, version.PublishedAt);
    }
}
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Domain.Tests --filter LayoutModelTests`
Expected: 编译失败（`Warehouse` 等不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Domain/Layout/DeviceKind.cs`（若任务 5 已创建则跳过）：

```csharp
namespace WcsDemo.Domain.Layout;

/// <summary>设备种类（布局/快照使用，与 TCP 契约的 DeviceType 分离）。</summary>
public enum DeviceKind
{
    Shuttle,
    Conveyor,
    Lift,
}
```

`src/WcsDemo.Domain/Layout/GridCellKind.cs`：

```csharp
namespace WcsDemo.Domain.Layout;

/// <summary>网格单元类型。</summary>
public enum GridCellKind
{
    Location,
    Aisle,
    ChargingStation,
    Buffer,
    HoistAccess,
}
```

`src/WcsDemo.Domain/Layout/GridDirection.cs`：

```csharp
namespace WcsDemo.Domain.Layout;

/// <summary>四向联通掩码。</summary>
[Flags]
public enum GridDirection
{
    None = 0,
    North = 1,
    East = 2,
    South = 4,
    West = 8,
}
```

`src/WcsDemo.Domain/Layout/ChargingPriority.cs`：

```csharp
namespace WcsDemo.Domain.Layout;

/// <summary>充电任务调度优先级。</summary>
public enum ChargingPriority
{
    Low,
    Normal,
    High,
}
```

`src/WcsDemo.Domain/Layout/Warehouse.cs`：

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
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("仓库名称不能为空");
        if (rows < 1 || columns < 1 || layers < 1)
            throw new DomainException("仓库排/列/层必须大于 0");

        Name = name;
        Rows = rows;
        Columns = columns;
        Layers = layers;
    }

    public string Name { get; private set; } = null!;

    public int Rows { get; private set; }

    public int Columns { get; private set; }

    public int Layers { get; private set; }

    /// <summary>当前发布的布局版本号；0 表示未发布。</summary>
    public int CurrentVersionNumber { get; private set; }

    public void SetCurrentVersion(int versionNumber)
    {
        if (versionNumber < 1)
            throw new DomainException("布局版本号必须大于 0");
        CurrentVersionNumber = versionNumber;
    }
}
```

`src/WcsDemo.Domain/Layout/LayoutVersion.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局版本快照（可回滚）。</summary>
public sealed class LayoutVersion : Entity
{
    private LayoutVersion()
    {
    }

    public LayoutVersion(long warehouseId, int versionNumber, string snapshotJson)
    {
        if (warehouseId < 1)
            throw new DomainException("布局版本必须关联仓库");
        if (versionNumber < 1)
            throw new DomainException("布局版本号必须大于 0");
        if (string.IsNullOrWhiteSpace(snapshotJson))
            throw new DomainException("布局快照不能为空");

        WarehouseId = warehouseId;
        VersionNumber = versionNumber;
        SnapshotJson = snapshotJson;
        PublishedAt = DateTime.UtcNow;
    }

    public long WarehouseId { get; private set; }

    public int VersionNumber { get; private set; }

    public string SnapshotJson { get; private set; } = null!;

    public DateTime PublishedAt { get; private set; }
}
```

`src/WcsDemo.Domain/Layout/GridCell.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的单个网格单元。</summary>
public sealed class GridCell : Entity
{
    private GridCell()
    {
    }

    public GridCell(
        long layoutVersionId,
        int layer,
        int row,
        int column,
        GridCellKind kind,
        GridDirection connectivity)
    {
        if (layoutVersionId < 1)
            throw new DomainException("网格单元必须关联布局版本");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("网格坐标必须从 1 开始");

        LayoutVersionId = layoutVersionId;
        Layer = layer;
        Row = row;
        Column = column;
        Kind = kind;
        Connectivity = connectivity;
    }

    public long LayoutVersionId { get; private set; }

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    public GridCellKind Kind { get; private set; }

    public GridDirection Connectivity { get; private set; }

    public void Update(GridCellKind kind, GridDirection connectivity)
    {
        Kind = kind;
        Connectivity = connectivity;
    }
}
```

`src/WcsDemo.Domain/Layout/DeviceInstance.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的设备实例（穿梭车位置/提升机井道位置/输送线）。</summary>
public sealed class DeviceInstance : Entity
{
    private DeviceInstance()
    {
    }

    public DeviceInstance(
        long layoutVersionId,
        string deviceId,
        DeviceKind kind,
        int port,
        int row,
        int column,
        int layer,
        double? initialBattery = null)
    {
        if (layoutVersionId < 1)
            throw new DomainException("设备实例必须关联布局版本");
        if (string.IsNullOrWhiteSpace(deviceId))
            throw new DomainException("设备编号不能为空");
        if (port is < 1 or > 65535)
            throw new DomainException("设备端口非法");
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("设备坐标必须从 1 开始");
        if (initialBattery is < 0 or > 100)
            throw new DomainException("初始电量必须在 0–100 之间");

        LayoutVersionId = layoutVersionId;
        DeviceId = deviceId;
        Kind = kind;
        Port = port;
        Row = row;
        Column = column;
        Layer = layer;
        InitialBattery = initialBattery;
    }

    public long LayoutVersionId { get; private set; }

    public string DeviceId { get; private set; } = null!;

    public DeviceKind Kind { get; private set; }

    public int Port { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    public int Layer { get; private set; }

    public double? InitialBattery { get; private set; }

    public void MoveTo(int row, int column, int layer)
    {
        if (row < 1 || column < 1 || layer < 1)
            throw new DomainException("设备坐标必须从 1 开始");

        Row = row;
        Column = column;
        Layer = layer;
    }
}
```

`src/WcsDemo.Domain/Layout/ChargingStation.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的充电桩。</summary>
public sealed class ChargingStation : Entity
{
    private ChargingStation()
    {
    }

    public ChargingStation(long layoutVersionId, string code, int layer, int row, int column)
    {
        if (layoutVersionId < 1)
            throw new DomainException("充电桩必须关联布局版本");
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("充电桩编号不能为空");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("充电桩坐标必须从 1 开始");

        LayoutVersionId = layoutVersionId;
        Code = code;
        Layer = layer;
        Row = row;
        Column = column;
    }

    public long LayoutVersionId { get; private set; }

    public string Code { get; private set; } = null!;

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }
}
```

`src/WcsDemo.Domain/Layout/BufferPosition.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>布局中的缓冲位（清障暂存）。</summary>
public sealed class BufferPosition : Entity
{
    private BufferPosition()
    {
    }

    public BufferPosition(
        long layoutVersionId,
        string code,
        int layer,
        int row,
        int column,
        int capacity)
    {
        if (layoutVersionId < 1)
            throw new DomainException("缓冲位必须关联布局版本");
        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("缓冲位编号不能为空");
        if (layer < 1 || row < 1 || column < 1)
            throw new DomainException("缓冲位坐标必须从 1 开始");
        if (capacity < 1)
            throw new DomainException("缓冲位容量必须大于 0");

        LayoutVersionId = layoutVersionId;
        Code = code;
        Layer = layer;
        Row = row;
        Column = column;
        Capacity = capacity;
    }

    public long LayoutVersionId { get; private set; }

    public string Code { get; private set; } = null!;

    public int Layer { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    public int Capacity { get; private set; }
}
```

`src/WcsDemo.Domain/Layout/ChargingPolicy.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>全局充电策略（预留每车覆写）。</summary>
public sealed class ChargingPolicy : Entity
{
    private ChargingPolicy()
    {
    }

    public ChargingPolicy(
        double lowBatteryThreshold = 20,
        double criticalBatteryThreshold = 10,
        double targetChargeLevel = 90,
        bool allowChargeDuringTask = false,
        ChargingPriority chargeTaskPriority = ChargingPriority.High)
    {
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority);
    }

    public double LowBatteryThreshold { get; private set; }

    public double CriticalBatteryThreshold { get; private set; }

    public double TargetChargeLevel { get; private set; }

    public bool AllowChargeDuringTask { get; private set; }

    public ChargingPriority ChargeTaskPriority { get; private set; }

    public void Update(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority)
    {
        SetValues(lowBatteryThreshold, criticalBatteryThreshold, targetChargeLevel,
            allowChargeDuringTask, chargeTaskPriority);
    }

    private void SetValues(
        double lowBatteryThreshold,
        double criticalBatteryThreshold,
        double targetChargeLevel,
        bool allowChargeDuringTask,
        ChargingPriority chargeTaskPriority)
    {
        if (lowBatteryThreshold is < 0 or > 100
            || criticalBatteryThreshold is < 0 or > 100
            || targetChargeLevel is < 0 or > 100)
            throw new DomainException("充电阈值必须在 0–100 之间");
        if (criticalBatteryThreshold > lowBatteryThreshold || lowBatteryThreshold > targetChargeLevel)
            throw new DomainException("充电阈值必须满足 紧急 ≤ 低电量 ≤ 目标电量");

        LowBatteryThreshold = lowBatteryThreshold;
        CriticalBatteryThreshold = criticalBatteryThreshold;
        TargetChargeLevel = targetChargeLevel;
        AllowChargeDuringTask = allowChargeDuringTask;
        ChargeTaskPriority = chargeTaskPriority;
    }
}
```

`src/WcsDemo.Domain/Layout/SimulationSetting.cs`：

```csharp
using WcsDemo.Domain.Common;

namespace WcsDemo.Domain.Layout;

/// <summary>全局仿真参数（耗时、耗电、充电、故障注入、等待与改道阈值）。</summary>
public sealed class SimulationSetting : Entity
{
    private SimulationSetting()
    {
    }

    public SimulationSetting(
        double travelSecondsPerCell = 1.0,
        double forkSecondsPerOperation = 2.0,
        double conveyorSecondsPerSegment = 1.5,
        double liftSecondsPerLayer = 4.0,
        double batteryDrainPerCell = 0.2,
        double forkBatteryDrain = 0.5,
        double chargeRatePerSecond = 0.5,
        double targetChargeLevel = 90,
        int statusReportIntervalSeconds = 5,
        double randomFailureRate = 0.01,
        int failOnTaskNumber = 0,
        int waitTimeoutSeconds = 60,
        int rerouteLimit = 1)
    {
        SetValues(travelSecondsPerCell, forkSecondsPerOperation, conveyorSecondsPerSegment,
            liftSecondsPerLayer, batteryDrainPerCell, forkBatteryDrain, chargeRatePerSecond,
            targetChargeLevel, statusReportIntervalSeconds, randomFailureRate,
            failOnTaskNumber, waitTimeoutSeconds, rerouteLimit);
    }

    public double TravelSecondsPerCell { get; private set; }

    public double ForkSecondsPerOperation { get; private set; }

    public double ConveyorSecondsPerSegment { get; private set; }

    public double LiftSecondsPerLayer { get; private set; }

    public double BatteryDrainPerCell { get; private set; }

    public double ForkBatteryDrain { get; private set; }

    public double ChargeRatePerSecond { get; private set; }

    public double TargetChargeLevel { get; private set; }

    public int StatusReportIntervalSeconds { get; private set; }

    public double RandomFailureRate { get; private set; }

    public int FailOnTaskNumber { get; private set; }

    public int WaitTimeoutSeconds { get; private set; }

    public int RerouteLimit { get; private set; }

    public void Update(
        double travelSecondsPerCell,
        double forkSecondsPerOperation,
        double conveyorSecondsPerSegment,
        double liftSecondsPerLayer,
        double batteryDrainPerCell,
        double forkBatteryDrain,
        double chargeRatePerSecond,
        double targetChargeLevel,
        int statusReportIntervalSeconds,
        double randomFailureRate,
        int failOnTaskNumber,
        int waitTimeoutSeconds,
        int rerouteLimit)
    {
        SetValues(travelSecondsPerCell, forkSecondsPerOperation, conveyorSecondsPerSegment,
            liftSecondsPerLayer, batteryDrainPerCell, forkBatteryDrain, chargeRatePerSecond,
            targetChargeLevel, statusReportIntervalSeconds, randomFailureRate,
            failOnTaskNumber, waitTimeoutSeconds, rerouteLimit);
    }

    private void SetValues(
        double travelSecondsPerCell,
        double forkSecondsPerOperation,
        double conveyorSecondsPerSegment,
        double liftSecondsPerLayer,
        double batteryDrainPerCell,
        double forkBatteryDrain,
        double chargeRatePerSecond,
        double targetChargeLevel,
        int statusReportIntervalSeconds,
        double randomFailureRate,
        int failOnTaskNumber,
        int waitTimeoutSeconds,
        int rerouteLimit)
    {
        if (travelSecondsPerCell <= 0
            || conveyorSecondsPerSegment <= 0
            || liftSecondsPerLayer <= 0
            || chargeRatePerSecond <= 0
            || statusReportIntervalSeconds <= 0
            || waitTimeoutSeconds <= 0)
            throw new DomainException("耗时/充电速率/上报间隔/等待超时必须大于 0");
        if (forkSecondsPerOperation < 0 || batteryDrainPerCell < 0 || forkBatteryDrain < 0)
            throw new DomainException("叉取耗时与耗电不能为负");
        if (targetChargeLevel is < 0 or > 100)
            throw new DomainException("目标电量必须在 0–100 之间");
        if (randomFailureRate is < 0 or > 1)
            throw new DomainException("随机故障概率必须在 0–1 之间");
        if (failOnTaskNumber < 0 || rerouteLimit < 0)
            throw new DomainException("故障注入序号与改道阈值不能为负");

        TravelSecondsPerCell = travelSecondsPerCell;
        ForkSecondsPerOperation = forkSecondsPerOperation;
        ConveyorSecondsPerSegment = conveyorSecondsPerSegment;
        LiftSecondsPerLayer = liftSecondsPerLayer;
        BatteryDrainPerCell = batteryDrainPerCell;
        ForkBatteryDrain = forkBatteryDrain;
        ChargeRatePerSecond = chargeRatePerSecond;
        TargetChargeLevel = targetChargeLevel;
        StatusReportIntervalSeconds = statusReportIntervalSeconds;
        RandomFailureRate = randomFailureRate;
        FailOnTaskNumber = failOnTaskNumber;
        WaitTimeoutSeconds = waitTimeoutSeconds;
        RerouteLimit = rerouteLimit;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Domain.Tests`
Expected: 全部通过（87 + 11 = 98 个用例）。

- [ ] **Step 5: 提交**

```bash
git add src/WcsDemo.Domain tests/WcsDemo.Domain.Tests
git commit -m "feat: 添加布局快照与仿真设置模型"
```

---

### Task 7: Infrastructure 基线（包、DbContext、设计时工厂、DI、测试项目）

**Files:**
- Modify: `src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj`
- Create: `.config/dotnet-tools.json`（仓库根 `D:\.net\WCSDemo`）
- Create: `src/WcsDemo.Domain/Common/IUnitOfWork.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/WcsDbContextFactory.cs`
- Create: `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj`
- Create: `tests/WcsDemo.Infrastructure.Tests/TestDbContexts.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/DbContextModelTests.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/InfrastructureRegistrationTests.cs`
- Modify: `WcsDemoSolution.slnx`

**Interfaces:**
- Consumes: 任务 1–6 的全部实体。
- Produces: `IUnitOfWork.SaveChangesAsync(CancellationToken = default)`；`WcsDbContext(DbContextOptions<WcsDbContext>)` 与 23 个 `DbSet`；`WcsDbContextFactory.ServerVersion`；`AddWcsInfrastructure(this IServiceCollection, string connectionString)`。

- [ ] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj`：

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
    <PackageReference Include="Pomelo.EntityFrameworkCore.MySql" Version="9.0.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\WcsDemo.Infrastructure\WcsDemo.Infrastructure.csproj" />
  </ItemGroup>

</Project>
```

创建 `tests/WcsDemo.Infrastructure.Tests/TestDbContexts.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemo.Infrastructure.Tests;

internal static class TestDbContexts
{
    public static WcsDbContext InMemory() =>
        new(new DbContextOptionsBuilder<WcsDbContext>()
            .UseInMemoryDatabase($"wcs-tests-{Guid.NewGuid():N}")
            .Options);

    public static WcsDbContext MySql() =>
        new(new DbContextOptionsBuilder<WcsDbContext>()
            .UseMySql(
                "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs",
                new MySqlServerVersion(new Version(8, 0, 36)))
            .Options);
}
```

创建 `tests/WcsDemo.Infrastructure.Tests/DbContextModelTests.cs`：

```csharp
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class DbContextModelTests
{
    [Fact]
    public void Model_ContainsAllTwentyThreeEntities()
    {
        using var db = TestDbContexts.MySql();

        var types = db.Model.GetEntityTypes().Select(t => t.ClrType).ToHashSet();

        var expected = new[]
        {
            typeof(Item), typeof(Location), typeof(Container),
            typeof(MoveOrder), typeof(MoveOrderLine), typeof(InventoryTransaction),
            typeof(InboundOrder), typeof(InboundOrderLine),
            typeof(OutboundOrder), typeof(OutboundOrderLine),
            typeof(TransferTask), typeof(TaskStep), typeof(TaskEvent), typeof(DeviceStateSnapshot),
            typeof(Warehouse), typeof(LayoutVersion), typeof(GridCell), typeof(DeviceInstance),
            typeof(ChargingStation), typeof(BufferPosition), typeof(ChargingPolicy),
            typeof(SimulationSetting), typeof(OperationLog),
        };

        foreach (var type in expected)
            Assert.Contains(type, types);
    }

    [Fact]
    public void Context_UsesPomeloProvider()
    {
        using var db = TestDbContexts.MySql();

        Assert.Equal("Pomelo.EntityFrameworkCore.MySql", db.Database.ProviderName);
    }
}
```

创建 `tests/WcsDemo.Infrastructure.Tests/InfrastructureRegistrationTests.cs`：

```csharp
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Infrastructure;
using WcsDemo.Infrastructure.Persistence;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class InfrastructureRegistrationTests
{
    [Fact]
    public void AddWcsInfrastructure_EmptyConnectionString_Throws()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddWcsInfrastructure(" "));
    }

    [Fact]
    public void AddWcsInfrastructure_RegistersContextAndUnitOfWork()
    {
        var services = new ServiceCollection();
        services.AddWcsInfrastructure("server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<WcsDbContext>());
        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
    }
}
```

在 `WcsDemoSolution.slnx` 的 `tests` 节点增加一行：

```xml
  <Project Path="tests/WcsDemo.Infrastructure.Tests/WcsDemo.Infrastructure.Tests.csproj" />
```

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests`
Expected: 编译失败（`WcsDbContext`、`AddWcsInfrastructure`、`IUnitOfWork` 不存在）。

- [ ] **Step 3: 实现**

`src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj` 完整内容：

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore" Version="9.0.23" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="9.0.23">
      <PrivateAssets>all</PrivateAssets>
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
    <PackageReference Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="10.0.1" />
    <PackageReference Include="Pomelo.EntityFrameworkCore.MySql" Version="9.0.0" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\WcsDemo.Domain\WcsDemo.Domain.csproj" />
  </ItemGroup>

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

</Project>
```

创建 `D:\.net\WCSDemo\.config\dotnet-tools.json`：

```json
{
  "version": 1,
  "isRoot": true,
  "tools": {
    "dotnet-ef": {
      "version": "9.0.23",
      "commands": [
        "dotnet-ef"
      ],
      "rollForward": false
    }
  }
}
```

创建 `src/WcsDemo.Domain/Common/IUnitOfWork.cs`：

```csharp
namespace WcsDemo.Domain.Common;

/// <summary>工作单元：统一提交当前仓储变更。</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
```

创建 `src/WcsDemo.Infrastructure/Persistence/WcsDbContext.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>WCS + WMS 统一数据库上下文。</summary>
public sealed class WcsDbContext(DbContextOptions<WcsDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public DbSet<Item> Items => Set<Item>();

    public DbSet<Location> Locations => Set<Location>();

    public DbSet<Container> Containers => Set<Container>();

    public DbSet<MoveOrder> MoveOrders => Set<MoveOrder>();

    public DbSet<MoveOrderLine> MoveOrderLines => Set<MoveOrderLine>();

    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();

    public DbSet<InboundOrder> InboundOrders => Set<InboundOrder>();

    public DbSet<InboundOrderLine> InboundOrderLines => Set<InboundOrderLine>();

    public DbSet<OutboundOrder> OutboundOrders => Set<OutboundOrder>();

    public DbSet<OutboundOrderLine> OutboundOrderLines => Set<OutboundOrderLine>();

    public DbSet<TransferTask> TransferTasks => Set<TransferTask>();

    public DbSet<TaskStep> TaskSteps => Set<TaskStep>();

    public DbSet<TaskEvent> TaskEvents => Set<TaskEvent>();

    public DbSet<DeviceStateSnapshot> DeviceStateSnapshots => Set<DeviceStateSnapshot>();

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    public DbSet<LayoutVersion> LayoutVersions => Set<LayoutVersion>();

    public DbSet<GridCell> GridCells => Set<GridCell>();

    public DbSet<DeviceInstance> DeviceInstances => Set<DeviceInstance>();

    public DbSet<ChargingStation> ChargingStations => Set<ChargingStation>();

    public DbSet<BufferPosition> BufferPositions => Set<BufferPosition>();

    public DbSet<ChargingPolicy> ChargingPolicies => Set<ChargingPolicy>();

    public DbSet<SimulationSetting> SimulationSettings => Set<SimulationSetting>();

    public DbSet<OperationLog> OperationLogs => Set<OperationLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WcsDbContext).Assembly);

    Task<int> IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken) =>
        base.SaveChangesAsync(cancellationToken);
}
```

创建 `src/WcsDemo.Infrastructure/Persistence/WcsDbContextFactory.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>EF Core 设计时上下文工厂：迁移命令无需启动 WebApi。</summary>
public sealed class WcsDbContextFactory : IDesignTimeDbContextFactory<WcsDbContext>
{
    /// <summary>目标 MySQL 版本（与 Docker Compose 的 8.0 一致）。</summary>
    public static readonly MySqlServerVersion ServerVersion = new(new Version(8, 0, 36));

    public WcsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("WCS_DB_CONNECTION")
            ?? "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs";

        var options = new DbContextOptionsBuilder<WcsDbContext>()
            .UseMySql(connectionString, ServerVersion)
            .Options;

        return new WcsDbContext(options);
    }
}
```

创建 `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Infrastructure.Persistence;

namespace WcsDemo.Infrastructure;

/// <summary>基础设施注册：DbContext、仓储与工作单元。</summary>
public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddWcsInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("数据库连接串不能为空", nameof(connectionString));

        services.AddDbContext<WcsDbContext>(options =>
            options.UseMySql(connectionString, WcsDbContextFactory.ServerVersion));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<WcsDbContext>());

        return services;
    }
}
```

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests`
Expected: 4 个用例全部通过（模型 2 + 注册 2）。

Run: `dotnet tool restore`（在仓库根或解决方案目录执行均可）
Expected: 恢复 `dotnet-ef 9.0.23`；`dotnet ef --version` 输出 `Entity Framework Core .NET Command-line Tools 9.0.23`。

- [ ] **Step 5: 提交**

```bash
git add WcsDemoSolution.slnx .config src/WcsDemo.Domain src/WcsDemo.Infrastructure tests/WcsDemo.Infrastructure.Tests
git commit -m "feat: 搭建 EF Core 基础设施与数据库上下文"
```

---

### Task 8: WMS 仓储（接口、配置、实现与单测）

**Files:**
- Create: `src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`
- Create: `src/WcsDemo.Domain/Wms/Repositories/MoveOrderRepository.cs`
- Create: `src/WcsDemo.Domain/Wms/Repositories/OrderRepositories.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/DbTypes.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/MoveOrderConfiguration.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/OrderConfigurations.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/InventoryRepositories.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/MoveOrderRepository.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/OrderRepositories.cs`
- Modify: `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/WmsRepositoryTests.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/OrderRepositoryTests.cs`

**Interfaces:**
- Consumes: `WcsDbContext`、WMS 实体。
- Produces: `IItemRepository`、`ILocationRepository`、`IContainerRepository`、`IInventoryTransactionRepository`、`IMoveOrderRepository`、`IInboundOrderRepository`、`IOutboundOrderRepository`；对应 EF 实现与 DI 注册。

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Infrastructure.Tests/WmsRepositoryTests.cs`：

```csharp
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class ItemRepositoryTests
{
    [Fact]
    public async Task GetBySku_ReturnsItem()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ItemRepository(db);
        var item = new Item("SKU-001", "演示物料");
        await repository.AddAsync(item);
        await db.SaveChangesAsync();

        var found = await repository.GetBySkuAsync("SKU-001");

        Assert.NotNull(found);
        Assert.Equal(item.Id, found!.Id);
        Assert.Equal("演示物料", found.Name);
    }
}

public class LocationRepositoryTests
{
    [Fact]
    public async Task ListByStatus_ReturnsOnlyMatchingLocations()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new LocationRepository(db);
        var free = new Location("R1-C01-L1", 1, 1, 1);
        var occupied = new Location("R1-C02-L1", 1, 2, 1);
        occupied.Occupy();
        await repository.AddRangeAsync([free, occupied]);
        await db.SaveChangesAsync();

        var result = await repository.ListByStatusAsync(LocationStatus.Occupied);

        Assert.Single(result);
        Assert.Equal(occupied.Id, result[0].Id);
    }

    [Fact]
    public async Task GetByCode_ReturnsLocation()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new LocationRepository(db);
        await repository.AddRangeAsync([new Location("R1-C01-L1", 1, 1, 1)]);
        await db.SaveChangesAsync();

        var found = await repository.GetByCodeAsync("R1-C01-L1");

        Assert.NotNull(found);
        Assert.Equal(1, found!.Row);
    }
}

public class ContainerRepositoryTests
{
    [Fact]
    public async Task ListStagedByParentTask_ReturnsStagedContainersOfTask()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ContainerRepository(db);
        var staged = new Container("TRAY-1", 1, 5, 10);
        staged.StageTo(99, 10, 42);
        var other = new Container("TRAY-2", 1, 5, 11);
        other.StageTo(98, 11, 43);
        await repository.AddAsync(staged);
        await repository.AddAsync(other);
        await db.SaveChangesAsync();

        var result = await repository.ListStagedByParentTaskAsync(42);

        Assert.Single(result);
        Assert.Equal("TRAY-1", result[0].Barcode);
    }

    [Fact]
    public async Task GetByLocation_ReturnsContainer()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new ContainerRepository(db);
        var container = new Container("TRAY-1", 1, 5, 10);
        await repository.AddAsync(container);
        await db.SaveChangesAsync();

        var found = await repository.GetByLocationAsync(10);

        Assert.NotNull(found);
        Assert.Equal(container.Id, found!.Id);
    }
}

public class MoveOrderRepositoryTests
{
    [Fact]
    public async Task GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new MoveOrderRepository(db);
        var order = new MoveOrder("MV-0001");
        order.AddLine(1, 2, 3);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();

        var found = await repository.GetByNoAsync("MV-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
        Assert.Equal(3, found.Lines.Single().TargetLocationId);
    }

    [Fact]
    public async Task ListByStatus_ReturnsCreatedOrders()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new MoveOrderRepository(db);
        var created = new MoveOrder("MV-0001");
        var completed = new MoveOrder("MV-0002");
        completed.Start();
        completed.Complete();
        await repository.AddAsync(created);
        await repository.AddAsync(completed);
        await db.SaveChangesAsync();

        var result = await repository.ListByStatusAsync(MoveOrderStatus.Created);

        Assert.Single(result);
        Assert.Equal("MV-0001", result[0].OrderNo);
    }
}
```

创建 `tests/WcsDemo.Infrastructure.Tests/OrderRepositoryTests.cs`：

```csharp
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class OrderRepositoryTests
{
    [Fact]
    public async Task InboundOrder_GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new InboundOrderRepository(db);
        var order = new InboundOrder("IN-0001");
        order.AddLine(1, 10);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();

        var found = await repository.GetByNoAsync("IN-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
    }

    [Fact]
    public async Task OutboundOrder_GetByNo_IncludesLines()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new OutboundOrderRepository(db);
        var order = new OutboundOrder("OUT-0001");
        order.AddLine(1, 10);
        await repository.AddAsync(order);
        await db.SaveChangesAsync();

        var found = await repository.GetByNoAsync("OUT-0001");

        Assert.NotNull(found);
        Assert.Single(found!.Lines);
    }

    [Fact]
    public async Task InventoryTransactions_ListByContainer_NewestFirst()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new InventoryTransactionRepository(db);
        var older = new InventoryTransaction(
            InventoryTransactionType.Move, 1, 1, 7, 2, 3, null,
            new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc));
        var newer = new InventoryTransaction(
            InventoryTransactionType.Clearance, 1, 1, 7, 2, 99, "MV-1",
            new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc));
        await repository.AddAsync(older);
        await repository.AddAsync(newer);
        await db.SaveChangesAsync();

        var result = await repository.ListByContainerAsync(7);

        Assert.Equal(2, result.Count);
        Assert.Equal(InventoryTransactionType.Clearance, result[0].Type);
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests --filter "ItemRepositoryTests|LocationRepositoryTests|ContainerRepositoryTests|MoveOrderRepositoryTests|OrderRepositoryTests"`
Expected: 编译失败（仓储类型与实现不存在）。

- [x] **Step 3: 实现仓储接口（Domain）**

`src/WcsDemo.Domain/Wms/Repositories/InventoryRepositories.cs`：

```csharp
namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>物料仓储。</summary>
public interface IItemRepository
{
    Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default);

    Task AddAsync(Item item, CancellationToken cancellationToken = default);
}

/// <summary>库位仓储。</summary>
public interface ILocationRepository
{
    Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default);

    Task AddRangeAsync(IEnumerable<Location> locations, CancellationToken cancellationToken = default);
}

/// <summary>容器仓储。</summary>
public interface IContainerRepository
{
    Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(Container container, CancellationToken cancellationToken = default);
}

/// <summary>库存流水仓储。</summary>
public interface IInventoryTransactionRepository
{
    Task AddAsync(InventoryTransaction transaction, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default);
}
```

`src/WcsDemo.Domain/Wms/Repositories/MoveOrderRepository.cs`：

```csharp
namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>移库单仓储。</summary>
public interface IMoveOrderRepository
{
    Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default);

    Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default);
}
```

`src/WcsDemo.Domain/Wms/Repositories/OrderRepositories.cs`：

```csharp
namespace WcsDemo.Domain.Wms.Repositories;

/// <summary>入库单仓储。</summary>
public interface IInboundOrderRepository
{
    Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default);
}

/// <summary>出库单仓储。</summary>
public interface IOutboundOrderRepository
{
    Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default);

    Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default);
}
```

- [x] **Step 4: 实现 EF 配置**

`src/WcsDemo.Infrastructure/Persistence/Configurations/DbTypes.cs`：

```csharp
namespace WcsDemo.Infrastructure.Persistence.Configurations;

/// <summary>列类型约定。</summary>
internal static class DbTypes
{
    internal const string Json = "longtext";

    internal const string Timestamp = "datetime(6)";
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/InventoryConfigurations.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("Items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Sku).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Sku).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Specification).HasMaxLength(256);
    }
}

public sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.ToTable("Locations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.Code).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => x.Status);
    }
}

public sealed class ContainerConfiguration : IEntityTypeConfiguration<Container>
{
    public void Configure(EntityTypeBuilder<Container> builder)
    {
        builder.ToTable("Containers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Barcode).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Barcode).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.LocationId);
        builder.HasIndex(x => x.StagingLocationId);
        builder.HasIndex(x => x.StagedByTaskId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InventoryTransactionConfiguration : IEntityTypeConfiguration<InventoryTransaction>
{
    public void Configure(EntityTypeBuilder<InventoryTransaction> builder)
    {
        builder.ToTable("InventoryTransactions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.OrderNo).HasMaxLength(32);
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.OccurredAt);
        builder.HasIndex(x => x.ContainerId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/MoveOrderConfiguration.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class MoveOrderConfiguration : IEntityTypeConfiguration<MoveOrder>
{
    public void Configure(EntityTypeBuilder<MoveOrder> builder)
    {
        builder.ToTable("MoveOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.ParentTaskId);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.MoveOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class MoveOrderLineConfiguration : IEntityTypeConfiguration<MoveOrderLine>
{
    public void Configure(EntityTypeBuilder<MoveOrderLine> builder)
    {
        builder.ToTable("MoveOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.MoveOrderId);
        builder.HasIndex(x => x.ContainerId);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/OrderConfigurations.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wms;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class InboundOrderConfiguration : IEntityTypeConfiguration<InboundOrder>
{
    public void Configure(EntityTypeBuilder<InboundOrder> builder)
    {
        builder.ToTable("InboundOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.InboundOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class InboundOrderLineConfiguration : IEntityTypeConfiguration<InboundOrderLine>
{
    public void Configure(EntityTypeBuilder<InboundOrderLine> builder)
    {
        builder.ToTable("InboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.InboundOrderId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class OutboundOrderConfiguration : IEntityTypeConfiguration<OutboundOrder>
{
    public void Configure(EntityTypeBuilder<OutboundOrder> builder)
    {
        builder.ToTable("OutboundOrders");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.OrderNo).IsUnique();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => x.Status);
        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.OutboundOrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class OutboundOrderLineConfiguration : IEntityTypeConfiguration<OutboundOrderLine>
{
    public void Configure(EntityTypeBuilder<OutboundOrderLine> builder)
    {
        builder.ToTable("OutboundOrderLines");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.OutboundOrderId);
        builder.HasIndex(x => x.ContainerId);
        builder.HasOne<Item>()
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [x] **Step 5: 实现仓储并注册 DI**

`src/WcsDemo.Infrastructure/Persistence/Repositories/InventoryRepositories.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class ItemRepository(WcsDbContext db) : IItemRepository
{
    public Task<Item?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Item?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default) =>
        db.Items.FirstOrDefaultAsync(x => x.Sku == sku, cancellationToken);

    public async Task AddAsync(Item item, CancellationToken cancellationToken = default) =>
        await db.Items.AddAsync(item, cancellationToken);
}

public sealed class LocationRepository(WcsDbContext db) : ILocationRepository
{
    public Task<Location?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Location?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        db.Locations.FirstOrDefaultAsync(x => x.Code == code, cancellationToken);

    public async Task<IReadOnlyList<Location>> ListByStatusAsync(
        LocationStatus status,
        CancellationToken cancellationToken = default) =>
        await db.Locations
            .Where(x => x.Status == status)
            .OrderBy(x => x.Layer).ThenBy(x => x.Row).ThenBy(x => x.Column)
            .ToListAsync(cancellationToken);

    public async Task AddRangeAsync(
        IEnumerable<Location> locations,
        CancellationToken cancellationToken = default) =>
        await db.Locations.AddRangeAsync(locations, cancellationToken);
}

public sealed class ContainerRepository(WcsDbContext db) : IContainerRepository
{
    public Task<Container?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<Container?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.Barcode == barcode, cancellationToken);

    public Task<Container?> GetByLocationAsync(long locationId, CancellationToken cancellationToken = default) =>
        db.Containers.FirstOrDefaultAsync(x => x.LocationId == locationId, cancellationToken);

    public async Task<IReadOnlyList<Container>> ListStagedByParentTaskAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.Containers
            .Where(x => x.Status == ContainerStatus.Staged && x.StagedByTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(Container container, CancellationToken cancellationToken = default) =>
        await db.Containers.AddAsync(container, cancellationToken);
}

public sealed class InventoryTransactionRepository(WcsDbContext db) : IInventoryTransactionRepository
{
    public async Task AddAsync(
        InventoryTransaction transaction,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions.AddAsync(transaction, cancellationToken);

    public async Task<IReadOnlyList<InventoryTransaction>> ListByContainerAsync(
        long containerId,
        CancellationToken cancellationToken = default) =>
        await db.InventoryTransactions
            .Where(x => x.ContainerId == containerId)
            .OrderByDescending(x => x.OccurredAt)
            .ToListAsync(cancellationToken);
}
```

`src/WcsDemo.Infrastructure/Persistence/Repositories/MoveOrderRepository.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class MoveOrderRepository(WcsDbContext db) : IMoveOrderRepository
{
    public Task<MoveOrder?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<MoveOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.MoveOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    public async Task<IReadOnlyList<MoveOrder>> ListByStatusAsync(
        MoveOrderStatus status,
        CancellationToken cancellationToken = default) =>
        await db.MoveOrders
            .Where(x => x.Status == status)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(MoveOrder order, CancellationToken cancellationToken = default) =>
        await db.MoveOrders.AddAsync(order, cancellationToken);
}
```

`src/WcsDemo.Infrastructure/Persistence/Repositories/OrderRepositories.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wms;
using WcsDemo.Domain.Wms.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class InboundOrderRepository(WcsDbContext db) : IInboundOrderRepository
{
    public Task<InboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.InboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    public async Task AddAsync(InboundOrder order, CancellationToken cancellationToken = default) =>
        await db.InboundOrders.AddAsync(order, cancellationToken);
}

public sealed class OutboundOrderRepository(WcsDbContext db) : IOutboundOrderRepository
{
    public Task<OutboundOrder?> GetByNoAsync(string orderNo, CancellationToken cancellationToken = default) =>
        db.OutboundOrders
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.OrderNo == orderNo, cancellationToken);

    public async Task AddAsync(OutboundOrder order, CancellationToken cancellationToken = default) =>
        await db.OutboundOrders.AddAsync(order, cancellationToken);
}
```

在 `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs` 增加 using 与注册：

```csharp
using WcsDemo.Domain.Wms.Repositories;
using WcsDemo.Infrastructure.Persistence.Repositories;
```

并在 `AddScoped<IUnitOfWork>(...)` 之后加入：

```csharp
        services.AddScoped<IItemRepository, ItemRepository>();
        services.AddScoped<ILocationRepository, LocationRepository>();
        services.AddScoped<IContainerRepository, ContainerRepository>();
        services.AddScoped<IInventoryTransactionRepository, InventoryTransactionRepository>();
        services.AddScoped<IMoveOrderRepository, MoveOrderRepository>();
        services.AddScoped<IInboundOrderRepository, InboundOrderRepository>();
        services.AddScoped<IOutboundOrderRepository, OutboundOrderRepository>();
```

- [x] **Step 6: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests`
Expected: 全部通过（4 + 10 = 14 个用例）。

- [x] **Step 7: 提交**

```bash
git add src/WcsDemo.Domain src/WcsDemo.Infrastructure tests/WcsDemo.Infrastructure.Tests
git commit -m "feat: 添加 WMS 仓储与 EF 映射"
```

---

### Task 9: WCS、布局与系统仓储（接口、配置、实现与单测）

**Files:**
- Create: `src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`
- Create: `src/WcsDemo.Domain/Wcs/Repositories/DeviceStateSnapshotRepository.cs`
- Create: `src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs`
- Create: `src/WcsDemo.Domain/System/Repositories/IOperationLogRepository.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/TaskConfigurations.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/DeviceStateSnapshotConfiguration.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/LayoutConfigurations.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Configurations/OperationLogConfiguration.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/DeviceStateSnapshotRepository.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Repositories/OperationLogRepository.cs`
- Modify: `src/WcsDemo.Infrastructure/InfrastructureServiceCollectionExtensions.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`
- Create: `tests/WcsDemo.Infrastructure.Tests/LayoutAndSnapshotRepositoryTests.cs`

**Interfaces:**
- Consumes: `WcsDbContext`、WCS/布局实体、`OperationLog`（任务 1 已创建）。
- Produces: `ITransferTaskRepository`（`ListQueuedAsync` 按优先级降序、同优先级按 Id 升序）、`ITaskStepRepository`、`ITaskEventRepository`、`IDeviceStateSnapshotRepository`（`UpsertAsync` 已存在时复制状态）、`ILayoutRepository`、`IOperationLogRepository`；DI 注册。

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Infrastructure.Tests/TaskRepositoryTests.cs`：

```csharp
using WcsDemo.Domain.Wcs;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class TaskRepositoryTests
{
    [Fact]
    public async Task ListQueuedAsync_OrdersByPriorityThenId()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var low = new TransferTask("TASK-L", TransferTaskType.Inbound, 1, "A", "B");
        var high1 = new TransferTask("TASK-H1", TransferTaskType.Clearance, 100, "A", "B");
        var high2 = new TransferTask("TASK-H2", TransferTaskType.Move, 100, "A", "B");
        await repository.AddAsync(low);
        await repository.AddAsync(high1);
        await repository.AddAsync(high2);
        await db.SaveChangesAsync();

        var result = await repository.ListQueuedAsync();

        Assert.Equal(new[] { "TASK-H1", "TASK-H2", "TASK-L" }, result.Select(x => x.TaskNo));
    }

    [Fact]
    public async Task ListChildrenAsync_ReturnsChildTasks()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TransferTaskRepository(db);
        var parent = new TransferTask("TASK-P", TransferTaskType.Move, 10, "A", "B");
        await repository.AddAsync(parent);
        await db.SaveChangesAsync();
        var child = new TransferTask(
            "TASK-C", TransferTaskType.Clearance, 100, "A", "B", parentTaskId: parent.Id);
        await repository.AddAsync(child);
        await db.SaveChangesAsync();

        var result = await repository.ListChildrenAsync(parent.Id);

        Assert.Single(result);
        Assert.Equal("TASK-C", result[0].TaskNo);
    }

    [Fact]
    public async Task TaskSteps_ListByTask_OrdersBySegment()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TaskStepRepository(db);
        await repository.AddAsync(new TaskStep(1, "SHUTTLE-01", "MoveTo", "{}", 2, null, null, null, null, null, null, null));
        await repository.AddAsync(new TaskStep(1, "SHUTTLE-01", "MoveTo", "{}", 1, null, null, null, null, null, null, null));
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(1);

        Assert.Equal(new[] { 1, 2 }, result.Select(x => x.SegmentIndex));
    }

    [Fact]
    public async Task TaskEvents_ListByTask_OrdersByOccurredAt()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new TaskEventRepository(db);
        await repository.AddAsync(new TaskEvent(1, TaskEventType.Reroute, "改道"));
        await repository.AddAsync(new TaskEvent(1, TaskEventType.Fault, "故障"));
        await db.SaveChangesAsync();

        var result = await repository.ListByTaskAsync(1);

        Assert.Equal(2, result.Count);
    }
}
```

创建 `tests/WcsDemo.Infrastructure.Tests/LayoutAndSnapshotRepositoryTests.cs`：

```csharp
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class DeviceStateSnapshotRepositoryTests
{
    [Fact]
    public async Task Upsert_InsertsThenUpdates()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new DeviceStateSnapshotRepository(db);
        var snapshot = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        snapshot.Update(DeviceRunState.Idle, 80, 1, 1, 1, false, false, null);

        await repository.UpsertAsync(snapshot);
        await db.SaveChangesAsync();

        var created = await repository.GetAsync("SHUTTLE-01");
        Assert.NotNull(created);
        Assert.Equal(DeviceRunState.Idle, created!.State);

        var changed = new DeviceStateSnapshot("SHUTTLE-01", DeviceKind.Shuttle);
        changed.Update(DeviceRunState.Busy, 79, 2, 2, 2, true, false, null);
        await repository.UpsertAsync(changed);
        await db.SaveChangesAsync();

        var updated = await repository.GetAsync("SHUTTLE-01");
        Assert.NotNull(updated);
        Assert.Equal(DeviceRunState.Busy, updated!.State);
        Assert.Equal(2, updated.Row);
        Assert.True(updated.IsLoaded);
        Assert.Single(await repository.ListAsync());
    }
}

public class LayoutRepositoryTests
{
    [Fact]
    public async Task GetLatestVersion_ReturnsHighestVersion()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();

        var repository = new LayoutRepository(db);
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 1, """{"v":1}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 3, """{"v":3}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 2, """{"v":2}"""));
        await db.SaveChangesAsync();

        var latest = await repository.GetLatestVersionAsync(warehouse.Id);

        Assert.NotNull(latest);
        Assert.Equal(3, latest!.VersionNumber);
    }

    [Fact]
    public async Task GetVersion_ReturnsRequestedVersion()
    {
        using var db = TestDbContexts.InMemory();
        var warehouse = new Warehouse("一号库", 3, 4, 2);
        await db.Warehouses.AddAsync(warehouse);
        await db.SaveChangesAsync();
        var repository = new LayoutRepository(db);
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 1, """{"v":1}"""));
        await repository.AddVersionAsync(new LayoutVersion(warehouse.Id, 2, """{"v":2}"""));
        await db.SaveChangesAsync();

        var version = await repository.GetVersionAsync(warehouse.Id, 1);

        Assert.NotNull(version);
        Assert.Equal("""{"v":1}""", version!.SnapshotJson);
    }
}

public class OperationLogRepositoryTests
{
    [Fact]
    public async Task ListRecent_ReturnsNewestFirst()
    {
        using var db = TestDbContexts.InMemory();
        var repository = new OperationLogRepository(db);
        await repository.AddAsync(new OperationLog("Clearance", "清障完成", "admin"));
        await repository.AddAsync(new OperationLog("Move", "移库完成", "admin"));
        await repository.AddAsync(new OperationLog("Fault", "设备故障", "system"));
        await db.SaveChangesAsync();

        var result = await repository.ListRecentAsync(2);

        Assert.Equal(2, result.Count);
        Assert.Equal("Fault", result[0].Category);
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests --filter "TaskRepositoryTests|DeviceStateSnapshotRepositoryTests|LayoutRepositoryTests|OperationLogRepositoryTests"`
Expected: 编译失败（仓储与 `OperationLog` 仓储不存在）。

- [x] **Step 3: 实现仓储接口（Domain）**

`src/WcsDemo.Domain/Wcs/Repositories/TaskRepositories.cs`：

```csharp
namespace WcsDemo.Domain.Wcs.Repositories;

/// <summary>WCS 任务仓储。</summary>
public interface ITransferTaskRepository
{
    Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default);

    /// <summary>排队任务：优先级降序，同优先级按创建顺序（Id 升序）。</summary>
    Task<IReadOnlyList<TransferTask>> ListQueuedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(TransferTask task, CancellationToken cancellationToken = default);
}

/// <summary>任务步骤仓储。</summary>
public interface ITaskStepRepository
{
    Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(TaskStep step, CancellationToken cancellationToken = default);
}

/// <summary>任务事件仓储。</summary>
public interface ITaskEventRepository
{
    Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default);

    Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default);
}
```

`src/WcsDemo.Domain/Wcs/Repositories/DeviceStateSnapshotRepository.cs`：

```csharp
namespace WcsDemo.Domain.Wcs.Repositories;

/// <summary>设备状态快照仓储（每台设备一行）。</summary>
public interface IDeviceStateSnapshotRepository
{
    Task<IReadOnlyList<DeviceStateSnapshot>> ListAsync(CancellationToken cancellationToken = default);

    Task<DeviceStateSnapshot?> GetAsync(string deviceId, CancellationToken cancellationToken = default);

    /// <summary>不存在则插入；已存在则用传入快照覆盖其状态字段。</summary>
    Task UpsertAsync(DeviceStateSnapshot snapshot, CancellationToken cancellationToken = default);
}
```

`src/WcsDemo.Domain/Layout/Repositories/ILayoutRepository.cs`：

```csharp
namespace WcsDemo.Domain.Layout.Repositories;

/// <summary>仓库与布局版本仓储。</summary>
public interface ILayoutRepository
{
    Task<Warehouse?> GetWarehouseAsync(long warehouseId, CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default);

    Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default);

    Task AddVersionAsync(LayoutVersion version, CancellationToken cancellationToken = default);
}
```

`src/WcsDemo.Domain/System/Repositories/IOperationLogRepository.cs`（`OperationLog` 实体已在任务 1 创建）：

```csharp
namespace WcsDemo.Domain.System.Repositories;

/// <summary>操作日志仓储。</summary>
public interface IOperationLogRepository
{
    Task AddAsync(OperationLog log, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default);
}
```

- [x] **Step 4: 实现 EF 配置**

`src/WcsDemo.Infrastructure/Persistence/Configurations/TaskConfigurations.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class TransferTaskConfiguration : IEntityTypeConfiguration<TransferTask>
{
    public void Configure(EntityTypeBuilder<TransferTask> builder)
    {
        builder.ToTable("TransferTasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TaskNo).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.TaskNo).IsUnique();
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.SourceCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.TargetCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.OrderNo).HasMaxLength(32);
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.Property(x => x.StartedAt).HasColumnType(DbTypes.Timestamp);
        builder.Property(x => x.FinishedAt).HasColumnType(DbTypes.Timestamp);
        builder.HasIndex(x => new { x.Status, x.Priority });
        builder.HasIndex(x => x.ParentTaskId);
        builder.HasIndex(x => x.OrderNo);
        builder.HasIndex(x => x.CreatedAt);
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.ParentTaskId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class TaskStepConfiguration : IEntityTypeConfiguration<TaskStep>
{
    public void Configure(EntityTypeBuilder<TaskStep> builder)
    {
        builder.ToTable("TaskSteps");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Command).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ArgsJson).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.ResourceKey).HasMaxLength(64);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.ErrorCode).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.Property(x => x.StartedAt).HasColumnType(DbTypes.Timestamp);
        builder.Property(x => x.FinishedAt).HasColumnType(DbTypes.Timestamp);
        builder.HasIndex(x => new { x.TransferTaskId, x.SegmentIndex });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TaskEventConfiguration : IEntityTypeConfiguration<TaskEvent>
{
    public void Configure(EntityTypeBuilder<TaskEvent> builder)
    {
        builder.ToTable("TaskEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.Detail).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => new { x.TransferTaskId, x.OccurredAt });
        builder.HasOne<TransferTask>()
            .WithMany()
            .HasForeignKey(x => x.TransferTaskId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/DeviceStateSnapshotConfiguration.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Wcs;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class DeviceStateSnapshotConfiguration : IEntityTypeConfiguration<DeviceStateSnapshot>
{
    public void Configure(EntityTypeBuilder<DeviceStateSnapshot> builder)
    {
        builder.ToTable("DeviceStateSnapshots");
        builder.HasKey(x => x.DeviceId);
        builder.Property(x => x.DeviceId).HasMaxLength(32);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.HoistId).HasMaxLength(32);
        builder.Property(x => x.UpdatedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.UpdatedAt);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/LayoutConfigurations.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => x.Name);
    }
}

public sealed class LayoutVersionConfiguration : IEntityTypeConfiguration<LayoutVersion>
{
    public void Configure(EntityTypeBuilder<LayoutVersion> builder)
    {
        builder.ToTable("LayoutVersions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SnapshotJson).HasColumnType(DbTypes.Json).IsRequired();
        builder.Property(x => x.PublishedAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => new { x.WarehouseId, x.VersionNumber }).IsUnique();
        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GridCellConfiguration : IEntityTypeConfiguration<GridCell>
{
    public void Configure(EntityTypeBuilder<GridCell> builder)
    {
        builder.ToTable("GridCells");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.Connectivity).HasConversion<int>();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DeviceInstanceConfiguration : IEntityTypeConfiguration<DeviceInstance>
{
    public void Configure(EntityTypeBuilder<DeviceInstance> builder)
    {
        builder.ToTable("DeviceInstances");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DeviceId).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.DeviceId }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Port }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ChargingStationConfiguration : IEntityTypeConfiguration<ChargingStation>
{
    public void Configure(EntityTypeBuilder<ChargingStation> builder)
    {
        builder.ToTable("ChargingStations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BufferPositionConfiguration : IEntityTypeConfiguration<BufferPosition>
{
    public void Configure(EntityTypeBuilder<BufferPosition> builder)
    {
        builder.ToTable("BufferPositions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.LayoutVersionId, x.Layer, x.Row, x.Column }).IsUnique();
        builder.HasOne<LayoutVersion>()
            .WithMany()
            .HasForeignKey(x => x.LayoutVersionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/SettingsConfigurations.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.Layout;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class ChargingPolicyConfiguration : IEntityTypeConfiguration<ChargingPolicy>
{
    public void Configure(EntityTypeBuilder<ChargingPolicy> builder)
    {
        builder.ToTable("ChargingPolicies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ChargeTaskPriority).HasConversion<string>().HasMaxLength(16).IsRequired();
    }
}

public sealed class SimulationSettingConfiguration : IEntityTypeConfiguration<SimulationSetting>
{
    public void Configure(EntityTypeBuilder<SimulationSetting> builder)
    {
        builder.ToTable("SimulationSettings");
        builder.HasKey(x => x.Id);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Configurations/OperationLogConfiguration.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WcsDemo.Domain.System;

namespace WcsDemo.Infrastructure.Persistence.Configurations;

public sealed class OperationLogConfiguration : IEntityTypeConfiguration<OperationLog>
{
    public void Configure(EntityTypeBuilder<OperationLog> builder)
    {
        builder.ToTable("OperationLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Category).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(1024).IsRequired();
        builder.Property(x => x.UserName).HasMaxLength(64);
        builder.Property(x => x.OccurredAt).HasColumnType(DbTypes.Timestamp).IsRequired();
        builder.HasIndex(x => x.OccurredAt);
    }
}
```

- [x] **Step 5: 实现仓储并注册 DI**

`src/WcsDemo.Infrastructure/Persistence/Repositories/TaskRepositories.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class TransferTaskRepository(WcsDbContext db) : ITransferTaskRepository
{
    public Task<TransferTask?> GetByIdAsync(long id, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<TransferTask?> GetByNoAsync(string taskNo, CancellationToken cancellationToken = default) =>
        db.TransferTasks.FirstOrDefaultAsync(x => x.TaskNo == taskNo, cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListQueuedAsync(
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.Status == TransferTaskStatus.Queued)
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TransferTask>> ListChildrenAsync(
        long parentTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TransferTasks
            .Where(x => x.ParentTaskId == parentTaskId)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TransferTask task, CancellationToken cancellationToken = default) =>
        await db.TransferTasks.AddAsync(task, cancellationToken);
}

public sealed class TaskStepRepository(WcsDbContext db) : ITaskStepRepository
{
    public async Task<IReadOnlyList<TaskStep>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskSteps
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.SegmentIndex)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TaskStep step, CancellationToken cancellationToken = default) =>
        await db.TaskSteps.AddAsync(step, cancellationToken);
}

public sealed class TaskEventRepository(WcsDbContext db) : ITaskEventRepository
{
    public async Task<IReadOnlyList<TaskEvent>> ListByTaskAsync(
        long transferTaskId,
        CancellationToken cancellationToken = default) =>
        await db.TaskEvents
            .Where(x => x.TransferTaskId == transferTaskId)
            .OrderBy(x => x.OccurredAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(TaskEvent taskEvent, CancellationToken cancellationToken = default) =>
        await db.TaskEvents.AddAsync(taskEvent, cancellationToken);
}
```

`src/WcsDemo.Infrastructure/Persistence/Repositories/DeviceStateSnapshotRepository.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wcs.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class DeviceStateSnapshotRepository(WcsDbContext db) : IDeviceStateSnapshotRepository
{
    public async Task<IReadOnlyList<DeviceStateSnapshot>> ListAsync(
        CancellationToken cancellationToken = default) =>
        await db.DeviceStateSnapshots
            .OrderBy(x => x.DeviceId)
            .ToListAsync(cancellationToken);

    public Task<DeviceStateSnapshot?> GetAsync(
        string deviceId,
        CancellationToken cancellationToken = default) =>
        db.DeviceStateSnapshots.FirstOrDefaultAsync(x => x.DeviceId == deviceId, cancellationToken);

    public async Task UpsertAsync(
        DeviceStateSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.DeviceStateSnapshots
            .FirstOrDefaultAsync(x => x.DeviceId == snapshot.DeviceId, cancellationToken);

        if (existing is null)
        {
            await db.DeviceStateSnapshots.AddAsync(snapshot, cancellationToken);
            return;
        }

        existing.Update(
            snapshot.State,
            snapshot.BatteryLevel,
            snapshot.Row,
            snapshot.Column,
            snapshot.Layer,
            snapshot.IsLoaded,
            snapshot.InHoist,
            snapshot.HoistId);
    }
}
```

`src/WcsDemo.Infrastructure/Persistence/Repositories/LayoutRepository.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.Layout.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class LayoutRepository(WcsDbContext db) : ILayoutRepository
{
    public Task<Warehouse?> GetWarehouseAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.Warehouses.FirstOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);

    public Task<LayoutVersion?> GetLatestVersionAsync(
        long warehouseId,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions
            .Where(x => x.WarehouseId == warehouseId)
            .OrderByDescending(x => x.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<LayoutVersion?> GetVersionAsync(
        long warehouseId,
        int versionNumber,
        CancellationToken cancellationToken = default) =>
        db.LayoutVersions.FirstOrDefaultAsync(
            x => x.WarehouseId == warehouseId && x.VersionNumber == versionNumber,
            cancellationToken);

    public async Task AddVersionAsync(
        LayoutVersion version,
        CancellationToken cancellationToken = default) =>
        await db.LayoutVersions.AddAsync(version, cancellationToken);
}
```

`src/WcsDemo.Infrastructure/Persistence/Repositories/OperationLogRepository.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.System;
using WcsDemo.Domain.System.Repositories;

namespace WcsDemo.Infrastructure.Persistence.Repositories;

public sealed class OperationLogRepository(WcsDbContext db) : IOperationLogRepository
{
    public async Task AddAsync(OperationLog log, CancellationToken cancellationToken = default) =>
        await db.OperationLogs.AddAsync(log, cancellationToken);

    public async Task<IReadOnlyList<OperationLog>> ListRecentAsync(
        int take,
        CancellationToken cancellationToken = default) =>
        await db.OperationLogs
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
}
```

在 `InfrastructureServiceCollectionExtensions.AddWcsInfrastructure` 中追加 using 与注册：

```csharp
using WcsDemo.Domain.Layout.Repositories;
using WcsDemo.Domain.System.Repositories;
using WcsDemo.Domain.Wcs.Repositories;
```

```csharp
        services.AddScoped<ITransferTaskRepository, TransferTaskRepository>();
        services.AddScoped<ITaskStepRepository, TaskStepRepository>();
        services.AddScoped<ITaskEventRepository, TaskEventRepository>();
        services.AddScoped<IDeviceStateSnapshotRepository, DeviceStateSnapshotRepository>();
        services.AddScoped<ILayoutRepository, LayoutRepository>();
        services.AddScoped<IOperationLogRepository, OperationLogRepository>();
```

- [x] **Step 6: 运行测试确认通过**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests`
Expected: 全部通过（14 + 8 = 22 个用例）。

- [x] **Step 7: 提交**

```bash
git add src/WcsDemo.Domain src/WcsDemo.Infrastructure tests/WcsDemo.Infrastructure.Tests
git commit -m "feat: 添加 WCS、布局与系统仓储"
```

---

### Task 10: 初始迁移与宿主接线

**Files:**
- Create: `tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`
- Create: `src/WcsDemo.Infrastructure/Persistence/Migrations/*`（`dotnet ef` 生成）
- Modify: `src/WcsDemoWebApi/Program.cs`
- Modify: `src/WcsDemoWebApi/appsettings.json`

**Interfaces:**
- Consumes: 任务 7–9 的 DbContext、配置与仓储。
- Produces: `InitialCreate` 迁移；WebApi 启动时注册 `WcsDbContext`（不自动迁移，避免无数据库时启动失败）。

- [x] **Step 1: 写失败测试**

创建 `tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs`：

```csharp
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class MigrationTests
{
    [Fact]
    public void Migrations_ContainInitialCreate()
    {
        using var db = TestDbContexts.MySql();

        var migrations = db.Database.GetMigrations().ToList();

        Assert.Contains(migrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void CreateScript_ContainsAllTables()
    {
        using var db = TestDbContexts.MySql();
        var script = db.Database.GenerateCreateScript();

        var tables = new[]
        {
            "Items", "Locations", "Containers",
            "MoveOrders", "MoveOrderLines", "InventoryTransactions",
            "InboundOrders", "InboundOrderLines", "OutboundOrders", "OutboundOrderLines",
            "TransferTasks", "TaskSteps", "TaskEvents", "DeviceStateSnapshots",
            "Warehouses", "LayoutVersions", "GridCells", "DeviceInstances",
            "ChargingStations", "BufferPositions", "ChargingPolicies", "SimulationSettings",
            "OperationLogs",
        };

        foreach (var table in tables)
            Assert.Contains($"`{table}`", script);
    }
}
```

- [x] **Step 2: 运行测试确认失败**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests --filter MigrationTests`
Expected: `Migrations_ContainInitialCreate` 失败（迁移列表为空）；`CreateScript_ContainsAllTables` 可能通过（模型已完整）。

- [x] **Step 3: 生成迁移**

在仓库根执行（本地工具清单会向上查找）：

```bash
dotnet tool restore
dotnet ef migrations add InitialCreate --project WcsDemoSolution/src/WcsDemo.Infrastructure --startup-project WcsDemoSolution/src/WcsDemo.Infrastructure --output-dir Persistence/Migrations
```

Expected: 在 `WcsDemoSolution/src/WcsDemo.Infrastructure/Persistence/Migrations/` 下生成 `<时间戳>_InitialCreate.cs`、`<时间戳>_InitialCreate.Designer.cs` 与 `WcsDbContextModelSnapshot.cs`；命令无错误。

> 若提示找不到 `dotnet ef`，先在仓库根执行 `dotnet tool restore`；若本机缺少 .NET 8/9 运行时，安装后再执行。
> 若 `dotnet ef` 无法加载 net10.0 启动项目，先在仓库根执行 `dotnet tool update dotnet-ef --version 11.0.0` 再重试（较新的工具向下兼容 EF Core 9 运行时），并在报告里记录实际使用的工具版本。

- [x] **Step 4: 宿主接线**

`src/WcsDemoWebApi/Program.cs` 完整内容：

```csharp
using WcsDemo.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("WcsDatabase")
    ?? throw new InvalidOperationException("缺少连接串 ConnectionStrings:WcsDatabase");

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddWcsInfrastructure(connectionString);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
```

`src/WcsDemoWebApi/appsettings.json` 完整内容：

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*",
  "ConnectionStrings": {
    "WcsDatabase": "server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs"
  }
}
```

- [x] **Step 5: 运行测试与构建**

Run: `dotnet test tests/WcsDemo.Infrastructure.Tests`
Expected: 全部通过（22 + 2 = 24 个用例）。

Run: `dotnet build WcsDemoSolution.slnx`
Expected: 0 警告、0 错误。

Run: `dotnet test WcsDemoSolution.slnx`
Expected: 全部通过（无需启动 MySQL；DbContext 不建立连接）。

- [x] **Step 6: 提交**

```bash
git add src/WcsDemo.Infrastructure/Persistence/Migrations src/WcsDemoWebApi/Program.cs src/WcsDemoWebApi/appsettings.json tests/WcsDemo.Infrastructure.Tests/MigrationTests.cs
git commit -m "feat: 添加初始迁移并接线 WebApi 数据访问"
```

---

### Task 11: 收尾与验收

**Files:**
- Modify: `WcsDemoSolution/docs/progress.md`
- Modify: `CLAUDE.md`
- 无代码新增

**Interfaces:**
- Consumes: 任务 1–10 全部交付。
- Produces: 阶段 3 验收结论与阶段 4 交接信息。

- [ ] **Step 1: 全量验证**

Run: `dotnet build WcsDemoSolution.slnx`
Run: `dotnet test WcsDemoSolution.slnx`
Expected: 构建 0 警告；全部测试通过，记录实际测试数（Contracts 29 + DeviceSimulator 78 + Domain + Infrastructure）。

- [ ] **Step 2: 更新 `WcsDemoSolution/docs/progress.md`**

- 阶段总览：阶段 3 改为 ✅ 完成，注明日期 2026年11月25日、`main` 提交号、测试数。
- 当前状态：阶段 3 交付要点（领域实体与状态机、23 张表的 EF 映射、WMS/WCS/布局/系统仓储、InMemory 仓储单测、`InitialCreate` 迁移、WebApi DI 接线）；下一步为「生成阶段 4（WMS 模块 + REST API + 认证）实施计划」，暂不编码。
- 待办 / 技术债：新增并保留以下条目：
  - EF Core 9.0.23 + Pomelo 9.0.0（Pomelo 尚不支持 EF Core 10；升级时同步迁移）
  - 未加行版本/乐观锁（阶段 5 单调度循环期评估）
  - 仓储单测使用 EF Core InMemory，尚无 MySQL 真实集成测试（阶段 8 Docker）
  - 未单列 `Hoists` 表（提升机由 `DeviceInstances` + `HoistAccess` 表达）
  - Identity 用户/角色表延后到阶段 4
  - 迁移未在启动时自动执行（阶段 8 统一初始化）
- 新增「关键裁决记录（阶段 3）」：EF 版本回退、Hoists 表合并、枚举字符串存储、Domain.DeviceKind 与 Contracts.DeviceType 分离、R-D1（`DeviceKind` 由任务 5 提前创建）。
- 新会话启动清单：下一阶段计划待生成。

- [ ] **Step 3: 更新 `CLAUDE.md`**

- 「当前阶段（2026年11月25日）」改为：阶段 1、2、2.5、3 已完成并提交 `main`，测试数；阶段 3 交付摘要；下一步生成阶段 4 计划；暂不编码。
- 技术栈行补充：数据库访问使用 EF Core 9 + Pomelo 9（MySQL 8），因 Pomelo 尚未支持 EF Core 10。
- 其余章节保持不变。

- [ ] **Step 4: 提交**

```bash
git add WcsDemoSolution/docs/progress.md CLAUDE.md
git commit -m "docs: 阶段 3 收尾"
```

---

## 自审清单（执行前）

- [ ] 每个任务的测试先失败、再实现、再通过
- [ ] `WcsDemo.Domain` 无任何 PackageReference / ProjectReference
- [ ] 所有实体属性 `private set`，状态迁移只经方法；`DomainException` 覆盖非法迁移
- [ ] `WcsDbContext` 的 23 个 `DbSet` 与实体一一对应
- [ ] EF 配置：枚举字符串、JSON `longtext`、时间 `datetime(6)`、唯一索引与外键删除行为符合计划
- [ ] 仓储接口不暴露 `IQueryable`；`ListQueuedAsync` 排序与规格一致
- [ ] `DeviceStateSnapshot.UpsertAsync` 已存在时复制状态而非重复插入
- [ ] 迁移由设计时工厂生成，文件提交完整（含 Designer 与 Snapshot）
- [ ] WebApi 注册 Infrastructure 但不在启动时连接数据库
- [ ] 文档中的测试数、提交号与实际一致




