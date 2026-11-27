using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
using WcsDemo.Domain.System;
using WcsDemo.Domain.Wcs;
using WcsDemo.Domain.Wms;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemo.Infrastructure.Persistence;

/// <summary>WCS + WMS 统一数据库上下文。</summary>
public sealed class WcsDbContext(DbContextOptions<WcsDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IUnitOfWork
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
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

        if (!Database.IsRelational() || Database.CurrentTransaction is not null)
        {
            await action(cancellationToken);
            return;
        }

        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        await action(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
