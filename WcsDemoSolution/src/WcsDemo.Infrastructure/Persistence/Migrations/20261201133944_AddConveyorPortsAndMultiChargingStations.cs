using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WcsDemo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConveyorPortsAndMultiChargingStations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingStations_LayoutVersionId_Layer",
                table: "ChargingStations");

            migrationBuilder.AddColumn<bool>(
                name: "AutoConfirmOutboundPickup",
                table: "SimulationSettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetConveyorId",
                table: "OutboundOrderLines",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "SourceConveyorId",
                table: "InboundOrders",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingStations_LayoutVersionId_Layer_Row_Column",
                table: "ChargingStations",
                columns: new[] { "LayoutVersionId", "Layer", "Row", "Column" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingStations_LayoutVersionId_Layer_Row_Column",
                table: "ChargingStations");

            migrationBuilder.DropColumn(
                name: "AutoConfirmOutboundPickup",
                table: "SimulationSettings");

            migrationBuilder.DropColumn(
                name: "TargetConveyorId",
                table: "OutboundOrderLines");

            migrationBuilder.DropColumn(
                name: "SourceConveyorId",
                table: "InboundOrders");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingStations_LayoutVersionId_Layer",
                table: "ChargingStations",
                columns: new[] { "LayoutVersionId", "Layer" },
                unique: true);
        }
    }
}
