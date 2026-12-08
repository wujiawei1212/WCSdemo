using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WcsDemo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStandbyDrainIdleChargingAndContainerBatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "StandbyBatteryDrainPerMinute",
                table: "SimulationSettings",
                type: "double",
                nullable: false,
                defaultValue: 1.0);

            migrationBuilder.AddColumn<string>(
                name: "BatchNo",
                table: "Containers",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "InboundAt",
                table: "Containers",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<double>(
                name: "ChargeInterruptibleThreshold",
                table: "ChargingPolicies",
                type: "double",
                nullable: false,
                defaultValue: 50.0);

            migrationBuilder.AddColumn<int>(
                name: "IdleChargeDelayMinutes",
                table: "ChargingPolicies",
                type: "int",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<double>(
                name: "IdleChargeTriggerThreshold",
                table: "ChargingPolicies",
                type: "double",
                nullable: false,
                defaultValue: 70.0);

            // 幂等回填历史容器的入库时间（UTC）：优先取最早一条入库库存流水，否则回退为当前 UTC 时间
            migrationBuilder.Sql("""
                UPDATE `Containers` c
                LEFT JOIN (
                    SELECT `ContainerId`, MIN(`OccurredAt`) AS `FirstInboundAt`
                    FROM `InventoryTransactions`
                    WHERE `Type` = 'Inbound' AND `ContainerId` IS NOT NULL
                    GROUP BY `ContainerId`
                ) t ON t.`ContainerId` = c.`Id`
                SET c.`InboundAt` = COALESCE(t.`FirstInboundAt`, UTC_TIMESTAMP(6))
                WHERE c.`InboundAt` <= '1970-01-01 00:00:00';
                """);

            // 幂等回填历史容器的批次号：按北京时间（UTC+8 固定偏移）格式化为 yyyyMMdd
            migrationBuilder.Sql("""
                UPDATE `Containers`
                SET `BatchNo` = DATE_FORMAT(DATE_ADD(`InboundAt`, INTERVAL 8 HOUR), '%Y%m%d')
                WHERE `BatchNo` = '' OR `BatchNo` IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Containers_BatchNo",
                table: "Containers",
                column: "BatchNo");

            migrationBuilder.CreateIndex(
                name: "IX_Containers_InboundAt",
                table: "Containers",
                column: "InboundAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Containers_BatchNo",
                table: "Containers");

            migrationBuilder.DropIndex(
                name: "IX_Containers_InboundAt",
                table: "Containers");

            migrationBuilder.DropColumn(
                name: "StandbyBatteryDrainPerMinute",
                table: "SimulationSettings");

            migrationBuilder.DropColumn(
                name: "BatchNo",
                table: "Containers");

            migrationBuilder.DropColumn(
                name: "InboundAt",
                table: "Containers");

            migrationBuilder.DropColumn(
                name: "ChargeInterruptibleThreshold",
                table: "ChargingPolicies");

            migrationBuilder.DropColumn(
                name: "IdleChargeDelayMinutes",
                table: "ChargingPolicies");

            migrationBuilder.DropColumn(
                name: "IdleChargeTriggerThreshold",
                table: "ChargingPolicies");
        }
    }
}
