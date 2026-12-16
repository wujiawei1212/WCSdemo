using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>WCS + WMS + Identity 统一数据库上下文，并实现 <see cref="IUnitOfWork"/> 事务协调边界。</summary>
public sealed class WcsDbContext(DbContextOptions<WcsDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IUnitOfWork
{
    /// <summary>WMS 物料主数据。</summary>
    public DbSet<Item> Items => Set<Item>();

    /// <summary>WMS 货位主数据。</summary>
    public DbSet<Location> Locations => Set<Location>();

    /// <summary>WMS 料箱/托盘容器库存。</summary>
    public DbSet<Container> Containers => Set<Container>();

    /// <summary>WMS 移库单主表。</summary>
    public DbSet<MoveOrder> MoveOrders => Set<MoveOrder>();

    /// <summary>WMS 移库单明细行。</summary>
    public DbSet<MoveOrderLine> MoveOrderLines => Set<MoveOrderLine>();

    /// <summary>WMS 库存流水账。</summary>
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();

    /// <summary>WMS 入库单主表。</summary>
    public DbSet<InboundOrder> InboundOrders => Set<InboundOrder>();

    /// <summary>WMS 入库单明细行。</summary>
    public DbSet<InboundOrderLine> InboundOrderLines => Set<InboundOrderLine>();

    /// <summary>WMS 出库单主表。</summary>
    public DbSet<OutboundOrder> OutboundOrders => Set<OutboundOrder>();

    /// <summary>WMS 出库单明细行。</summary>
    public DbSet<OutboundOrderLine> OutboundOrderLines => Set<OutboundOrderLine>();

    /// <summary>WCS 搬运与充电任务。</summary>
    public DbSet<TransferTask> TransferTasks => Set<TransferTask>();

    /// <summary>WCS 任务分段步骤。</summary>
    public DbSet<TaskStep> TaskSteps => Set<TaskStep>();

    /// <summary>WCS 任务生命周期事件审计。</summary>
    public DbSet<TaskEvent> TaskEvents => Set<TaskEvent>();

    /// <summary>WCS 设备最新状态快照。</summary>
    public DbSet<DeviceStateSnapshot> DeviceStateSnapshots => Set<DeviceStateSnapshot>();

    /// <summary>仓库主实体。</summary>
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    /// <summary>仓库布局发布版本。</summary>
    public DbSet<LayoutVersion> LayoutVersions => Set<LayoutVersion>();

    /// <summary>布局版本下的网格单元拓扑。</summary>
    public DbSet<GridCell> GridCells => Set<GridCell>();

    /// <summary>布局版本下的设备实例配置。</summary>
    public DbSet<DeviceInstance> DeviceInstances => Set<DeviceInstance>();

    /// <summary>布局版本下的充电桩点位。</summary>
    public DbSet<ChargingStation> ChargingStations => Set<ChargingStation>();

    /// <summary>布局版本下的缓存位点位。</summary>
    public DbSet<BufferPosition> BufferPositions => Set<BufferPosition>();

    /// <summary>四向车充电策略配置（全局及单车覆盖）。</summary>
    public DbSet<ChargingPolicy> ChargingPolicies => Set<ChargingPolicy>();

    /// <summary>全局仿真运行参数。</summary>
    public DbSet<SimulationSetting> SimulationSettings => Set<SimulationSetting>();

    /// <summary>系统操作审计日志。</summary>
    public DbSet<OperationLog> OperationLogs => Set<OperationLog>();

    /// <summary>配置 Identity 基础表结构并自动加载当前程序集内的所有 Fluent API 实体配置。</summary>
    /// <param name="modelBuilder">EF Core 模型构建器。</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 必须先调用基类以注册 AspNetUsers / AspNetRoles 等 Identity 映射
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WcsDbContext).Assembly);
    }

    Task<int> IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken) =>
        base.SaveChangesAsync(cancellationToken);

    async Task IUnitOfWork.ExecuteInTransactionAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);

        // 1. 非关系型提供程序（如单元测试 InMemory）不支持事务，直接顺序执行
        // 2. 若外层已存在活动事务（嵌套工作单元调用），直接复用当前事务，避免重复开启事务报错
        if (!Database.IsRelational() || Database.CurrentTransaction is not null)
        {
            await action(cancellationToken);
            return;
        }

        // 仅由最外层开启事务；若委托内部抛出异常，await using 释放时会自动回滚未提交事务
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        await action(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
