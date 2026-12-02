using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Domain.Common;
using WcsDemo.Domain.Layout;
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
        var defined = db.Database.GetMigrations().ToList();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(defined.Count, applied.Count);
        Assert.Equal(defined, applied);
        Assert.Contains(applied, m => m.EndsWith("_AddConveyorPortsAndMultiChargingStations", StringComparison.Ordinal));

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

    [MySqlIntegrationFact]
    public async Task Phase9Schema_AllowsMultipleChargersPerLayerAndPersistsExplicitFalseAutoConfirm()
    {
        await using var sp = fixture.BuildServiceProvider();
        await DatabaseInitializer.MigrateAsync(sp, maxRetries: 3, initialDelay: TimeSpan.FromMilliseconds(200));

        long layoutVersionId;
        long simId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();

            var warehouse = new Warehouse("阶段9真实MySQL测试仓", 4, 6, 2);
            await db.Warehouses.AddAsync(warehouse);
            await db.SaveChangesAsync();

            var version = new LayoutVersion(warehouse.Id, 1, "{}");
            await db.LayoutVersions.AddAsync(version);
            await db.SaveChangesAsync();
            layoutVersionId = version.Id;

            // 同层不同坐标允许插入多个充电桩
            await db.ChargingStations.AddRangeAsync(
                new ChargingStation(layoutVersionId, "CHG-L1-R1-C2", layer: 1, row: 1, column: 2),
                new ChargingStation(layoutVersionId, "CHG-L1-R1-C5", layer: 1, row: 1, column: 5));

            // 显式写入 AutoConfirmOutboundPickup = false 不得被 DEFAULT TRUE 覆盖
            var setting = new SimulationSetting(autoConfirmOutboundPickup: false);
            await db.SimulationSettings.AddAsync(setting);
            await db.SaveChangesAsync();
            simId = setting.Id;
        }

        using (var verifyScope = sp.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<WcsDbContext>();
            var layer1Stations = await db.ChargingStations
                .Where(s => s.LayoutVersionId == layoutVersionId && s.Layer == 1)
                .ToListAsync();
            Assert.Equal(2, layer1Stations.Count);

            var reloadedSetting = await db.SimulationSettings.AsNoTracking().SingleAsync(s => s.Id == simId);
            Assert.False(reloadedSetting.AutoConfirmOutboundPickup);

            // 同层同坐标充电桩必须被唯一索引拦截
            await db.ChargingStations.AddAsync(
                new ChargingStation(layoutVersionId, "CHG-L1-DUP", layer: 1, row: 1, column: 2));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }
}
