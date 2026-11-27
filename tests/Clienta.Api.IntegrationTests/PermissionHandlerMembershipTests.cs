using System.Security.Claims;
using Clienta.Api.Authorization;
using Clienta.Api.Data;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class PermissionHandlerMembershipTests
{
    [TestMethod]
    public async Task HandleAsync_UsesOnlyPermissionsFromCurrentActiveMembership()
    {
        await using var fixture = await PermissionFixture.CreateAsync();

        Assert.IsTrue(await fixture.IsAuthorizedAsync(fixture.TenantAId, "manage_clients"));
        Assert.IsFalse(await fixture.IsAuthorizedAsync(fixture.TenantAId, "manage_appointments"));
        Assert.IsTrue(await fixture.IsAuthorizedAsync(fixture.TenantBId, "manage_appointments"));
        Assert.IsFalse(await fixture.IsAuthorizedAsync(fixture.TenantBId, "manage_clients"));
    }

    [TestMethod]
    public async Task HandleAsync_DeniesInactiveMembershipEvenForAdmin()
    {
        await using var fixture = await PermissionFixture.CreateAsync();
        fixture.MembershipB.IsActive = false;
        await fixture.Db.SaveChangesAsync();

        Assert.IsFalse(await fixture.IsAuthorizedAsync(
            fixture.TenantBId,
            "manage_appointments",
            role: "Admin"));
    }

    [TestMethod]
    public async Task HandleAsync_DeniesWhenUserHasNoMembershipForJwtTenant()
    {
        await using var fixture = await PermissionFixture.CreateAsync();

        Assert.IsFalse(await fixture.IsAuthorizedAsync(Guid.NewGuid(), "manage_clients"));
        Assert.IsFalse(await fixture.IsAuthorizedAsync(
            Guid.NewGuid(),
            "manage_clients",
            role: "Admin"));
    }

    [TestMethod]
    public async Task HandleAsync_PreservesAdminPermissionBypassForActiveMembership()
    {
        await using var fixture = await PermissionFixture.CreateAsync();

        Assert.IsTrue(await fixture.IsAuthorizedAsync(
            fixture.TenantBId,
            "manage_projects",
            role: "Admin"));
    }

    private sealed class PermissionFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private PermissionFixture(
            SqliteConnection connection,
            AppDbContext db,
            Guid userId,
            Guid tenantAId,
            Guid tenantBId,
            BusinessUser membershipB)
        {
            _connection = connection;
            Db = db;
            UserId = userId;
            TenantAId = tenantAId;
            TenantBId = tenantBId;
            MembershipB = membershipB;
        }

        public AppDbContext Db { get; }
        public Guid UserId { get; }
        public Guid TenantAId { get; }
        public Guid TenantBId { get; }
        public BusinessUser MembershipB { get; }

        public static async Task<PermissionFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction<string?, string?>("btrim", value => value?.Trim(), isDeterministic: true);

            var tenantContext = new TestTenantContext();
            tenantContext.SetTenant(Guid.NewGuid());
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var db = new AppDbContext(options, tenantContext);
            await db.Database.EnsureCreatedAsync();

            var userId = Guid.NewGuid();
            var tenantAId = Guid.NewGuid();
            var tenantBId = Guid.NewGuid();
            var user = new User
            {
                Id = userId,
                Email = "membership-permission-test@clienta.local",
                NormalizedEmail = "MEMBERSHIP-PERMISSION-TEST@CLIENTA.LOCAL",
                PasswordHash = "test-hash",
                Role = "Staff",
                TenantId = tenantAId
            };
            var tenantA = CreateTenant(tenantAId, "Permission Clinic A");
            var tenantB = CreateTenant(tenantBId, "Permission Clinic B");
            var membershipA = new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = tenantAId,
                UserId = userId,
                Role = "Staff"
            };
            var membershipB = new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = tenantBId,
                UserId = userId,
                Role = "Staff"
            };
            var permissionA = new Permission
            {
                Id = Guid.NewGuid(),
                Key = "manage_clients",
                Name = "Manage clients"
            };
            var permissionB = new Permission
            {
                Id = Guid.NewGuid(),
                Key = "manage_appointments",
                Name = "Manage appointments"
            };

            db.Tenants.AddRange(tenantA, tenantB);
            db.Users.Add(user);
            db.BusinessUsers.AddRange(membershipA, membershipB);
            db.Permissions.AddRange(permissionA, permissionB);
            db.BusinessUserPermissions.AddRange(
                new BusinessUserPermission
                {
                    Id = Guid.NewGuid(),
                    BusinessUserId = membershipA.Id,
                    PermissionId = permissionA.Id
                },
                new BusinessUserPermission
                {
                    Id = Guid.NewGuid(),
                    BusinessUserId = membershipB.Id,
                    PermissionId = permissionB.Id
                });
            db.UserPermissions.Add(new UserPermission
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                PermissionId = permissionA.Id
            });
            await db.SaveChangesAsync();

            return new PermissionFixture(connection, db, userId, tenantAId, tenantBId, membershipB);
        }

        public async Task<bool> IsAuthorizedAsync(Guid tenantId, string permission, string role = "Staff")
        {
            var requirement = new PermissionRequirement(permission);
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", UserId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim(ClaimTypes.Role, role)
            ], "test"));
            var authorizationContext = new AuthorizationHandlerContext(
                [requirement],
                principal,
                resource: null);

            await new PermissionHandler(Db).HandleAsync(authorizationContext);
            return authorizationContext.HasSucceeded;
        }

        private static Tenant CreateTenant(Guid id, string name) => new()
        {
            Id = id,
            Name = name,
            Subdomain = $"{name.Replace(" ", "-").ToLowerInvariant()}-{Guid.NewGuid():N}",
            ProductType = TenantProductType.Business,
            Plan = PlanType.Trial
        };

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
