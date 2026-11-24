using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clienta.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceDeliveryAndTechnicianPayrollConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AttendanceEnabled",
                table: "TenantFeatures",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "SentToClientAt",
                table: "InterpretationRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SentToClientByUserId",
                table: "InterpretationRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TechnicianPayrollConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    TechnicianUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentMethod = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    HourlyRate = table.Column<decimal>(type: "numeric", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    EffectiveAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicianPayrollConfigurations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TechnicianPayrollConfigurations_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TechnicianPayrollConfigurations_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TechnicianPayrollConfigurations_Users_TechnicianUserId",
                        column: x => x.TechnicianUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InterpretationRequests_SentToClientByUserId",
                table: "InterpretationRequests",
                column: "SentToClientByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicianPayrollConfigurations_CreatedByUserId",
                table: "TechnicianPayrollConfigurations",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicianPayrollConfigurations_TechnicianUserId",
                table: "TechnicianPayrollConfigurations",
                column: "TechnicianUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicianPayrollConfigurations_TenantId_TechnicianUserId_E~",
                table: "TechnicianPayrollConfigurations",
                columns: new[] { "TenantId", "TechnicianUserId", "EffectiveAt" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InterpretationRequests_Users_SentToClientByUserId",
                table: "InterpretationRequests",
                column: "SentToClientByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InterpretationRequests_Users_SentToClientByUserId",
                table: "InterpretationRequests");

            migrationBuilder.DropTable(
                name: "TechnicianPayrollConfigurations");

            migrationBuilder.DropIndex(
                name: "IX_InterpretationRequests_SentToClientByUserId",
                table: "InterpretationRequests");

            migrationBuilder.DropColumn(
                name: "AttendanceEnabled",
                table: "TenantFeatures");

            migrationBuilder.DropColumn(
                name: "SentToClientAt",
                table: "InterpretationRequests");

            migrationBuilder.DropColumn(
                name: "SentToClientByUserId",
                table: "InterpretationRequests");
        }
    }
}
