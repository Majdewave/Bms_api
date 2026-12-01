using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clienta.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddInterpretationContentFormats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentFormat",
                table: "InterpretationReportTemplates",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "PlainText");

            migrationBuilder.AddColumn<string>(
                name: "ContentFormat",
                table: "InterpretationReports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "PlainText");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentFormat",
                table: "InterpretationReportTemplates");

            migrationBuilder.DropColumn(
                name: "ContentFormat",
                table: "InterpretationReports");
        }
    }
}
