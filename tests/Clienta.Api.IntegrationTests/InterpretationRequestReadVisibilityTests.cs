using System.Security.Claims;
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
public sealed class InterpretationRequestReadVisibilityTests
{
    [TestMethod]
    public async Task CurrentTenantReadsCompletedRequestWhenInterpreterLegacyTenantDiffers()
    {
        await using var fixture = await ReadVisibilityFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        fixture.TenantContext.SetUserId(fixture.StaffA.Id);
        var controller = fixture.CreateController(context, fixture.StaffA.Id, "Staff");

        var result = await controller.Get(fixture.OrderA.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        var request = (InterpretationRequestDto)((OkObjectResult)result).Value!;
        Assert.AreEqual(fixture.RequestA.Id, request.Id);
        Assert.AreEqual(InterpretationRequestStatuses.Completed, request.Status);
        Assert.AreEqual(fixture.SharedInterpreter.FullName, request.AssignedInterpreterName);
        Assert.AreEqual("Clinic A findings", request.Report!.Content);
        Assert.AreEqual(InterpretationContentFormat.PlainText, request.Report.ContentFormat);
        Assert.IsTrue(request.HasFinalPdf);

        var listResult = await controller.List(CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(listResult);
        var listedRequest = ((IEnumerable<InterpretationRequestListItemDto>)
            ((OkObjectResult)listResult).Value!)
            .Single(item => item.Id == fixture.RequestA.Id);
        Assert.AreEqual(fixture.SharedInterpreter.FullName, listedRequest.AssignedInterpreterName);

        var deliveryResult = await controller.UpdateDeliveryStatus(
            fixture.RequestA.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(deliveryResult);
        Assert.AreEqual(
            fixture.SharedInterpreter.FullName,
            ((InterpretationRequestDto)((OkObjectResult)deliveryResult).Value!).AssignedInterpreterName);
    }

    [TestMethod]
    public async Task CurrentTenantCannotReadAnotherTenantsInterpretationRequest()
    {
        await using var fixture = await ReadVisibilityFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        var controller = fixture.CreateController(context, fixture.StaffA.Id, "Staff");

        Assert.IsInstanceOfType(
            await controller.Get(fixture.OrderB.Id, CancellationToken.None),
            typeof(NotFoundResult));
    }

    [TestMethod]
    public async Task SingleClinicInterpreterRequestRemainsVisible()
    {
        await using var fixture = await ReadVisibilityFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        var controller = fixture.CreateController(context, fixture.StaffA.Id, "Staff");

        var result = await controller.Get(fixture.OrderSingle.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        var request = (InterpretationRequestDto)((OkObjectResult)result).Value!;
        Assert.AreEqual(fixture.SingleClinicInterpreter.FullName, request.AssignedInterpreterName);
    }

    [TestMethod]
    public async Task ReportPdfIsAvailableOnlyInItsOwningTenant()
    {
        await using var fixture = await ReadVisibilityFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.StaffA.Id, "Staff");

        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        var owningTenantResult = await controller.GetReportPdf(
            fixture.RequestA.Id,
            false,
            CancellationToken.None);
        Assert.IsInstanceOfType<FileContentResult>(owningTenantResult);

        fixture.TenantContext.SetTenant(fixture.ClinicB.Id);
        var otherTenantResult = await controller.GetReportPdf(
            fixture.RequestA.Id,
            false,
            CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(otherTenantResult);
    }

    [TestMethod]
    public async Task HtmlReportPdfIsAvailableWhenAStoredDocumentExists()
    {
        await using var fixture = await ReadVisibilityFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var report = await context.InterpretationReports.SingleAsync(
            item => item.InterpretationRequestId == fixture.RequestA.Id);
        report.ContentFormat = InterpretationContentFormat.Html;
        await context.SaveChangesAsync();

        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        var controller = fixture.CreateController(context, fixture.StaffA.Id, "Staff");
        var result = await controller.GetReportPdf(
            fixture.RequestA.Id,
            false,
            CancellationToken.None);

        Assert.IsInstanceOfType<FileContentResult>(result);
        CollectionAssert.AreEqual(
            new byte[] { 1, 2, 3 },
            ((FileContentResult)result).FileContents);
    }

    private sealed class ReadVisibilityFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private ReadVisibilityFixture(SqliteConnection connection)
        {
            _connection = connection;
        }

        public TestTenantContext TenantContext { get; } = new();
        public Tenant ClinicA { get; } = CreateTenant("read-a");
        public Tenant ClinicB { get; } = CreateTenant("read-b");
        public User SharedInterpreter { get; } = CreateUser("shared-interpreter", "Shared Interpreter");
        public User SingleClinicInterpreter { get; } = CreateUser("single-interpreter", "Single Clinic Interpreter");
        public User StaffA { get; } = CreateUser("staff-a", "Clinic A Staff");
        public User StaffB { get; } = CreateUser("staff-b", "Clinic B Staff");
        public Client ClientA { get; } = new() { Id = Guid.NewGuid(), FullName = "Clinic A Client" };
        public Client ClientB { get; } = new() { Id = Guid.NewGuid(), FullName = "Clinic B Client" };
        public ImagingOrder OrderA { get; private set; } = null!;
        public ImagingOrder OrderB { get; private set; } = null!;
        public ImagingOrder OrderSingle { get; private set; } = null!;
        public InterpretationRequest RequestA { get; private set; } = null!;
        public InterpretationRequest RequestB { get; private set; } = null!;

        public static async Task<ReadVisibilityFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var fixture = new ReadVisibilityFixture(connection);
            fixture.SharedInterpreter.TenantId = fixture.ClinicB.Id;
            fixture.SharedInterpreter.Role = "Admin";
            fixture.SingleClinicInterpreter.TenantId = fixture.ClinicA.Id;
            fixture.SingleClinicInterpreter.Role = "Interpreter";
            fixture.StaffA.TenantId = fixture.ClinicA.Id;
            fixture.StaffA.Role = "Staff";
            fixture.StaffB.TenantId = fixture.ClinicB.Id;
            fixture.StaffB.Role = "Staff";
            fixture.ClientA.TenantId = fixture.ClinicA.Id;
            fixture.ClientB.TenantId = fixture.ClinicB.Id;

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            await using var context = new AppDbContext(options, fixture.TenantContext);
            await context.Database.EnsureCreatedAsync();

            context.Tenants.AddRange(fixture.ClinicA, fixture.ClinicB);
            context.Users.AddRange(
                fixture.SharedInterpreter,
                fixture.SingleClinicInterpreter,
                fixture.StaffA,
                fixture.StaffB);
            context.BusinessUsers.AddRange(
                CreateMembership(fixture.ClinicA.Id, fixture.SharedInterpreter.Id, "Interpreter"),
                CreateMembership(fixture.ClinicB.Id, fixture.SharedInterpreter.Id, "Admin"),
                CreateMembership(fixture.ClinicA.Id, fixture.SingleClinicInterpreter.Id, "Interpreter"),
                CreateMembership(fixture.ClinicA.Id, fixture.StaffA.Id, "Staff"),
                CreateMembership(fixture.ClinicB.Id, fixture.StaffB.Id, "Staff"));
            context.Clients.AddRange(fixture.ClientA, fixture.ClientB);
            await context.SaveChangesAsync();

            fixture.OrderA = CreateOrder(fixture.ClinicA.Id, fixture.ClientA.Id, "READ-A");
            fixture.OrderSingle = CreateOrder(fixture.ClinicA.Id, fixture.ClientA.Id, "READ-SINGLE");
            fixture.OrderB = CreateOrder(fixture.ClinicB.Id, fixture.ClientB.Id, "READ-B");
            context.ImagingOrders.AddRange(fixture.OrderA, fixture.OrderSingle, fixture.OrderB);
            await context.SaveChangesAsync();

            var studyA = CreateStudy(fixture.ClinicA.Id, fixture.ClientA.Id, fixture.OrderA.Id, "READ-A");
            var studySingle = CreateStudy(fixture.ClinicA.Id, fixture.ClientA.Id, fixture.OrderSingle.Id, "READ-SINGLE");
            var studyB = CreateStudy(fixture.ClinicB.Id, fixture.ClientB.Id, fixture.OrderB.Id, "READ-B");
            context.ImagingStudies.AddRange(studyA, studySingle, studyB);
            await context.SaveChangesAsync();

            fixture.RequestA = CreateRequest(
                fixture.ClinicA.Id,
                fixture.OrderA.Id,
                studyA.Id,
                fixture.SharedInterpreter.Id,
                fixture.StaffA.Id,
                InterpretationRequestStatuses.Completed);
            var requestSingle = CreateRequest(
                fixture.ClinicA.Id,
                fixture.OrderSingle.Id,
                studySingle.Id,
                fixture.SingleClinicInterpreter.Id,
                fixture.StaffA.Id,
                InterpretationRequestStatuses.InProgress);
            fixture.RequestB = CreateRequest(
                fixture.ClinicB.Id,
                fixture.OrderB.Id,
                studyB.Id,
                fixture.SharedInterpreter.Id,
                fixture.StaffB.Id,
                InterpretationRequestStatuses.Completed);
            context.InterpretationRequests.AddRange(fixture.RequestA, requestSingle, fixture.RequestB);
            await context.SaveChangesAsync();

            var reportA = CreateReport(fixture.ClinicA.Id, fixture.RequestA.Id, "Clinic A findings");
            var reportB = CreateReport(fixture.ClinicB.Id, fixture.RequestB.Id, "Clinic B findings");
            context.InterpretationReports.AddRange(reportA, reportB);
            await context.SaveChangesAsync();
            context.InterpretationReportDocuments.AddRange(
                CreateDocument(fixture.ClinicA.Id, fixture.RequestA.Id, reportA.Id, fixture.StaffA.Id),
                CreateDocument(fixture.ClinicB.Id, fixture.RequestB.Id, reportB.Id, fixture.StaffB.Id));
            await context.SaveChangesAsync();

            return fixture;
        }

        public AppDbContext CreateContext() => new(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options,
            TenantContext);

        public ImagingInterpretationsController CreateController(
            AppDbContext context,
            Guid userId,
            string role)
        {
            var controller = new ImagingInterpretationsController(context, TenantContext, null!);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        new Claim(ClaimTypes.Role, role)
                    ], "test")),
                },
            };
            return controller;
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
        }

        private static Tenant CreateTenant(string prefix) => new()
        {
            Id = Guid.NewGuid(),
            Name = prefix,
            Subdomain = $"{prefix}-{Guid.NewGuid():N}",
            ProductType = TenantProductType.Clinic,
            Plan = PlanType.Trial,
        };

        private static User CreateUser(string emailPrefix, string fullName) => new()
        {
            Id = Guid.NewGuid(),
            Email = $"{emailPrefix}-{Guid.NewGuid():N}@example.test",
            FullName = fullName,
            PasswordHash = "test-hash",
            IsActive = true,
        };

        private static BusinessUser CreateMembership(Guid tenantId, Guid userId, string role) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = userId,
            Role = role,
            RoleLabel = role,
            IsActive = true,
        };

        private static ImagingOrder CreateOrder(Guid tenantId, Guid clientId, string accessionNumber) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ClientId = clientId,
            AccessionNumber = accessionNumber,
            Modality = "DX",
            ScheduledStartTime = DateTime.UtcNow,
        };

        private static ImagingStudy CreateStudy(
            Guid tenantId,
            Guid clientId,
            Guid imagingOrderId,
            string accessionNumber) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ClientId = clientId,
            ImagingOrderId = imagingOrderId,
            AccessionNumber = accessionNumber,
            StudyInstanceUID = $"1.2.3.{Guid.NewGuid():N}",
            Modality = "DX",
            LocalStoragePath = string.Empty,
        };

        private static InterpretationRequest CreateRequest(
            Guid tenantId,
            Guid imagingOrderId,
            Guid imagingStudyId,
            Guid interpreterId,
            Guid requestedByUserId,
            string status) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ImagingOrderId = imagingOrderId,
            ImagingStudyId = imagingStudyId,
            AssignedInterpreterId = interpreterId,
            RequestedByUserId = requestedByUserId,
            RequestedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Status = status,
        };

        private static InterpretationReport CreateReport(
            Guid tenantId,
            Guid requestId,
            string content) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InterpretationRequestId = requestId,
            Content = content,
            CreatedAt = DateTime.UtcNow,
        };

        private static InterpretationReportDocument CreateDocument(
            Guid tenantId,
            Guid requestId,
            Guid reportId,
            Guid createdByUserId) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InterpretationRequestId = requestId,
            InterpretationReportId = reportId,
            Version = 1,
            Content = [1, 2, 3],
            ContentType = "application/pdf",
            FileName = "report.pdf",
            FileSize = 3,
            Sha256 = "test-hash",
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = createdByUserId,
        };
    }
}
