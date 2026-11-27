using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Clienta.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantUserMemberships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BusinessUsers_UserId",
                table: "BusinessUsers");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedEmail",
                table: "Users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "BusinessUsers",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "CURRENT_TIMESTAMP");

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "BusinessUsers",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "BusinessUsers",
                type: "text",
                nullable: false,
                defaultValue: "Staff");

            migrationBuilder.AddColumn<string>(
                name: "RoleLabel",
                table: "BusinessUsers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAt",
                table: "BusinessUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BusinessUserPermissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BusinessUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PermissionId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessUserPermissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BusinessUserPermissions_BusinessUsers_BusinessUserId",
                        column: x => x.BusinessUserId,
                        principalTable: "BusinessUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BusinessUserPermissions_Permissions_PermissionId",
                        column: x => x.PermissionId,
                        principalTable: "Permissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM "BusinessUsers"
                        GROUP BY "UserId", "TenantId"
                        HAVING COUNT(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Duplicate user-tenant mappings exist in BusinessUsers; resolve them before applying tenant membership migration.';
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql(
                """
                UPDATE "BusinessUsers" AS membership
                SET "Role" = user_record."Role",
                    "RoleLabel" = user_record."RoleLabel",
                    "IsActive" = user_record."IsActive",
                    "CreatedAt" = user_record."CreatedAt"
                FROM "Users" AS user_record
                WHERE membership."UserId" = user_record."Id"
                  AND membership."TenantId" = user_record."TenantId";

                INSERT INTO "BusinessUsers"
                    ("Id", "TenantId", "UserId", "Role", "RoleLabel", "IsActive", "CreatedAt")
                SELECT gen_random_uuid(),
                       user_record."TenantId",
                       user_record."Id",
                       user_record."Role",
                       user_record."RoleLabel",
                       user_record."IsActive",
                       user_record."CreatedAt"
                FROM "Users" AS user_record
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM "BusinessUsers" AS membership
                    WHERE membership."UserId" = user_record."Id"
                      AND membership."TenantId" = user_record."TenantId"
                );

                INSERT INTO "BusinessUserPermissions" ("Id", "BusinessUserId", "PermissionId")
                SELECT gen_random_uuid(), permission_mapping."BusinessUserId", permission_mapping."PermissionId"
                FROM (
                    SELECT DISTINCT membership."Id" AS "BusinessUserId", user_permission."PermissionId"
                    FROM "UserPermissions" AS user_permission
                    JOIN "Users" AS user_record ON user_record."Id" = user_permission."UserId"
                    JOIN "BusinessUsers" AS membership
                      ON membership."UserId" = user_record."Id"
                     AND membership."TenantId" = user_record."TenantId"
                ) AS permission_mapping;
                """);

            migrationBuilder.Sql(
                """
                WITH normalized_users AS (
                    SELECT "Id",
                           NULLIF(upper(btrim("Email")), '') AS normalized_email,
                           ROW_NUMBER() OVER (
                               PARTITION BY NULLIF(upper(btrim("Email")), '')
                               ORDER BY "CreatedAt", "Id"
                           ) AS email_rank
                    FROM "Users"
                )
                UPDATE "Users" AS user_record
                SET "NormalizedEmail" = CASE
                    WHEN normalized_users.normalized_email IS NOT NULL
                         AND normalized_users.email_rank = 1
                        THEN normalized_users.normalized_email
                    ELSE NULL
                END
                FROM normalized_users
                WHERE user_record."Id" = normalized_users."Id";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Users_NormalizedEmail",
                table: "Users",
                column: "NormalizedEmail",
                unique: true,
                filter: "\"NormalizedEmail\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessUsers_UserId_TenantId",
                table: "BusinessUsers",
                columns: new[] { "UserId", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BusinessUserPermissions_BusinessUserId_PermissionId",
                table: "BusinessUserPermissions",
                columns: new[] { "BusinessUserId", "PermissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BusinessUserPermissions_PermissionId",
                table: "BusinessUserPermissions",
                column: "PermissionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BusinessUserPermissions");

            migrationBuilder.DropIndex(
                name: "IX_Users_NormalizedEmail",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_BusinessUsers_UserId_TenantId",
                table: "BusinessUsers");

            migrationBuilder.DropColumn(
                name: "NormalizedEmail",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "BusinessUsers");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "BusinessUsers");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "BusinessUsers");

            migrationBuilder.DropColumn(
                name: "RoleLabel",
                table: "BusinessUsers");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "BusinessUsers");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessUsers_UserId",
                table: "BusinessUsers",
                column: "UserId");
        }
    }
}
