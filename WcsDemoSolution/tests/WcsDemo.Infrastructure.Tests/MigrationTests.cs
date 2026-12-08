using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace WcsDemo.Infrastructure.Tests;

public class MigrationTests
{
    [Fact]
    public void Migrations_ContainAllFourMigrationsInOrder()
    {
        using var db = TestDbContexts.MySql();

        var migrations = db.Database.GetMigrations().ToList();

        Assert.Equal(4, migrations.Count);
        Assert.EndsWith("_InitialCreate", migrations[0], StringComparison.Ordinal);
        Assert.EndsWith("_AddIdentityTables", migrations[1], StringComparison.Ordinal);
        Assert.EndsWith("_AddConveyorPortsAndMultiChargingStations", migrations[2], StringComparison.Ordinal);
        Assert.EndsWith("_AddStandbyDrainIdleChargingAndContainerBatch", migrations[3], StringComparison.Ordinal);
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
        Assert.Contains("ALTER TABLE `ChargingStations` DROP INDEX `IX_ChargingStations_LayoutVersionId_Layer`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_ChargingStations_LayoutVersionId_Layer_Row_Column`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_ChargingPolicies_DeviceId`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `IX_TransferTasks_TaskNo`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `UserNameIndex`", upScript);
        Assert.Contains("CREATE UNIQUE INDEX `RoleNameIndex`", upScript);

        // Phase 9 输送线绑定与出库自动确认取货字段
        Assert.Contains("ALTER TABLE `SimulationSettings` ADD `AutoConfirmOutboundPickup` tinyint(1) NOT NULL DEFAULT TRUE", upScript);
        Assert.Contains("ALTER TABLE `InboundOrders` ADD `SourceConveyorId` varchar(32)", upScript);
        Assert.Contains("ALTER TABLE `OutboundOrderLines` ADD `TargetConveyorId` varchar(32)", upScript);

        // 待机耗电、可中断/闲时充电阈值与容器批次/入库时间字段、索引及幂等回填 SQL
        Assert.Contains("ALTER TABLE `SimulationSettings` ADD `StandbyBatteryDrainPerMinute` double NOT NULL DEFAULT 1", upScript);
        Assert.Contains("ALTER TABLE `ChargingPolicies` ADD `ChargeInterruptibleThreshold` double NOT NULL DEFAULT 50", upScript);
        Assert.Contains("ALTER TABLE `ChargingPolicies` ADD `IdleChargeTriggerThreshold` double NOT NULL DEFAULT 70", upScript);
        Assert.Contains("ALTER TABLE `ChargingPolicies` ADD `IdleChargeDelayMinutes` int NOT NULL DEFAULT 10", upScript);
        Assert.Contains("ALTER TABLE `Containers` ADD `BatchNo` varchar(32)", upScript);
        Assert.Contains("ALTER TABLE `Containers` ADD `InboundAt` datetime(6)", upScript);
        Assert.Contains("CREATE INDEX `IX_Containers_BatchNo`", upScript);
        Assert.Contains("CREATE INDEX `IX_Containers_InboundAt`", upScript);
        Assert.Contains("COALESCE(t.`FirstInboundAt`, UTC_TIMESTAMP(6))", upScript);
        Assert.Contains("WHERE c.`InboundAt` <= '1970-01-01 00:00:00'", upScript);
        Assert.Contains("DATE_FORMAT(DATE_ADD(`InboundAt`, INTERVAL 8 HOUR), '%Y%m%d')", upScript);
        Assert.Contains("WHERE `BatchNo` = '' OR `BatchNo` IS NULL", upScript);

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

        var downStandbyAndBatch = migrator.GenerateScript(
            fromMigration: migrations[3],
            toMigration: migrations[2]);

        Assert.Contains("ALTER TABLE `Containers` DROP INDEX `IX_Containers_BatchNo`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `Containers` DROP INDEX `IX_Containers_InboundAt`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `SimulationSettings` DROP COLUMN `StandbyBatteryDrainPerMinute`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `Containers` DROP COLUMN `BatchNo`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `Containers` DROP COLUMN `InboundAt`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `ChargingPolicies` DROP COLUMN `ChargeInterruptibleThreshold`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `ChargingPolicies` DROP COLUMN `IdleChargeTriggerThreshold`", downStandbyAndBatch);
        Assert.Contains("ALTER TABLE `ChargingPolicies` DROP COLUMN `IdleChargeDelayMinutes`", downStandbyAndBatch);

        var downPhase9 = migrator.GenerateScript(
            fromMigration: migrations[2],
            toMigration: migrations[1]);

        Assert.Contains("ALTER TABLE `ChargingStations` DROP INDEX `IX_ChargingStations_LayoutVersionId_Layer_Row_Column`", downPhase9);
        Assert.Contains("ALTER TABLE `SimulationSettings` DROP COLUMN `AutoConfirmOutboundPickup`", downPhase9);
        Assert.Contains("ALTER TABLE `OutboundOrderLines` DROP COLUMN `TargetConveyorId`", downPhase9);
        Assert.Contains("ALTER TABLE `InboundOrders` DROP COLUMN `SourceConveyorId`", downPhase9);
        Assert.Contains("CREATE UNIQUE INDEX `IX_ChargingStations_LayoutVersionId_Layer`", downPhase9);

        var downIdentity = migrator.GenerateScript(
            fromMigration: migrations[1],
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
