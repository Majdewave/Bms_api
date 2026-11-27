using System.Security.Claims;
using System.Text.Json;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class ImagingInterpreterMembershipTests
{
    [TestMethod]
    public async Task InterpreterList_UsesActiveRoleFromCurrentTenantMembership()
    {
        await using var fixture = await InterpreterFixture.CreateAsync();

        var clinicAIds = await fixture.GetInterpreterIdsAsync(fixture.TenantA.Id);
        CollectionAssert.AreEquivalent(
            new[] { fixture.UserY.Id, fixture.SingleClinicInterpreter.Id },
            clinicAIds.ToArray());
        Assert.IsFalse(clinicAIds.Contains(fixture.UserX.Id));
        Assert.IsFalse(clinicAIds.Contains(fixture.InactiveInterpreter.Id));

        var clinicBIds = await fixture.GetInterpreterIdsAsync(fixture.TenantB.Id);
        CollectionAssert.AreEquivalent(new[] { fixture.UserX.Id }, clinicBIds.ToArray());
        Assert.IsFalse(clinicBIds.Contains(fixture.UserY.Id));
    }

    [TestMethod]
    public async Task Create_RequiresCurrentTenantInterpreterMembershipAndKeepsGlobalUserId()
    {
        await using var fixture = await InterpreterFixture.CreateAsync();

        var crossTenantAssignment = await fixture.CreateRequestAsync(
            fixture.TenantA.Id,
            fixture.AdminA.Id,
            fixture.OrderA.Id,
            fixture.StudyA.Id,
            fixture.UserX.Id);

        Assert.IsInstanceOfType<NotFoundResult>(crossTenantAssignment);
        Assert.AreEqual(0, await fixture.Db.InterpretationRequests.IgnoreQueryFilters().CountAsync());

        var normalInterpreterAssignment = await fixture.CreateRequestAsync(
            fixture.TenantA.Id,
            fixture.AdminA.Id,
            fixture.OrderA.Id,
            fixture.StudyA.Id,
            fixture.SingleClinicInterpreter.Id);

        Assert.IsInstanceOfType<CreatedAtActionResult>(normalInterpreterAssignment);

        var secondaryTenantAssignment = await fixture.CreateRequestAsync(
            fixture.TenantB.Id,
            fixture.AdminB.Id,
            fixture.OrderB.Id,
            fixture.StudyB.Id,
            fixture.UserX.Id);

        Assert.IsInstanceOfType<CreatedAtActionResult>(secondaryTenantAssignment);
        var requests = await fixture.Db.InterpretationRequests.IgnoreQueryFilters().ToListAsync();
        Assert.AreEqual(2, requests.Count);
        Assert.AreEqual(
            fixture.SingleClinicInterpreter.Id,
            requests.Single(request => request.TenantId == fixture.TenantA.Id).AssignedInterpreterId);
        Assert.AreEqual(
            fixture.UserX.Id,
            requests.Single(request => request.TenantId == fixture.TenantB.Id).AssignedInterpreterId);
    }

    private sealed class InterpreterFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private InterpreterFixture(SqliteConnection connection, AppDbContext db, TestTenantContext tenantContext)
        {
            _connection = connection;
            Db = db;
            TenantContext = tenantContext;
        }

        public AppDbContext Db { get; }
        public TestTenantContext TenantContext { get; }
        public Tenant TenantA { get; } = new()
        {
            Id = Guid.NewGuid(),
            Name = "Clinic A",
            Subdomain = $"clinic-a-{Guid.NewGuid():N}",
            ProductType = TenantProductType.Clinic,
            Plan = PlanType.Trial
        };
        public Tenant TenantB { get; } = new()
        {
            Id = Guid.NewGuid(),
            Name = "Clinic B",
            Subdomain = $"clinic-b-{Guid.NewGuid():N}",
            ProductType = TenantProductType.Clinic,
            Plan = PlanType.Trial
        };

        public User UserX { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "user-x@example.test",
            FullName = "User X",
            TenantId = Guid.Empty,
            Role = "Staff"
        };
        public User UserY { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "user-y@example.test",
            FullName = "User Y",
            TenantId = Guid.Empty,
            Role = "Staff"
        };
        public User SingleClinicInterpreter { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "single-interpreter@example.test",
            FullName = "Single Clinic Interpreter",
            TenantId = Guid.Empty,
            Role = "Interpreter"
        };
        public User InactiveInterpreter { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "inactive-interpreter@example.test",
            FullName = "Inactive Interpreter",
            TenantId = Guid.Empty,
            Role = "Interpreter"
        };
        public User AdminA { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "admin-a@example.test",
            FullName = "Clinic A Admin",
            TenantId = Guid.Empty,
            Role = "Admin"
        };
        public User AdminB { get; } = new()
        {
            Id = Guid.NewGuid(),
            Email = "admin-b@example.test",
            FullName = "Clinic B Admin",
            TenantId = Guid.Empty,
            Role = "Admin"
        };
        public ImagingOrder OrderA { get; } = new()
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.Empty,
            AccessionNumber = "CLINIC-A-1",
            Modality = "DX",
            ScheduledStartTime = DateTime.UtcNow
        };
        public ImagingOrder OrderB { get; } = new()
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.Empty,
            AccessionNumber = "CLINIC-B-1",
            Modality = "DX",
            ScheduledStartTime = DateTime.UtcNow
        };
        public ImagingStudy StudyA { get; } = new()
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.Empty,
            AccessionNumber = "CLINIC-A-1",
            StudyInstanceUID = $"1.2.3.{Guid.NewGuid():N}",
            Modality = "DX",
            LocalStoragePath = string.Empty
        };
        public ImagingStudy StudyB { get; } = new()
        {
            Id = Guid.NewGuid(),
            TenantId = Guid.Empty,
            AccessionNumber = "CLINIC-B-1",
            StudyInstanceUID = $"1.2.3.{Guid.NewGuid():N}",
            Modality = "DX",
            LocalStoragePath = string.Empty
        };

        public static async Task<InterpreterFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction<string?, string?>("btrim", value => value?.Trim(), isDeterministic: true);

            var tenantContext = new TestTenantContext();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var db = new AppDbContext(options, tenantContext);
            await db.Database.EnsureCreatedAsync();

            var fixture = new InterpreterFixture(connection, db, tenantContext);
            fixture.UserX.TenantId = fixture.TenantA.Id;
            fixture.UserY.TenantId = fixture.TenantB.Id;
            fixture.SingleClinicInterpreter.TenantId = fixture.TenantA.Id;
            fixture.InactiveInterpreter.TenantId = fixture.TenantA.Id;
            fixture.AdminA.TenantId = fixture.TenantA.Id;
            fixture.AdminB.TenantId = fixture.TenantB.Id;

            fixture.Db.Tenants.AddRange(fixture.TenantA, fixture.TenantB);
            fixture.Db.Users.AddRange(
                fixture.UserX,
                fixture.UserY,
                fixture.SingleClinicInterpreter,
                fixture.InactiveInterpreter,
                fixture.AdminA,
                fixture.AdminB);
            fixture.Db.BusinessUsers.AddRange(
                Membership(fixture.TenantA.Id, fixture.UserX.Id, "Staff", "Doctor"),
                Membership(fixture.TenantB.Id, fixture.UserX.Id, "Interpreter", "Interpreter"),
                Membership(fixture.TenantA.Id, fixture.UserY.Id, "Interpreter", "Interpreter"),
                Membership(fixture.TenantB.Id, fixture.UserY.Id, "Staff", "Doctor"),
                Membership(fixture.TenantA.Id, fixture.SingleClinicInterpreter.Id, "Interpreter", "Interpreter"),
                Membership(fixture.TenantA.Id, fixture.InactiveInterpreter.Id, "Interpreter", "Interpreter", isActive: false),
                Membership(fixture.TenantA.Id, fixture.AdminA.Id, "Admin", "Admin"),
                Membership(fixture.TenantB.Id, fixture.AdminB.Id, "Admin", "Admin"));

            var clientA = new Client
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantA.Id,
                FullName = "Clinic A Client"
            };
            var clientB = new Client
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantB.Id,
                FullName = "Clinic B Client"
            };
            fixture.OrderA.TenantId = fixture.TenantA.Id;
            fixture.OrderA.ClientId = clientA.Id;
            fixture.OrderB.TenantId = fixture.TenantB.Id;
            fixture.OrderB.ClientId = clientB.Id;
            fixture.StudyA.TenantId = fixture.TenantA.Id;
            fixture.StudyA.ClientId = clientA.Id;
            fixture.StudyA.ImagingOrderId = fixture.OrderA.Id;
            fixture.StudyB.TenantId = fixture.TenantB.Id;
            fixture.StudyB.ClientId = clientB.Id;
            fixture.StudyB.ImagingOrderId = fixture.OrderB.Id;
            fixture.Db.Clients.AddRange(clientA, clientB);
            fixture.Db.ImagingOrders.AddRange(fixture.OrderA, fixture.OrderB);
            fixture.Db.ImagingStudies.AddRange(fixture.StudyA, fixture.StudyB);
            await fixture.Db.SaveChangesAsync();

            return fixture;
        }

        public async Task<HashSet<Guid>> GetInterpreterIdsAsync(Guid tenantId)
        {
            TenantContext.SetTenant(tenantId);
            var result = await CreateController(TenantContext, tenantId == TenantA.Id ? AdminA.Id : AdminB.Id)
                .GetInterpreters(CancellationToken.None);
            Assert.IsInstanceOfType<OkObjectResult>(result);

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)result).Value));
            return json.RootElement.EnumerateArray()
                .Select(element => element.GetProperty("userId").GetGuid())
                .ToHashSet();
        }

        public async Task<IActionResult> CreateRequestAsync(
            Guid tenantId,
            Guid actorUserId,
            Guid imagingOrderId,
            Guid imagingStudyId,
            Guid assignedInterpreterId)
        {
            TenantContext.SetTenant(tenantId);
            TenantContext.SetUserId(actorUserId);
            var controller = CreateController(TenantContext, actorUserId);
            return await controller.Create(
                imagingOrderId,
                new CreateInterpretationRequestRequest(assignedInterpreterId, imagingStudyId),
                CancellationToken.None);
        }

        private ImagingInterpretationsController CreateController(TestTenantContext tenantContext, Guid actorUserId)
        {
            var controller = new ImagingInterpretationsController(Db, tenantContext, new NoOpEmailService())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.NameIdentifier, actorUserId.ToString()),
                            new Claim(ClaimTypes.Role, "Admin")
                        ], "test"))
                    }
                }
            };
            return controller;
        }

        private static BusinessUser Membership(
            Guid tenantId,
            Guid userId,
            string role,
            string roleLabel,
            bool isActive = true) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = userId,
            Role = role,
            RoleLabel = roleLabel,
            IsActive = isActive
        };

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
