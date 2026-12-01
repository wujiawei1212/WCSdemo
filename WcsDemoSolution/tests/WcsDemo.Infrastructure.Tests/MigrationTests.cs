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
        Assert.Contains("`Connectivity` int NOT NULL", upScript);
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
