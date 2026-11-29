using System.Security.Claims;
using System.Reflection;
using Clienta.Api.Authorization;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class ImagingInterpretationOverviewTests
{
    [TestMethod]
    public async Task ListsOneLatestStudyPerPerformedOrderAndMapsOnlyThreeOverviewStatuses()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var result = await fixture.CreateController(db).Get(period: "all");

        Assert.IsInstanceOfType<OkObjectResult>(result);
        var response = (InterpretationOverviewResponse)((OkObjectResult)result).Value!;
        Assert.AreEqual(5, response.Summary.TotalExams);
        Assert.AreEqual(2, response.Summary.NotSentCount);
        Assert.AreEqual(2, response.Summary.PendingCount);
        Assert.AreEqual(1, response.Summary.CompletedCount);
        Assert.AreEqual(response.Summary.TotalExams, response.Summary.NotSentCount +
            response.Summary.PendingCount + response.Summary.CompletedCount);
        Assert.AreEqual(5, response.Pagination.TotalCount);
        Assert.AreEqual(5, response.Items.Count);

        var latestStudyRow = response.Items.Single(item => item.ImagingOrderId == fixture.MultiStudyOrder.Id);
        Assert.AreEqual(fixture.LatestStudy.Id, latestStudyRow.ImagingStudyId);
        Assert.AreEqual("NotSent", latestStudyRow.OverviewStatus);
        Assert.AreEqual(fixture.CancelledOrder.Id, response.Items.Single(item =>
            item.ImagingOrderId == fixture.CancelledOrder.Id).ImagingOrderId);
        Assert.IsFalse(response.Items.Any(item => item.ImagingOrderId == fixture.ScheduledOrder.Id));
        Assert.IsFalse(response.Items.Any(item => item.ImagingStudyId == fixture.OrphanStudy.Id));

        Assert.AreEqual("Pending", response.Items.Single(item =>
            item.ImagingOrderId == fixture.PendingOrder.Id).OverviewStatus);
        Assert.AreEqual(fixture.InterpreterA.Id, response.Items.Single(item =>
            item.ImagingOrderId == fixture.PendingOrder.Id).InterpreterId);
        Assert.AreEqual(InterpretationRequestStatuses.InProgress, response.Items.Single(item =>
            item.ImagingOrderId == fixture.InProgressOrder.Id).ActualInterpretationStatus);
        var completed = response.Items.Single(item => item.ImagingOrderId == fixture.CompletedOrder.Id);
        Assert.AreEqual("Completed", completed.OverviewStatus);
        Assert.IsTrue(completed.HasReportPdf);
        Assert.IsNull(completed.SentToClientAt);
    }

    [TestMethod]
    public async Task StatusFilterChangesRowsAndTotalCountButNotSummaryCounts()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();

        var all = (InterpretationOverviewResponse)((OkObjectResult)
            await fixture.CreateController(db).Get(period: "all")).Value!;
        var pendingResult = (OkObjectResult)await fixture.CreateController(db).Get(
            period: "all",
            status: "Pending");
        var pending = (InterpretationOverviewResponse)pendingResult.Value!;

        Assert.AreEqual(2, pending.Pagination.TotalCount);
        Assert.IsTrue(pending.Items.All(item => item.OverviewStatus == "Pending"));
        Assert.AreEqual(all.Summary, pending.Summary);
    }

    [TestMethod]
    public async Task DeletedRequestIsNotSentAndResubmittedRequestUsesItsCurrentStatus()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        Guid resubmittedId;
        await using (var db = fixture.CreateContext())
        {
            var oldRequest = await db.InterpretationRequests.SingleAsync(request =>
                request.ImagingOrderId == fixture.PendingOrder.Id);
            db.InterpretationRequests.Remove(oldRequest);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateContext())
        {
            var withoutRequest = (InterpretationOverviewResponse)((OkObjectResult)
                await fixture.CreateController(db).Get(period: "all")).Value!;
            Assert.AreEqual("NotSent", withoutRequest.Items.Single(item =>
                item.ImagingOrderId == fixture.PendingOrder.Id).OverviewStatus);

            var resubmitted = CreateRequest(
                fixture.TenantA.Id,
                fixture.PendingOrder.Id,
                fixture.PendingStudy.Id,
                fixture.InterpreterA.Id,
                fixture.StaffA.Id,
                InterpretationRequestStatuses.Completed);
            resubmittedId = resubmitted.Id;
            db.InterpretationRequests.Add(resubmitted);
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateContext())
        {
            var response = (InterpretationOverviewResponse)((OkObjectResult)
                await fixture.CreateController(db).Get(period: "all")).Value!;
            var item = response.Items.Single(row => row.ImagingOrderId == fixture.PendingOrder.Id);
            Assert.AreEqual("Completed", item.OverviewStatus);
            Assert.AreEqual(resubmittedId, item.InterpretationRequestId);
        }
    }

    [TestMethod]
    public async Task CustomDatesIncludeBothLocalCalendarDaysAndCombinedFiltersWorkTogether()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var controller = fixture.CreateController(db);

        var result = await controller.Get(
            period: "custom",
            fromDate: fixture.FilterStartDate,
            toDate: fixture.FilterEndDate,
            clientName: "  EXAMPLE ",
            clientIdNumber: "123",
            accessionNumber: "FILTER",
            status: "Pending",
            modality: "dx",
            interpreterId: fixture.InterpreterA.Id,
            page: 1,
            pageSize: 10);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        var response = (InterpretationOverviewResponse)((OkObjectResult)result).Value!;
        var item = response.Items.Single();
        Assert.AreEqual(fixture.PendingOrder.Id, item.ImagingOrderId);
        Assert.AreEqual("Pending", item.OverviewStatus);

        var invalidRange = await fixture.CreateController(fixture.CreateContext()).Get(
            period: "custom",
            fromDate: fixture.FilterEndDate,
            toDate: fixture.FilterStartDate);
        Assert.IsInstanceOfType<BadRequestObjectResult>(invalidRange);

        await using var missingDatesDb = fixture.CreateContext();
        var missingCustomDates = await fixture.CreateController(missingDatesDb).Get(period: "custom");
        Assert.IsInstanceOfType<BadRequestObjectResult>(missingCustomDates);
    }

    [TestMethod]
    public async Task DateBoundariesUseIsraelLocalMidnightsAndCustomEndDateIsInclusive()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        var timeZone = BusinessTimeZoneResolver.Resolve();
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(
            fixture.FilterStartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            timeZone);
        var endExclusiveUtc = TimeZoneInfo.ConvertTimeToUtc(
            fixture.FilterEndDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            timeZone);
        Assert.IsTrue(fixture.PendingStudy.ReceivedAt >= startUtc);
        Assert.IsTrue(fixture.PendingStudy.ReceivedAt < endExclusiveUtc);
        Assert.IsTrue(fixture.LatestStudy.ReceivedAt >= startUtc);
        Assert.IsTrue(fixture.LatestStudy.ReceivedAt < endExclusiveUtc);

        await using var db = fixture.CreateContext();
        var beforeOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "BOUNDARY-BEFORE");
        var startOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "BOUNDARY-START");
        var endOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "BOUNDARY-END");
        var afterOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "BOUNDARY-AFTER");
        db.ImagingOrders.AddRange(beforeOrder, startOrder, endOrder, afterOrder);
        await db.SaveChangesAsync();
        db.ImagingStudies.AddRange(
            CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, beforeOrder.Id, startUtc.AddTicks(-1)),
            CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, startOrder.Id, startUtc),
            CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, endOrder.Id, endExclusiveUtc.AddTicks(-1)),
            CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, afterOrder.Id, endExclusiveUtc));
        await db.SaveChangesAsync();

        var result = await fixture.CreateController(db).Get(
            period: "custom",
            fromDate: fixture.FilterStartDate,
            toDate: fixture.FilterEndDate);
        var response = (InterpretationOverviewResponse)((OkObjectResult)result).Value!;
        Assert.IsTrue(response.Items.All(item =>
            item.ReceivedAt >= startUtc && item.ReceivedAt < endExclusiveUtc));
        CollectionAssert.Contains(response.Items.Select(item => item.AccessionNumber).ToArray(), "BOUNDARY-START");
        CollectionAssert.Contains(response.Items.Select(item => item.AccessionNumber).ToArray(), "BOUNDARY-END");
        CollectionAssert.DoesNotContain(response.Items.Select(item => item.AccessionNumber).ToArray(), "BOUNDARY-BEFORE");
        CollectionAssert.DoesNotContain(response.Items.Select(item => item.AccessionNumber).ToArray(), "BOUNDARY-AFTER");
    }

    [TestMethod]
    public async Task NamedPeriodsIncludeTodayForLastSevenAndLastThirtyDays()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var controller = fixture.CreateController(db);

        var today = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "today")).Value!;
        var yesterday = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "yesterday")).Value!;
        var lastSeven = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "last7days")).Value!;
        var lastThirty = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "last30days")).Value!;

        Assert.AreEqual(0, today.Pagination.TotalCount);
        Assert.AreEqual(0, yesterday.Pagination.TotalCount);
        Assert.AreEqual(5, lastSeven.Pagination.TotalCount);
        Assert.AreEqual(5, lastThirty.Pagination.TotalCount);
    }

    [TestMethod]
    public async Task OverviewQueryTranslatesWithPostgreSqlProviderWithoutConnecting()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=translation_only;Username=test;Password=test")
            .Options;
        await using var db = new AppDbContext(options, fixture.TenantContext);
        var controller = fixture.CreateController(db);
        var method = typeof(ImagingInterpretationOverviewController).GetMethod(
            "BuildExamQuery",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var query = (IQueryable)method.Invoke(controller, [fixture.TenantA.Id])!;
        var sql = query.ToQueryString();

        Assert.IsFalse(string.IsNullOrWhiteSpace(sql));
        StringAssert.Contains(sql, "ORDER BY i1.\"ReceivedAt\" DESC, i1.\"Id\" DESC");
    }

    [TestMethod]
    public async Task PaginationIsStableAndInvalidParametersAreRejected()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var controller = fixture.CreateController(db);
        var first = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "all", page: 1, pageSize: 2)).Value!;
        var repeated = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "all", page: 1, pageSize: 2)).Value!;
        var second = (InterpretationOverviewResponse)((OkObjectResult)
            await controller.Get(period: "all", page: 2, pageSize: 2)).Value!;

        CollectionAssert.AreEqual(
            first.Items.Select(item => item.ImagingStudyId).ToArray(),
            repeated.Items.Select(item => item.ImagingStudyId).ToArray());
        Assert.IsTrue(first.Items.Select(item => item.ImagingStudyId)
            .Intersect(second.Items.Select(item => item.ImagingStudyId)).Count() == 0);

        Assert.IsInstanceOfType<BadRequestObjectResult>(
            await controller.Get(period: "all", page: 0));
        Assert.IsInstanceOfType<BadRequestObjectResult>(
            await controller.Get(period: "all", pageSize: 101));
        Assert.IsInstanceOfType<BadRequestObjectResult>(
            await controller.Get(period: "all", status: "InProgress"));
    }

    [TestMethod]
    public async Task QueriesRemainTenantScopedAndEndpointRequiresBothExistingPolicies()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var result = (InterpretationOverviewResponse)((OkObjectResult)
            await fixture.CreateController(db).Get(period: "all")).Value!;
        Assert.IsFalse(result.Items.Any(item => item.ImagingOrderId == fixture.OrderB.Id));
        Assert.IsFalse(result.Items.Any(item => item.ClientId == fixture.ClientB.Id));

        var policies = typeof(ImagingInterpretationOverviewController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>()
            .Select(attribute => attribute.Policy)
            .ToArray();
        CollectionAssert.AreEquivalent(
            new[] { "manage_appointments", "view_clients" },
            policies);
        Assert.IsTrue(typeof(ImagingInterpretationOverviewController)
            .GetCustomAttributes(typeof(TypeFilterAttribute), inherit: true)
            .Cast<TypeFilterAttribute>()
            .Any(attribute => attribute.ImplementationType == typeof(RequireMedicalImagingEntitlementFilter)));

        fixture.TenantContext.SetTenant(fixture.TenantB.Id);
        await using var tenantBDb = fixture.CreateContext();
        var tenantBResult = (InterpretationOverviewResponse)((OkObjectResult)
            await fixture.CreateController(tenantBDb).Get(period: "all")).Value!;
        Assert.IsTrue(tenantBResult.Items.Any(item => item.ImagingOrderId == fixture.OrderB.Id));
        Assert.IsFalse(tenantBResult.Items.Any(item => item.ImagingOrderId == fixture.PendingOrder.Id));
    }

    [TestMethod]
    public async Task UnknownRequestStatusFailsExplicitlyInsteadOfBeingMisclassified()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using (var db = fixture.CreateContext())
        {
            var request = await db.InterpretationRequests.SingleAsync(item =>
                item.ImagingOrderId == fixture.PendingOrder.Id);
            request.Status = "Unexpected";
            await db.SaveChangesAsync();
        }

        await using var queryDb = fixture.CreateContext();
        var result = await fixture.CreateController(queryDb).Get(period: "all");
        Assert.IsInstanceOfType<ObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status500InternalServerError, ((ObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task OverviewPoliciesRequireAnActiveTenantMembershipForBothPermissions()
    {
        await using var fixture = await OverviewFixture.CreateAsync();
        await using var db = fixture.CreateContext();
        var handler = new PermissionHandler(db);
        var requirements = new IAuthorizationRequirement[]
        {
            new PermissionRequirement("manage_appointments"),
            new PermissionRequirement("view_clients")
        };
        var identity = new ClaimsIdentity(
        [
            new Claim("sub", fixture.StaffA.Id.ToString()),
            new Claim("tenant_id", fixture.TenantA.Id.ToString()),
            new Claim(ClaimTypes.Role, "Staff")
        ], "test");
        var authorized = new AuthorizationHandlerContext(
            requirements,
            new ClaimsPrincipal(identity),
            resource: null);
        await handler.HandleAsync(authorized);
        Assert.IsFalse(authorized.HasSucceeded);

        var activeAdmin = new AuthorizationHandlerContext(
            requirements,
            new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", fixture.TenantAdmin.Id.ToString()),
                new Claim("tenant_id", fixture.TenantA.Id.ToString()),
                new Claim(ClaimTypes.Role, "Admin")
            ], "test")),
            resource: null);
        await handler.HandleAsync(activeAdmin);
        Assert.IsTrue(activeAdmin.HasSucceeded);

        var noMembership = new AuthorizationHandlerContext(
            requirements,
            new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", Guid.NewGuid().ToString()),
                new Claim("tenant_id", fixture.TenantA.Id.ToString()),
                new Claim(ClaimTypes.Role, "Admin")
            ], "test")),
            resource: null);
        await handler.HandleAsync(noMembership);
        Assert.IsFalse(noMembership.HasSucceeded);
    }

    private sealed class OverviewFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private OverviewFixture(SqliteConnection connection) => _connection = connection;

        public TestTenantContext TenantContext { get; } = new();
        public Tenant TenantA { get; } = CreateTenant("overview-a", PlanType.Enterprise);
        public Tenant TenantB { get; } = CreateTenant("overview-b", PlanType.Trial);
        public Client ClientA { get; } = new()
        {
            Id = Guid.NewGuid(),
            FullName = "Alice Example",
            IdNumber = "123456789"
        };
        public Client ClientB { get; } = new()
        {
            Id = Guid.NewGuid(),
            FullName = "Other Tenant Client",
            IdNumber = "987654321"
        };
        public User InterpreterA { get; } = CreateUser("overview-interpreter", "Overview Interpreter");
        public User StaffA { get; } = CreateUser("overview-staff", "Overview Staff");
        public User TenantAdmin { get; } = CreateUser("overview-admin", "Overview Admin");
        public ImagingOrder MultiStudyOrder { get; private set; } = null!;
        public ImagingOrder PendingOrder { get; private set; } = null!;
        public ImagingOrder InProgressOrder { get; private set; } = null!;
        public ImagingOrder CompletedOrder { get; private set; } = null!;
        public ImagingOrder CancelledOrder { get; private set; } = null!;
        public ImagingOrder ScheduledOrder { get; private set; } = null!;
        public ImagingOrder OrderB { get; private set; } = null!;
        public ImagingStudy LatestStudy { get; private set; } = null!;
        public ImagingStudy PendingStudy { get; private set; } = null!;
        public ImagingStudy OrphanStudy { get; private set; } = null!;
        public DateOnly FilterStartDate { get; private set; }
        public DateOnly FilterEndDate { get; private set; }

        public static async Task<OverviewFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var fixture = new OverviewFixture(connection);
            fixture.FilterStartDate = BusinessTimeZoneResolver.ToLocalDate(DateTime.UtcNow).AddDays(-2);
            fixture.FilterEndDate = fixture.FilterStartDate.AddDays(1);
            fixture.ClientA.TenantId = fixture.TenantA.Id;
            fixture.ClientB.TenantId = fixture.TenantB.Id;
            fixture.InterpreterA.Role = "Admin";
            fixture.InterpreterA.TenantId = fixture.TenantB.Id;
            fixture.StaffA.TenantId = fixture.TenantA.Id;
            fixture.TenantAdmin.TenantId = fixture.TenantA.Id;
            fixture.TenantAdmin.Role = "Admin";

            await using var context = fixture.CreateContext();
            await context.Database.EnsureCreatedAsync();
            context.Tenants.AddRange(fixture.TenantA, fixture.TenantB);
            context.Users.AddRange(fixture.InterpreterA, fixture.StaffA, fixture.TenantAdmin);
            context.BusinessUsers.AddRange(
                CreateMembership(fixture.TenantA.Id, fixture.InterpreterA.Id, "Interpreter"),
                CreateMembership(fixture.TenantB.Id, fixture.InterpreterA.Id, "Admin"),
                CreateMembership(fixture.TenantA.Id, fixture.StaffA.Id, "Staff"),
                CreateMembership(fixture.TenantA.Id, fixture.TenantAdmin.Id, "Admin"));
            context.Clients.AddRange(fixture.ClientA, fixture.ClientB);
            await context.SaveChangesAsync();

            fixture.MultiStudyOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-MULTI");
            fixture.PendingOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-FILTER-PENDING");
            fixture.InProgressOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-INPROGRESS");
            fixture.CompletedOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-COMPLETED");
            fixture.CancelledOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-CANCELLED");
            fixture.CancelledOrder.Status = ImagingOrderStatuses.Cancelled;
            fixture.ScheduledOrder = CreateOrder(fixture.TenantA.Id, fixture.ClientA.Id, "OVERVIEW-SCHEDULED");
            fixture.OrderB = CreateOrder(fixture.TenantB.Id, fixture.ClientB.Id, "OVERVIEW-OTHER-TENANT");
            context.ImagingOrders.AddRange(
                fixture.MultiStudyOrder,
                fixture.PendingOrder,
                fixture.InProgressOrder,
                fixture.CompletedOrder,
                fixture.CancelledOrder,
                fixture.ScheduledOrder,
                fixture.OrderB);
            await context.SaveChangesAsync();

            var filterStartUtc = TimeZoneInfo.ConvertTimeToUtc(
                fixture.FilterStartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
                BusinessTimeZoneResolver.Resolve());
            var latestReceivedAt = filterStartUtc.AddHours(12);
            var oldStudy = CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, fixture.MultiStudyOrder.Id, latestReceivedAt.AddDays(-1));
            fixture.LatestStudy = CreateStudy(
                fixture.TenantA.Id, fixture.ClientA.Id, fixture.MultiStudyOrder.Id, latestReceivedAt);
            fixture.PendingStudy = CreateStudy(
                fixture.TenantA.Id, fixture.ClientA.Id, fixture.PendingOrder.Id, latestReceivedAt.AddHours(1));
            var inProgressStudy = CreateStudy(
                fixture.TenantA.Id, fixture.ClientA.Id, fixture.InProgressOrder.Id, latestReceivedAt.AddHours(2));
            var completedStudy = CreateStudy(
                fixture.TenantA.Id, fixture.ClientA.Id, fixture.CompletedOrder.Id, latestReceivedAt.AddHours(3));
            var cancelledStudy = CreateStudy(
                fixture.TenantA.Id, fixture.ClientA.Id, fixture.CancelledOrder.Id, latestReceivedAt.AddHours(4));
            fixture.OrphanStudy = CreateStudy(fixture.TenantA.Id, fixture.ClientA.Id, null, latestReceivedAt.AddHours(5));
            var studyB = CreateStudy(fixture.TenantB.Id, fixture.ClientB.Id, fixture.OrderB.Id, latestReceivedAt.AddHours(6));
            context.ImagingStudies.AddRange(
                oldStudy,
                fixture.LatestStudy,
                fixture.PendingStudy,
                inProgressStudy,
                completedStudy,
                cancelledStudy,
                fixture.OrphanStudy,
                studyB);
            await context.SaveChangesAsync();

            var pendingRequest = CreateRequest(
                fixture.TenantA.Id, fixture.PendingOrder.Id, fixture.PendingStudy.Id,
                fixture.InterpreterA.Id, fixture.StaffA.Id, InterpretationRequestStatuses.Pending);
            var inProgressRequest = CreateRequest(
                fixture.TenantA.Id, fixture.InProgressOrder.Id, inProgressStudy.Id,
                fixture.InterpreterA.Id, fixture.StaffA.Id, InterpretationRequestStatuses.InProgress);
            var completedRequest = CreateRequest(
                fixture.TenantA.Id, fixture.CompletedOrder.Id, completedStudy.Id,
                fixture.InterpreterA.Id, fixture.StaffA.Id, InterpretationRequestStatuses.Completed);
            var requestB = CreateRequest(
                fixture.TenantB.Id, fixture.OrderB.Id, studyB.Id,
                fixture.InterpreterA.Id, fixture.StaffA.Id, InterpretationRequestStatuses.Pending);
            context.InterpretationRequests.AddRange(pendingRequest, inProgressRequest, completedRequest, requestB);
            await context.SaveChangesAsync();

            completedRequest.CompletedAt = latestReceivedAt.AddHours(4);
            var report = new InterpretationReport
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantA.Id,
                InterpretationRequestId = completedRequest.Id,
                Content = "not loaded by overview",
            };
            context.InterpretationReports.Add(report);
            await context.SaveChangesAsync();
            context.InterpretationReportDocuments.Add(new InterpretationReportDocument
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.TenantA.Id,
                InterpretationRequestId = completedRequest.Id,
                InterpretationReportId = report.Id,
                Version = 1,
                Content = [1, 2, 3],
                ContentType = "application/pdf",
                FileName = "report.pdf",
                FileSize = 3,
                Sha256 = "test-hash",
                CreatedByUserId = fixture.StaffA.Id,
            });
            await context.SaveChangesAsync();
            fixture.TenantContext.SetTenant(fixture.TenantA.Id);
            return fixture;
        }

        public AppDbContext CreateContext() => new(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options,
            TenantContext);

        public ImagingInterpretationOverviewController CreateController(AppDbContext db)
        {
            var controller = new ImagingInterpretationOverviewController(
                db,
                TenantContext,
                NullLogger<ImagingInterpretationOverviewController>.Instance);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, StaffA.Id.ToString()),
                        new Claim(ClaimTypes.Role, "Staff")
                    ], "test"))
                }
            };
            return controller;
        }

        public async ValueTask DisposeAsync() => await _connection.DisposeAsync();

        private static Tenant CreateTenant(string name, PlanType plan) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Subdomain = $"{name}-{Guid.NewGuid():N}",
            ProductType = TenantProductType.Clinic,
            Plan = plan,
            SubscriptionStatus = plan == PlanType.Trial
                ? SubscriptionStatus.Trialing
                : SubscriptionStatus.Active,
            TrialEndsAt = DateTime.UtcNow.AddDays(7),
        };
    }

    private sealed class TestTenantContext : ITenantContext
    {
        public Guid TenantId { get; private set; }
        public Guid? UserId { get; private set; }
        public void SetTenant(Guid tenantId) => TenantId = tenantId;
        public void SetUserId(Guid userId) => UserId = userId;
    }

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
        Guid? imagingOrderId,
        DateTime receivedAt) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        ClientId = clientId,
        ImagingOrderId = imagingOrderId,
        AccessionNumber = $"STUDY-{Guid.NewGuid():N}",
        StudyInstanceUID = $"1.2.3.{Guid.NewGuid():N}",
        Modality = "DX",
        ReceivedAt = receivedAt,
        CreatedAt = receivedAt,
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
        Status = status,
        RequestedAt = DateTime.UtcNow,
        CreatedAt = DateTime.UtcNow,
    };
}
