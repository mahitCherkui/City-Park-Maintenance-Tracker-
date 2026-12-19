using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ParkOps.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPreventiveMaintenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaintenanceScheduleId",
                table: "ServiceRequests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "ServiceRequests",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Resident");

            migrationBuilder.CreateTable(
                name: "MaintenanceSchedules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ParkId = table.Column<int>(type: "INTEGER", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Instructions = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    IntervalDays = table.Column<int>(type: "INTEGER", nullable: false),
                    NextDueUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LeadDays = table.Column<int>(type: "INTEGER", nullable: false),
                    Latitude = table.Column<double>(type: "REAL", nullable: true),
                    Longitude = table.Column<double>(type: "REAL", nullable: true),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastRequestId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LastGeneratedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SkippedCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceSchedules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MaintenanceSchedules_Parks_ParkId",
                        column: x => x.ParkId,
                        principalTable: "Parks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceRequests_MaintenanceScheduleId",
                table: "ServiceRequests",
                column: "MaintenanceScheduleId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceSchedules_Active_NextDueUtc",
                table: "MaintenanceSchedules",
                columns: new[] { "Active", "NextDueUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceSchedules_ParkId",
                table: "MaintenanceSchedules",
                column: "ParkId");

            migrationBuilder.AddForeignKey(
                name: "FK_ServiceRequests_MaintenanceSchedules_MaintenanceScheduleId",
                table: "ServiceRequests",
                column: "MaintenanceScheduleId",
                principalTable: "MaintenanceSchedules",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ServiceRequests_MaintenanceSchedules_MaintenanceScheduleId",
                table: "ServiceRequests");

            migrationBuilder.DropTable(
                name: "MaintenanceSchedules");

            migrationBuilder.DropIndex(
                name: "IX_ServiceRequests_MaintenanceScheduleId",
                table: "ServiceRequests");

            migrationBuilder.DropColumn(
                name: "MaintenanceScheduleId",
                table: "ServiceRequests");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "ServiceRequests");
        }
    }
}
