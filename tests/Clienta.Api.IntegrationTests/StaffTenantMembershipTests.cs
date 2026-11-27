using System.Security.Claims;
using Clienta.Api.Authorization;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Middleware;
using Clienta.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class StaffTenantMembershipTests
{
    [TestMethod]
    public async Task Create_NewEmail_CreatesIdentityAndCurrentTenantMembership()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        Assert.IsNull(typeof(CreateStaffRequest).GetProperty("TenantId"));
        fixture.Db.Permissions.Add(new Permission
        {
            Id = Guid.NewGuid(),
            Key = "manage_clients",
            Name = "Manage clients"
        });
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "  new.staff@example.com ",
            "initial-password",
            "Staff",
            "Reception",
            ["manage_clients"]);

        Assert.IsInstanceOfType<CreatedAtActionResult>(result);

        var user = await fixture.Db.Users.IgnoreQueryFilters().SingleAsync();
        var membership = await fixture.Db.BusinessUsers
            .SingleAsync(item => item.UserId == user.Id && item.TenantId == fixture.TenantAId);

        Assert.AreEqual("NEW.STAFF@EXAMPLE.COM", user.NormalizedEmail);
        Assert.AreEqual(fixture.TenantAId, user.TenantId);
        Assert.AreEqual("Staff", membership.Role);
        Assert.AreEqual("Reception", membership.RoleLabel);
        Assert.IsTrue(membership.IsActive);
        Assert.AreEqual(1, await fixture.Db.UserPermissions.CountAsync(item => item.UserId == user.Id));
        Assert.AreEqual(1, await fixture.Db.BusinessUserPermissions.CountAsync(item => item.BusinessUserId == membership.Id));
    }

    [TestMethod]
    public async Task Create_ExistingIdentityInAnotherTenant_ReusesIdentityAndKeepsTenantSettingsSeparate()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        fixture.Db.Permissions.Add(new Permission
        {
            Id = Guid.NewGuid(),
            Key = "manage_clients",
            Name = "Manage clients"
        });
        await fixture.Db.SaveChangesAsync();

        var firstResult = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "doctor@example.com",
            "original-password",
            "Staff",
            "Doctor",
            ["manage_clients"]);
        Assert.IsInstanceOfType<CreatedAtActionResult>(firstResult);

        var user = await fixture.Db.Users.IgnoreQueryFilters().SingleAsync();
        var originalPasswordHash = user.PasswordHash;
        var originalUserPermissionIds = await fixture.Db.UserPermissions
            .Where(item => item.UserId == user.Id)
            .Select(item => item.PermissionId)
            .ToListAsync();

        var secondResult = await fixture.CreateStaffAsync(
            fixture.TenantBId,
            "DOCTOR@example.com",
            "must-not-replace-password",
            "Interpreter",
            "Interpreter",
            fullName: "Must not replace global name");

        Assert.IsInstanceOfType<CreatedAtActionResult>(secondResult);

        var refreshedUser = await fixture.Db.Users
            .IgnoreQueryFilters()
            .SingleAsync(item => item.Id == user.Id);
        var memberships = await fixture.Db.BusinessUsers
            .Where(item => item.UserId == user.Id)
            .OrderBy(item => item.TenantId)
            .ToListAsync();

        Assert.AreEqual(2, memberships.Count);
        var clinicA = memberships.Single(item => item.TenantId == fixture.TenantAId);
        var clinicB = memberships.Single(item => item.TenantId == fixture.TenantBId);
        Assert.AreEqual("Staff", clinicA.Role);
        Assert.AreEqual("Doctor", clinicA.RoleLabel);
        Assert.AreEqual("Interpreter", clinicB.Role);
        Assert.AreEqual("Interpreter", clinicB.RoleLabel);
        Assert.IsTrue(clinicB.IsActive);

        Assert.AreEqual(fixture.TenantAId, refreshedUser.TenantId);
        Assert.AreEqual("Staff", refreshedUser.Role);
        Assert.AreEqual("Doctor", refreshedUser.RoleLabel);
        Assert.AreEqual("doctor@example.com", refreshedUser.Email);
        Assert.AreEqual("Original User", refreshedUser.FullName);
        Assert.AreEqual(originalPasswordHash, refreshedUser.PasswordHash);
        CollectionAssert.AreEqual(
            originalUserPermissionIds.OrderBy(id => id).ToArray(),
            (await fixture.Db.UserPermissions
                .Where(item => item.UserId == user.Id)
                .Select(item => item.PermissionId)
                .OrderBy(id => id)
                .ToArrayAsync()));
        Assert.AreEqual(0, await fixture.Db.BusinessUserPermissions
            .CountAsync(item => item.BusinessUserId == clinicB.Id));

        fixture.TenantContext.SetTenant(fixture.TenantBId);
        Assert.IsFalse(await fixture.Db.Users.AnyAsync(item => item.Id == user.Id));
    }

    [TestMethod]
    public async Task Create_ExistingMembershipInSameTenant_ReturnsConflictWithoutDuplicate()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        var firstResult = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "same.clinic@example.com",
            "password",
            "Staff",
            "Staff");
        Assert.IsInstanceOfType<CreatedAtActionResult>(firstResult);

        var secondResult = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "SAME.CLINIC@example.com",
            null,
            "Interpreter",
            "Interpreter");

        Assert.IsInstanceOfType<ConflictObjectResult>(secondResult);
        Assert.AreEqual(
            "User already belongs to this clinic.",
            ((ConflictObjectResult)secondResult).Value);
        Assert.AreEqual(1, await fixture.Db.Users.IgnoreQueryFilters().CountAsync());
        Assert.AreEqual(1, await fixture.Db.BusinessUsers.CountAsync());
    }

    [TestMethod]
    public async Task Create_AmbiguousLegacyDuplicateEmails_RejectsRatherThanMergingAccounts()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        var duplicateEmail = "legacy.duplicate@example.com";
        await fixture.InsertLegacyUserAsync(duplicateEmail, "hash-a", "Staff", fixture.TenantAId);
        await fixture.InsertLegacyUserAsync(duplicateEmail, "hash-b", "Interpreter", fixture.TenantBId);

        var result = await fixture.CreateStaffAsync(
            fixture.TenantCId,
            duplicateEmail,
            "new-password",
            "Staff",
            "Staff");

        Assert.IsInstanceOfType<ConflictObjectResult>(result);
        Assert.AreEqual(2, await fixture.Db.Users.IgnoreQueryFilters().CountAsync());
        Assert.AreEqual(0, await fixture.Db.BusinessUsers.CountAsync());

        fixture.Db.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Email = duplicateEmail,
            PasswordHash = "another-password",
            Role = "Staff",
            TenantId = fixture.TenantCId
        });
        var exception = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => fixture.Db.SaveChangesAsync());
        StringAssert.Contains(exception.Message, "normalized email already exists");
        Assert.AreEqual(2, await fixture.Db.Users.IgnoreQueryFilters().CountAsync());
    }

    [TestMethod]
    public async Task Create_UnknownPermissionKey_ReturnsBadRequestWithoutCreatingRecords()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        fixture.Db.Permissions.Add(new Permission
        {
            Id = Guid.NewGuid(),
            Key = "manage_clients",
            Name = "Manage clients"
        });
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "unknown.permission@example.com",
            "initial-password",
            "Staff",
            "Reception",
            ["manage_clients", "not_a_real_permission"]);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        StringAssert.Contains(
            System.Text.Json.JsonSerializer.Serialize(((BadRequestObjectResult)result).Value),
            "not_a_real_permission");
        Assert.AreEqual(0, await fixture.Db.Users.IgnoreQueryFilters().CountAsync());
        Assert.AreEqual(0, await fixture.Db.BusinessUsers.IgnoreQueryFilters().CountAsync());
        Assert.AreEqual(0, await fixture.Db.BusinessUserPermissions.CountAsync());
        Assert.AreEqual(0, await fixture.Db.UserPermissions.CountAsync());
    }

    [TestMethod]
    public async Task Update_UnknownPermissionKey_ReturnsBadRequestWithoutChangingPermissions()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        fixture.Db.Permissions.Add(new Permission
        {
            Id = Guid.NewGuid(),
            Key = "manage_clients",
            Name = "Manage clients"
        });
        await fixture.Db.SaveChangesAsync();

        var createResult = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "update.permission@example.com",
            "initial-password",
            "Staff",
            "Reception",
            ["manage_clients"]);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createResult);

        var user = await fixture.Db.Users.IgnoreQueryFilters().SingleAsync();
        var membership = await fixture.Db.BusinessUsers
            .SingleAsync(item => item.UserId == user.Id && item.TenantId == fixture.TenantAId);
        var originalMembershipPermissionIds = await fixture.Db.BusinessUserPermissions
            .Where(item => item.BusinessUserId == membership.Id)
            .Select(item => item.PermissionId)
            .ToArrayAsync();
        var originalUserPermissionIds = await fixture.Db.UserPermissions
            .Where(item => item.UserId == user.Id)
            .Select(item => item.PermissionId)
            .ToArrayAsync();

        var result = await fixture.UpdateStaffAsync(
            fixture.TenantAId,
            membership.Id,
            new UpdateStaffRequest(
                "Changed name",
                "Changed label",
                true,
                ["manage_clients", "not_a_real_permission"],
                [],
                false,
                "Staff",
                null,
                user.Email));

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        StringAssert.Contains(
            System.Text.Json.JsonSerializer.Serialize(((BadRequestObjectResult)result).Value),
            "not_a_real_permission");
        Assert.AreEqual("Original User", user.FullName);
        Assert.AreEqual("Reception", membership.RoleLabel);
        CollectionAssert.AreEqual(
            originalMembershipPermissionIds,
            await fixture.Db.BusinessUserPermissions
                .Where(item => item.BusinessUserId == membership.Id)
                .Select(item => item.PermissionId)
                .ToArrayAsync());
        CollectionAssert.AreEqual(
            originalUserPermissionIds,
            await fixture.Db.UserPermissions
                .Where(item => item.UserId == user.Id)
                .Select(item => item.PermissionId)
                .ToArrayAsync());
    }

    [TestMethod]
    public async Task Update_ValidPermissionKeys_ReplaceMembershipPermissions()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        fixture.Db.Permissions.AddRange(
            new Permission
            {
                Id = Guid.NewGuid(),
                Key = "manage_clients",
                Name = "Manage clients"
            },
            new Permission
            {
                Id = Guid.NewGuid(),
                Key = "manage_appointments",
                Name = "Manage appointments"
            });
        await fixture.Db.SaveChangesAsync();

        var createResult = await fixture.CreateStaffAsync(
            fixture.TenantAId,
            "valid.permission@example.com",
            "initial-password",
            "Staff",
            "Reception",
            ["manage_clients"]);
        Assert.IsInstanceOfType<CreatedAtActionResult>(createResult);

        var user = await fixture.Db.Users.IgnoreQueryFilters().SingleAsync();
        var membership = await fixture.Db.BusinessUsers
            .SingleAsync(item => item.UserId == user.Id && item.TenantId == fixture.TenantAId);
        var updateResult = await fixture.UpdateStaffAsync(
            fixture.TenantAId,
            membership.Id,
            new UpdateStaffRequest(
                "Original User",
                "Reception",
                true,
                ["manage_appointments"],
                [],
                false,
                "Staff",
                null,
                user.Email));

        Assert.IsInstanceOfType<OkObjectResult>(updateResult);
        CollectionAssert.AreEqual(
            new[] { "manage_appointments" },
            await fixture.Db.BusinessUserPermissions
                .Where(item => item.BusinessUserId == membership.Id)
                .Select(item => item.Permission.Key)
                .ToArrayAsync());
    }

    [TestMethod]
    public async Task Delete_RemovesOnlyCurrentTenantMembershipAndPreservesIdentityAndHistory()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        var permissionA = new Permission { Id = Guid.NewGuid(), Key = "manage_clients", Name = "Manage clients" };
        var permissionB = new Permission { Id = Guid.NewGuid(), Key = "manage_appointments", Name = "Manage appointments" };
        var legacyPermission = new Permission { Id = Guid.NewGuid(), Key = "legacy_permission", Name = "Legacy permission" };
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "shared.staff@example.com",
            PasswordHash = "unchanged-password-hash",
            TenantId = fixture.TenantAId,
            Role = "Staff",
            RoleLabel = "Doctor",
            FullName = "Shared Staff"
        };
        var membershipA = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantAId,
            UserId = user.Id,
            Role = "Staff",
            RoleLabel = "Doctor"
        };
        var membershipB = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            UserId = user.Id,
            Role = "Interpreter",
            RoleLabel = "Interpreter"
        };
        var departmentA = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantAId,
            Name = "Clinic A department"
        };
        var departmentB = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            Name = "Clinic B department"
        };
        var clientA = new Client
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantAId,
            FullName = "Clinic A client"
        };
        var clientB = new Client
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            FullName = "Clinic B client"
        };
        var appointmentTime = DateTime.UtcNow;

        fixture.Db.Users.Add(user);
        fixture.Db.BusinessUsers.AddRange(membershipA, membershipB);
        fixture.Db.Permissions.AddRange(permissionA, permissionB, legacyPermission);
        fixture.Db.Departments.AddRange(departmentA, departmentB);
        fixture.Db.Clients.AddRange(clientA, clientB);
        fixture.Db.BusinessUserPermissions.AddRange(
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
        fixture.Db.UserPermissions.Add(new UserPermission
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            PermissionId = legacyPermission.Id
        });
        fixture.Db.StaffDepartments.AddRange(
            new StaffDepartment
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantAId,
                StaffId = membershipA.Id,
                DepartmentId = departmentA.Id
            },
            new StaffDepartment
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantBId,
                StaffId = membershipB.Id,
                DepartmentId = departmentB.Id
            });
        var appointmentA = new Appointment
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantAId,
            ClientId = clientA.Id,
            CreatedByUserId = user.Id,
            StartTime = appointmentTime,
            EndTime = appointmentTime.AddMinutes(30),
            AppointmentDate = appointmentTime.Date,
            Status = "Scheduled",
            StaffId = membershipA.Id
        };
        var appointmentB = new Appointment
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            ClientId = clientB.Id,
            CreatedByUserId = user.Id,
            StartTime = appointmentTime,
            EndTime = appointmentTime.AddMinutes(30),
            AppointmentDate = appointmentTime.Date,
            Status = "Scheduled",
            StaffId = membershipB.Id
        };
        fixture.Db.Appointments.AddRange(appointmentA, appointmentB);
        fixture.Db.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            UserId = user.Id,
            ClockInAt = appointmentTime,
            CreatedByUserId = user.Id
        });
        fixture.Db.StaffPayrollConfigurations.Add(new StaffPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            StaffUserId = user.Id,
            HourlyRate = 42,
            CreatedByUserId = user.Id
        });
        fixture.Db.InterpreterRates.Add(new InterpreterRate
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            InterpreterUserId = user.Id,
            Modality = "CT",
            Amount = 50
        });
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.DeleteStaffAsync(fixture.TenantBId, user.Id);

        Assert.IsInstanceOfType<NoContentResult>(result);
        var persistedUser = await fixture.Db.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Id == user.Id);
        Assert.AreEqual("unchanged-password-hash", persistedUser.PasswordHash);
        Assert.AreEqual(fixture.TenantAId, persistedUser.TenantId);

        var remainingMemberships = await fixture.Db.BusinessUsers.IgnoreQueryFilters()
            .Where(membership => membership.UserId == user.Id)
            .ToListAsync();
        Assert.AreEqual(1, remainingMemberships.Count);
        Assert.AreEqual(membershipA.Id, remainingMemberships[0].Id);
        Assert.AreEqual("Staff", remainingMemberships[0].Role);
        Assert.AreEqual("Doctor", remainingMemberships[0].RoleLabel);
        Assert.AreEqual(0, await fixture.Db.BusinessUserPermissions
            .CountAsync(permission => permission.BusinessUserId == membershipB.Id));
        Assert.AreEqual(1, await fixture.Db.BusinessUserPermissions
            .CountAsync(permission => permission.BusinessUserId == membershipA.Id));
        Assert.AreEqual(1, await fixture.Db.UserPermissions.CountAsync(item => item.UserId == user.Id));
        Assert.AreEqual(0, await fixture.Db.StaffDepartments.IgnoreQueryFilters()
            .CountAsync(link => link.StaffId == membershipB.Id));
        Assert.AreEqual(1, await fixture.Db.StaffDepartments.IgnoreQueryFilters()
            .CountAsync(link => link.StaffId == membershipA.Id));

        var appointments = await fixture.Db.Appointments.IgnoreQueryFilters()
            .Where(appointment => appointment.CreatedByUserId == user.Id)
            .ToListAsync();
        Assert.AreEqual(2, appointments.Count);
        Assert.AreEqual(membershipA.Id, appointments.Single(item => item.Id == appointmentA.Id).StaffId);
        Assert.IsNull(appointments.Single(item => item.Id == appointmentB.Id).StaffId);
        Assert.AreEqual(1, await fixture.Db.StaffWorkSessions
            .CountAsync(session => session.TenantId == fixture.TenantBId && session.UserId == user.Id));
        Assert.AreEqual(1, await fixture.Db.StaffPayrollConfigurations
            .CountAsync(configuration => configuration.TenantId == fixture.TenantBId && configuration.StaffUserId == user.Id));
        Assert.AreEqual(1, await fixture.Db.InterpreterRates
            .CountAsync(rate => rate.TenantId == fixture.TenantBId && rate.InterpreterUserId == user.Id));
        Assert.IsTrue(await fixture.Db.AuditLogs.AnyAsync(log =>
            log.TenantId == fixture.TenantBId &&
            log.EntityId == user.Id.ToString() &&
            log.ActionType == "staff_deleted"));

        var middlewareNextCalled = false;
        var middlewareContext = new DefaultHttpContext();
        middlewareContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("tenant_id", fixture.TenantBId.ToString()),
            new Claim(ClaimTypes.Role, "Admin")
        ], PlatformAuthConstants.TenantScheme));
        middlewareContext.SetEndpoint(new Endpoint(
            null,
            new EndpointMetadataCollection(new AuthorizeAttribute()),
            "protected"));
        var middleware = new TenantMiddleware(_ =>
        {
            middlewareNextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.Invoke(middlewareContext, fixture.TenantContext, fixture.Db);

        Assert.AreEqual(StatusCodes.Status401Unauthorized, middlewareContext.Response.StatusCode);
        Assert.IsFalse(middlewareNextCalled);
    }

    [TestMethod]
    public async Task Delete_CannotRemoveMembershipFromAnotherTenant()
    {
        await using var fixture = await MembershipFixture.CreateAsync();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "clinic-b-only@example.com",
            PasswordHash = "password-hash",
            TenantId = fixture.TenantBId,
            Role = "Interpreter"
        };
        var membership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TenantBId,
            UserId = user.Id,
            Role = "Interpreter",
            RoleLabel = "Interpreter"
        };
        fixture.Db.Users.Add(user);
        fixture.Db.BusinessUsers.Add(membership);
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.DeleteStaffAsync(fixture.TenantAId, user.Id);

        Assert.IsInstanceOfType<NotFoundResult>(result);
        Assert.IsTrue(await fixture.Db.Users.IgnoreQueryFilters().AnyAsync(candidate => candidate.Id == user.Id));
        Assert.IsTrue(await fixture.Db.BusinessUsers.IgnoreQueryFilters()
            .AnyAsync(candidate => candidate.Id == membership.Id && candidate.TenantId == fixture.TenantBId));
    }

    private sealed class MembershipFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly AppDbContext _db;

        private MembershipFixture(SqliteConnection connection, AppDbContext db, TestTenantContext tenantContext)
        {
            _connection = connection;
            _db = db;
            TenantContext = tenantContext;
        }

        public AppDbContext Db => _db;
        public TestTenantContext TenantContext { get; }
        public Guid TenantAId { get; } = Guid.NewGuid();
        public Guid TenantBId { get; } = Guid.NewGuid();
        public Guid TenantCId { get; } = Guid.NewGuid();

        public static async Task<MembershipFixture> CreateAsync()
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

            var fixture = new MembershipFixture(connection, db, tenantContext);
            db.Tenants.AddRange(
                CreateTenant(fixture.TenantAId, "Clinic A"),
                CreateTenant(fixture.TenantBId, "Clinic B"),
                CreateTenant(fixture.TenantCId, "Clinic C"));
            await db.SaveChangesAsync();
            return fixture;
        }

        public async Task<IActionResult> CreateStaffAsync(
            Guid tenantId,
            string email,
            string? password,
            string role,
            string roleLabel,
            List<string>? permissions = null,
            string fullName = "Original User")
        {
            TenantContext.SetTenant(tenantId);
            TenantContext.SetUserId(Guid.NewGuid());
            var controller = new StaffController(
                Db,
                TenantContext,
                null!,
                null!,
                null!,
                new TestAuthorizationService(authorized: true))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.Role, "Admin")
                        ], "test"))
                    }
                }
            };

            return await controller.Create(new CreateStaffRequest(
                email,
                password,
                fullName,
                roleLabel,
                permissions ?? [],
                [],
                role));
        }

        public async Task<IActionResult> UpdateStaffAsync(
            Guid tenantId,
            Guid membershipId,
            UpdateStaffRequest request)
        {
            TenantContext.SetTenant(tenantId);
            TenantContext.SetUserId(Guid.NewGuid());
            var controller = new StaffController(
                Db,
                TenantContext,
                null!,
                null!,
                null!,
                new TestAuthorizationService(authorized: true))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.Role, "Admin")
                        ], "test"))
                    }
                }
            };

            return await controller.Update(membershipId, request);
        }

        public async Task<IActionResult> DeleteStaffAsync(Guid tenantId, Guid userId)
        {
            TenantContext.SetTenant(tenantId);
            var controller = new StaffController(
                Db,
                TenantContext,
                null!,
                null!,
                null!,
                new TestAuthorizationService(authorized: true))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.Role, "Admin")
                        ], "test"))
                    }
                }
            };

            return await controller.Delete(userId);
        }

        public Task<int> InsertLegacyUserAsync(
            string email,
            string passwordHash,
            string role,
            Guid tenantId) =>
            Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users"
                    ("Id", "Email", "NormalizedEmail", "PasswordHash", "IsActive", "TenantId", "CreatedAt", "Role", "UseStamp")
                VALUES
                    ({Guid.NewGuid()}, {email}, {null}, {passwordHash}, {true}, {tenantId}, {DateTime.UtcNow}, {role}, {false})
                """);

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
            await _db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
