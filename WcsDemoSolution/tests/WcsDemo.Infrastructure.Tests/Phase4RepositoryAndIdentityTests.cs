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

        var defaultWarehouse = await repo.GetDefaultWarehouseAsync();
        var current = await repo.GetCurrentVersionAsync(warehouse.Id);
        var versions = await repo.ListVersionsAsync(warehouse.Id);
        Assert.NotNull(defaultWarehouse);
        Assert.NotNull(current);
        Assert.Equal(1, current!.VersionNumber);
        Assert.Single(versions);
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
        var all = await policyRepo.ListAllAsync();
        var sim = await simRepo.GetAsync();

        Assert.NotNull(global);
        Assert.Null(global!.DeviceId);
        Assert.NotNull(shuttle);
        Assert.Equal(95, shuttle!.TargetChargeLevel);
        Assert.Equal(2, all.Count);
        Assert.Null(all[0].DeviceId);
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
    public async Task ExpandedWmsAndTaskRepositories_QueryAndFilterCorrectly()
    {
        using var db = TestDbContexts.InMemory();
        var itemRepo = new ItemRepository(db);
        var locRepo = new LocationRepository(db);
        var containerRepo = new ContainerRepository(db);
        var txRepo = new InventoryTransactionRepository(db);
        var inboundRepo = new InboundOrderRepository(db);
        var outboundRepo = new OutboundOrderRepository(db);
        var moveRepo = new MoveOrderRepository(db);
        var taskRepo = new TransferTaskRepository(db);

        var itemB = new Item("SKU-B", "物料B", "箱");
        var itemA = new Item("SKU-A", "物料A", "箱");
        await itemRepo.AddAsync(itemB);
        await itemRepo.AddAsync(itemA);

        var loc1 = new Location("R1-C01-L01", 1, 1, 1);
        var loc2 = new Location("R1-C02-L01", 1, 2, 1);
        await locRepo.AddRangeAsync([loc2, loc1]);
        await db.SaveChangesAsync();

        var items = await itemRepo.ListAsync();
        Assert.Equal(["SKU-A", "SKU-B"], items.Select(x => x.Sku).ToArray());

        var locs = await locRepo.ListAllAsync();
        Assert.Equal(["R1-C01-L01", "R1-C02-L01"], locs.Select(x => x.Code).ToArray());
        Assert.Empty(await locRepo.ListByIdsAsync([]));
        Assert.Single(await locRepo.ListByIdsAsync([loc1.Id]));

        var c1 = new Container("PAL-01", itemA.Id, 5, loc1.Id);
        var c2 = new Container("PAL-02", itemB.Id, 8, loc2.Id);
        await containerRepo.AddAsync(c1);
        await containerRepo.AddAsync(c2);
        await db.SaveChangesAsync();

        Assert.Equal(2, (await containerRepo.ListAllAsync()).Count);
        Assert.Single(await containerRepo.ListByItemAsync(itemA.Id));

        await txRepo.AddAsync(new InventoryTransaction(InventoryTransactionType.Inbound, itemA.Id, 5, c1.Id, null, loc1.Id, "IN-1"));
        await txRepo.AddAsync(new InventoryTransaction(InventoryTransactionType.Inbound, itemB.Id, 8, c2.Id, null, loc2.Id, "IN-2"));

        var inOrder = new InboundOrder("IN-001");
        inOrder.AddLine(itemA.Id, 5);
        await inboundRepo.AddAsync(inOrder);

        var outOrder = new OutboundOrder("OUT-001");
        outOrder.AddLine(itemB.Id, 8);
        await outboundRepo.AddAsync(outOrder);

        var moveOrder = new MoveOrder("MOV-001");
        moveOrder.AddLine(c1.Id, loc1.Id, loc2.Id);
        await moveRepo.AddAsync(moveOrder);

        var t1 = new TransferTask("TASK-A", TransferTaskType.Inbound, 50, "CONVEYOR-01", "R1-C01-L01");
        var t2 = new TransferTask("TASK-B", TransferTaskType.Outbound, 80, "R1-C02-L01", "CONVEYOR-01");
        t2.Start();
        await taskRepo.AddAsync(t1);
        await taskRepo.AddAsync(t2);
        await db.SaveChangesAsync();

        Assert.Single(await txRepo.ListRecentAsync(1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => txRepo.ListRecentAsync(0));

        Assert.NotNull(await inboundRepo.GetByIdAsync(inOrder.Id));
        Assert.Single(await inboundRepo.ListAsync(InboundOrderStatus.Created));
        Assert.Empty(await inboundRepo.ListAsync(InboundOrderStatus.Completed));

        Assert.NotNull(await outboundRepo.GetByIdAsync(outOrder.Id));
        Assert.Single(await outboundRepo.ListAsync(OutboundOrderStatus.Created));

        Assert.Single(await moveRepo.ListAllAsync(MoveOrderStatus.Created));
        Assert.Empty(await moveRepo.ListAllAsync(MoveOrderStatus.Completed));

        Assert.Equal(2, (await taskRepo.ListAllAsync()).Count);
        Assert.Single(await taskRepo.ListAllAsync(status: TransferTaskStatus.Executing, type: TransferTaskType.Outbound));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => taskRepo.ListAllAsync(take: 0));

        await locRepo.RemoveAllAsync();
        await db.SaveChangesAsync();
        Assert.Empty(await locRepo.ListAllAsync());
    }

    [Fact]
    public void AddWcsInfrastructure_RegistersPhase4SettingsRepositories()
    {
        var services = new ServiceCollection();
        services.AddWcsInfrastructure("server=localhost;port=3306;database=wcsdemo;user=wcs;password=wcs");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IChargingPolicyRepository>());
        Assert.NotNull(scope.ServiceProvider.GetService<ISimulationSettingRepository>());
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
        var dbName = $"id-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddWcsIdentity();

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
