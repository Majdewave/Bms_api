using Amazon.S3;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QuestPDF.Infrastructure;
using System.Security.Claims;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class WorkSummaryServiceTests
{
    [TestMethod]
    public void ElapsedDurationUsesFullUtcIntervalAndRoundsOnlyForDisplay()
    {
        Assert.AreEqual(
            36m,
            WorkSessionDuration.GetElapsedMinutes(
                new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 11, 21, 10, 36, 0, DateTimeKind.Utc)));
        Assert.AreEqual(
            510m,
            WorkSessionDuration.GetElapsedMinutes(
                new DateTime(2026, 11, 21, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 11, 21, 16, 30, 0, DateTimeKind.Utc)));
        var localStart = new DateTimeOffset(2026, 11, 21, 23, 22, 20, TimeSpan.FromHours(2)).UtcDateTime;
        var localEnd = new DateTimeOffset(2026, 11, 22, 0, 36, 9, TimeSpan.FromHours(2)).UtcDateTime;
        Assert.AreEqual(4429m / 60m, WorkSessionDuration.GetElapsedMinutes(localStart, localEnd));
        Assert.AreEqual(74L, WorkSessionDuration.GetRoundedElapsedMinutes(localStart, localEnd));
        Assert.AreEqual(
            1590m,
            WorkSessionDuration.GetElapsedMinutes(
                new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 11, 21, 10, 30, 0, DateTimeKind.Utc)));
    }

    private sealed class FailingInterpretationPdfService : IInterpretationPdfService
    {
        public Task<InterpretationPdfResult> GenerateAsync(
            InterpretationRequest request,
            InterpretationReport report,
            Tenant tenant,
            Client client,
            User interpreter,
            string language,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated PDF generation failure.");
    }

    [TestMethod]
    public async Task ClockInIsRestrictedToActiveStaffAndCannotCreateTwoOpenSessions()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var service = new StaffWorkSessionService(context, fixture.TenantContext);
        var first = await service.StartForUserAsync(fixture.Staff.Id, "Staff", CancellationToken.None);
        var duplicate = await service.StartForUserAsync(fixture.Staff.Id, "Staff", CancellationToken.None);

        Assert.IsTrue(first.IsEligible);
        Assert.IsNotNull(first.NewSession);
        Assert.IsNotNull(duplicate.ExistingSession);
        Assert.AreEqual(first.NewSession.Id, duplicate.ExistingSession.Id);
        Assert.AreEqual(1, await context.StaffWorkSessions.CountAsync());

        Assert.IsInstanceOfType(
            await fixture.CreateWorkSummaryController(context, authorized: true, "Admin")
                .StartStaffWork(fixture.Staff.Id, CancellationToken.None),
            typeof(ConflictObjectResult));

        var interpreterClockIn = await service.StartForUserAsync(fixture.Interpreter.Id, "Staff", CancellationToken.None);
        Assert.IsFalse(interpreterClockIn.IsEligible);
        Assert.IsNull(interpreterClockIn.NewSession);
    }

    [TestMethod]
    public async Task ClockOutClosesOnlyTheAuthenticatedStaffUsersOpenSession()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Admin.Id,
            CreatedByUserId = fixture.Admin.Id,
            ClockInAt = DateTime.UtcNow.AddHours(-1),
        });
        await context.SaveChangesAsync();
        var service = new StaffWorkSessionService(context, fixture.TenantContext);

        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var started = await service.StartForUserAsync(fixture.Staff.Id, "Staff", CancellationToken.None);
        var finished = await service.EndForUserAsync(fixture.Staff.Id, CancellationToken.None);

        Assert.IsNotNull(started.NewSession);
        Assert.IsNotNull(finished);
        Assert.IsTrue(finished.ClockOutAt.HasValue);
        Assert.AreEqual(fixture.Admin.Id, finished.CreatedByUserId);
        Assert.AreEqual(fixture.Admin.Id, finished.ClockOutByUserId);
        Assert.IsNull(await context.StaffWorkSessions.SingleOrDefaultAsync(
            item => item.UserId == fixture.Staff.Id && item.ClockOutAt == null));
        Assert.IsTrue(await context.StaffWorkSessions.AnyAsync(
            item => item.UserId == fixture.Admin.Id && item.ClockOutAt == null));
    }

    [TestMethod]
    public async Task ClockOutWithoutAnOpenSessionIsRejected()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var service = new StaffWorkSessionService(context, fixture.TenantContext);

        Assert.IsNull(await service.EndForUserAsync(fixture.Staff.Id, CancellationToken.None));
        Assert.IsInstanceOfType(
            await fixture.CreateWorkSummaryController(context, authorized: true, "Admin")
                .EndStaffWork(fixture.Staff.Id, CancellationToken.None),
            typeof(ConflictObjectResult));
    }

    [TestMethod]
    public async Task ManagersControlSeparateStaffAndTechnicianSessionsWithoutMixingRoles()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var technician = new User
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            Email = "tech-attendance@test.local",
            PasswordHash = "hash",
            Role = "Technician",
            IsActive = true,
        };
        context.Users.Add(technician);
        context.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = technician.Id,
        });
        var now = DateTime.UtcNow;
        var (businessDayStart, businessDayEnd) = BusinessTimeZoneResolver.GetBusinessDayUtcRange(now);
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Admin.Id,
            ClockOutByUserId = fixture.Admin.Id,
            ClockInAt = businessDayStart.AddHours(1),
            ClockOutAt = businessDayStart.AddHours(3),
        });
        await context.SaveChangesAsync();
        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var controller = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");

        var started = await controller.StartStaffWork(fixture.Staff.Id, CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(started);
        var openStaffSession = await context.StaffWorkSessions
            .SingleAsync(session => session.UserId == fixture.Staff.Id && session.ClockOutAt == null);
        Assert.AreEqual(fixture.Admin.Id, openStaffSession.CreatedByUserId);
        Assert.IsInstanceOfType<ConflictObjectResult>(
            await controller.StartStaffWork(fixture.Staff.Id, CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.StartStaffWork(fixture.Interpreter.Id, CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.StartStaffWork(technician.Id, CancellationToken.None));

        var from = new DateTimeOffset(businessDayStart);
        var to = new DateTimeOffset(businessDayEnd);
        var staffRoster = (OkObjectResult)await controller.GetStaffAttendance(from, to, CancellationToken.None);
        var staffMembers = (IReadOnlyList<WorkAttendanceMemberResponse>)staffRoster.Value!;
        Assert.AreEqual(1, staffMembers.Count);
        Assert.AreEqual("Staff", staffMembers[0].Role);
        Assert.AreEqual(120L, staffMembers[0].TodayCompletedMinutes);
        Assert.IsTrue(staffMembers[0].IsWorking);

        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.EndStaffWork(fixture.Staff.Id, CancellationToken.None));
        await context.Entry(openStaffSession).ReloadAsync();
        Assert.AreEqual(fixture.Admin.Id, openStaffSession.ClockOutByUserId);
        Assert.IsInstanceOfType<ConflictObjectResult>(
            await controller.EndStaffWork(fixture.Staff.Id, CancellationToken.None));

        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.StartTechnicianWork(technician.Id, CancellationToken.None));
        var techRosterResult = (OkObjectResult)await controller.GetTechnicianAttendance(from, to, CancellationToken.None);
        var techRoster = (IReadOnlyList<WorkAttendanceMemberResponse>)techRosterResult.Value!;
        Assert.AreEqual(1, techRoster.Count);
        Assert.AreEqual("Technician", techRoster[0].Role);
        Assert.IsTrue(techRoster[0].IsWorking);
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.EndTechnicianWork(technician.Id, CancellationToken.None));

        var otherTenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Another tenant",
            Subdomain = $"another-{Guid.NewGuid():N}",
        };
        var otherStaff = new User
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            Email = "other-attendance@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            IsActive = true,
        };
        context.Tenants.Add(otherTenant);
        context.Users.Add(otherStaff);
        await context.SaveChangesAsync();
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.StartStaffWork(otherStaff.Id, CancellationToken.None));
    }

    [TestMethod]
    public async Task StaffAttendanceAndTechnicianPayrollUseSeparateFeatureEntitlements()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var technician = new User
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            Email = "separate-entitlement-tech@test.local",
            PasswordHash = "hash",
            Role = "Technician",
            IsActive = true,
        };
        context.Users.Add(technician);
        context.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = technician.Id,
        });
        var features = await context.TenantFeatures.SingleAsync();
        features.AttendanceEnabled = true;
        features.MedicalImagingEnabled = false;
        await context.SaveChangesAsync();

        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var controller = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow.AddDays(1);

        var staffOverview = (WorkSummaryOverviewResponse)((OkObjectResult)await controller.GetOverview(
            from,
            to,
            CancellationToken.None)).Value!;
        Assert.AreEqual(1, staffOverview.MemberCount);
        Assert.AreEqual("Staff", staffOverview.Members.Single().Role);
        Assert.AreEqual(0, staffOverview.TotalInterpretations);
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetStaffHours(fixture.Staff.Id, from, to, CancellationToken.None));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetStaffAttendance(from, to, CancellationToken.None));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.StartStaffWork(fixture.Staff.Id, CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetInterpreterRates(CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetTechnicianRates(CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetTechnicianAttendance(from, to, CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.StartTechnicianWork(technician.Id, CancellationToken.None));

        features.AttendanceEnabled = false;
        features.MedicalImagingEnabled = true;
        await context.SaveChangesAsync();

        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetStaffHours(fixture.Staff.Id, from, to, CancellationToken.None));
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetStaffAttendance(from, to, CancellationToken.None));
        var imagingOverview = (WorkSummaryOverviewResponse)((OkObjectResult)await controller.GetOverview(
            from,
            to,
            CancellationToken.None)).Value!;
        Assert.AreEqual(2, imagingOverview.MemberCount);
        Assert.IsTrue(imagingOverview.Members.All(member => member.Role != "Staff"));
        Assert.IsTrue(imagingOverview.Members.Any(member => member.Role == "Interpreter"));
        Assert.IsTrue(imagingOverview.Members.Any(member => member.Role == "Technician"));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetInterpreterRates(CancellationToken.None));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetTechnicianRates(CancellationToken.None));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetTechnicianAttendance(from, to, CancellationToken.None));
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.StartTechnicianWork(technician.Id, CancellationToken.None));

        features.MedicalImagingEnabled = false;
        await context.SaveChangesAsync();
        Assert.IsInstanceOfType<ForbidResult>(
            await controller.GetOverview(from, to, CancellationToken.None));
    }

    [TestMethod]
    public async Task HoursSummaryUsesFullSessionDurationWhenRangeStartsAfterMidnight()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Staff.Id,
            ClockOutByUserId = fixture.Staff.Id,
            ClockInAt = new DateTime(2026, 1, 1, 23, 0, 0, DateTimeKind.Utc),
            ClockOutAt = new DateTime(2026, 1, 2, 2, 0, 0, DateTimeKind.Utc),
        });
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Staff.Id,
            ClockInAt = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc),
            ClockOutAt = null,
        });
        await context.SaveChangesAsync();

        var service = new StaffWorkSessionService(context, fixture.TenantContext);
        var summary = await service.GetHoursSummaryAsync(
            fixture.Staff.Id,
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 2, 3, 0, 0, TimeSpan.Zero),
            CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(1, summary.CompletedSessions);
        Assert.AreEqual(1, summary.WorkingDays);
        Assert.AreEqual(180L, summary.TotalWorkedMinutes);
        Assert.AreEqual(new DateOnly(2026, 1, 2), summary.Sessions.Single().SessionDate);
    }

    [TestMethod]
    public async Task AttendanceRosterUsesActiveTenantBusinessUserMembershipAndRoleLabels()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var otherTenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Other roster tenant",
            Subdomain = $"roster-{Guid.NewGuid():N}",
        };
        var doctor = CreateManagedUser(fixture, "doctor@test.local", "Staff", "Doctor", true);
        var secretary = CreateManagedUser(fixture, "secretary@test.local", "Admin", "Secretary", true);
        var inactive = CreateManagedUser(fixture, "inactive@test.local", "Staff", "Nurse", false);
        var managedAdmin = CreateManagedUser(fixture, "managed-admin@test.local", "Admin", "Owner", true);
        var unlinkedStaff = new User
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            Email = "unlinked@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            IsActive = true,
        };
        var technician = CreateManagedUser(fixture, "roster-tech@test.local", "Technician", null, true);
        var crossTenantStaff = new User
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            Email = "cross-tenant@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            IsActive = true,
        };

        context.Tenants.Add(otherTenant);
        var tenant = await context.Tenants.SingleAsync(item => item.Id == fixture.Tenant.Id);
        tenant.OwnerUserId = fixture.Admin.Id;
        context.Users.AddRange(doctor, secretary, inactive, managedAdmin, unlinkedStaff, technician, crossTenantStaff);
        context.BusinessUsers.AddRange(
            Membership(fixture.Tenant.Id, doctor.Id),
            Membership(fixture.Tenant.Id, secretary.Id),
            Membership(fixture.Tenant.Id, inactive.Id),
            Membership(fixture.Tenant.Id, managedAdmin.Id),
            Membership(fixture.Tenant.Id, technician.Id),
            Membership(otherTenant.Id, crossTenantStaff.Id));
        await context.SaveChangesAsync();
        Assert.AreEqual(
            fixture.Admin.Id,
            await context.Tenants
                .Where(item => item.Id == fixture.Tenant.Id)
                .Select(item => item.OwnerUserId)
                .SingleAsync());
        Assert.IsTrue(await context.Users.AnyAsync(user =>
            user.Id == fixture.Admin.Id && user.TenantId == fixture.Tenant.Id && user.IsActive));

        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow.AddDays(1);
        var controller = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");
        var staff = (IReadOnlyList<WorkAttendanceMemberResponse>)((OkObjectResult)await controller
            .GetStaffAttendance(from, to, CancellationToken.None)).Value!;
        var technicianRoster = (IReadOnlyList<WorkAttendanceMemberResponse>)((OkObjectResult)await controller
            .GetTechnicianAttendance(from, to, CancellationToken.None)).Value!;

        Assert.IsTrue(staff.Any(member => member.UserId == secretary.Id), "Active BusinessUser Secretary was omitted.");
        Assert.IsTrue(staff.Any(member => member.UserId == fixture.Admin.Id), "Listed tenant owner fallback was omitted.");
        CollectionAssert.AreEquivalent(
            new[] { fixture.Staff.Id, doctor.Id, secretary.Id, managedAdmin.Id, fixture.Admin.Id },
            staff.Select(member => member.UserId).ToArray());
        Assert.AreEqual("Doctor", staff.Single(member => member.UserId == doctor.Id).RoleLabel);
        Assert.AreEqual("Secretary", staff.Single(member => member.UserId == secretary.Id).RoleLabel);
        Assert.AreEqual("Staff", staff.Single(member => member.UserId == secretary.Id).Role);
        Assert.AreEqual("Owner", staff.Single(member => member.UserId == managedAdmin.Id).RoleLabel);
        Assert.AreEqual("Staff", staff.Single(member => member.UserId == managedAdmin.Id).Role);
        Assert.IsTrue(staff.Any(member => member.UserId == fixture.Admin.Id));
        Assert.IsFalse(staff.Any(member => member.UserId == inactive.Id));
        Assert.IsFalse(staff.Any(member => member.UserId == unlinkedStaff.Id));
        Assert.IsFalse(staff.Any(member => member.UserId == crossTenantStaff.Id));
        Assert.IsFalse(staff.Any(member => member.UserId == fixture.Interpreter.Id));
        Assert.AreEqual(technician.Id, technicianRoster.Single().UserId);

        var overview = (WorkSummaryOverviewResponse)((OkObjectResult)await controller
            .GetOverview(from, to, CancellationToken.None)).Value!;
        Assert.IsTrue(overview.Members.Any(member => member.UserId == doctor.Id && member.RoleLabel == "Doctor"));
        Assert.IsTrue(overview.Members.Any(member => member.UserId == secretary.Id && member.RoleLabel == "Secretary"));
        Assert.IsTrue(overview.Members.Any(member => member.UserId == managedAdmin.Id && member.Role == "Staff"));
        Assert.IsTrue(overview.Members.Any(member => member.UserId == fixture.Admin.Id && member.Role == "Staff"));
        Assert.IsTrue(overview.Members.Any(member => member.UserId == fixture.Interpreter.Id && member.Role == "Interpreter"));
        Assert.IsTrue(overview.Members.Any(member => member.UserId == technician.Id && member.Role == "Technician"));
        Assert.IsFalse(overview.Members.Any(member => member.UserId == unlinkedStaff.Id));
        Assert.IsFalse(overview.Members.Any(member => member.UserId == inactive.Id));
        Assert.IsFalse(overview.Members.Any(member => member.UserId == crossTenantStaff.Id));

        Assert.IsInstanceOfType(
            await controller.GetStaffHours(fixture.Admin.Id, from, to, CancellationToken.None),
            typeof(OkObjectResult));
        Assert.IsInstanceOfType(
            await controller.GetStaffHours(managedAdmin.Id, from, to, CancellationToken.None),
            typeof(OkObjectResult));
        Assert.IsInstanceOfType(
            await controller.SetStaffPayrollSettings(
                managedAdmin.Id,
                new SetStaffPayrollConfigurationRequest { HourlyRate = 42m },
                CancellationToken.None),
            typeof(OkObjectResult));
    }

    [TestMethod]
    public async Task CrossMidnightSessionKeepsElapsedDurationAndPayrollSeparateFromBusinessWorkDays()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var startUtc = new DateTimeOffset(2026, 11, 21, 23, 22, 20, TimeSpan.FromHours(2)).UtcDateTime;
        var endUtc = new DateTimeOffset(2026, 11, 22, 0, 36, 9, TimeSpan.FromHours(2)).UtcDateTime;
        context.StaffPayrollConfigurations.Add(new StaffPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            StaffUserId = fixture.Staff.Id,
            HourlyRate = 60m,
            Currency = fixture.Tenant.Currency,
            EffectiveAt = startUtc.AddHours(-1),
            CreatedByUserId = fixture.Admin.Id,
        });
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Admin.Id,
            ClockOutByUserId = fixture.Admin.Id,
            ClockInAt = startUtc,
            ClockOutAt = endUtc,
        });
        await context.SaveChangesAsync();

        var dayStart = new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.FromHours(2));
        var dayEnd = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.FromHours(2));
        var service = new StaffWorkSessionService(context, fixture.TenantContext);
        var daySummary = await service.GetHoursSummaryAsync(
            fixture.Staff.Id,
            dayStart,
            dayEnd,
            CancellationToken.None);
        var fullSummary = await service.GetHoursSummaryAsync(
            fixture.Staff.Id,
            new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.FromHours(2)),
            dayEnd,
            CancellationToken.None);

        Assert.IsNotNull(daySummary);
        Assert.AreEqual(74L, daySummary.Sessions.Single().WorkedMinutesInRange);
        Assert.AreEqual(74L, daySummary.TotalWorkedMinutes);
        Assert.AreEqual(1, daySummary.WorkingDays);
        Assert.AreEqual(new DateOnly(2026, 11, 21), daySummary.Sessions.Single().SessionDate);
        Assert.AreEqual(startUtc, daySummary.Sessions.Single().ClockInAt.UtcDateTime);
        Assert.AreEqual(endUtc, daySummary.Sessions.Single().ClockOutAt.UtcDateTime);
        Assert.AreEqual(
            new DateTimeOffset(2026, 11, 21, 23, 22, 20, TimeSpan.FromHours(2)),
            TimeZoneInfo.ConvertTime(daySummary.Sessions.Single().ClockInAt, BusinessTimeZoneResolver.Resolve()));
        Assert.AreEqual(
            new DateTimeOffset(2026, 11, 22, 0, 36, 9, TimeSpan.FromHours(2)),
            TimeZoneInfo.ConvertTime(daySummary.Sessions.Single().ClockOutAt, BusinessTimeZoneResolver.Resolve()));
        Assert.AreEqual(73.82m, daySummary.PayableByCurrency!.Single().Amount);
        Assert.IsNotNull(fullSummary);
        Assert.AreEqual(74L, fullSummary.TotalWorkedMinutes);
        Assert.AreEqual(2, fullSummary.WorkingDays);

        var technicianWork = new TechnicianWorkSummaryService(context, fixture.TenantContext);
        var overview = await new WorkSummaryOverviewService(context, fixture.TenantContext, technicianWork)
            .GetOverviewAsync(dayStart, dayEnd, CancellationToken.None);
        var staffMember = overview.Members.Single(member => member.UserId == fixture.Staff.Id);
        Assert.AreEqual(74L, staffMember.TotalWorkedMinutes);
        Assert.AreEqual(1, staffMember.WorkingDays);
        Assert.AreEqual(74L, overview.TotalWorkedMinutes);
    }

    [TestMethod]
    public async Task WorkDaysUseBusinessLocalDatesWhenACompletedSessionCrossesMidnight()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Admin.Id,
            ClockOutByUserId = fixture.Admin.Id,
            ClockInAt = new DateTime(2026, 1, 1, 21, 30, 0, DateTimeKind.Utc),
            ClockOutAt = new DateTime(2026, 1, 1, 22, 30, 0, DateTimeKind.Utc),
        });
        await context.SaveChangesAsync();

        var summary = await new StaffWorkSessionService(context, fixture.TenantContext)
            .GetHoursSummaryAsync(
                fixture.Staff.Id,
                new DateTimeOffset(2026, 1, 1, 21, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 1, 23, 0, 0, TimeSpan.Zero),
                CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(2, summary.WorkingDays);
        Assert.AreEqual(new DateOnly(2026, 1, 1), summary.Sessions.Single().SessionDate);
    }

    [TestMethod]
    public async Task StaffHourlyPayUsesEffectiveRatesAndClosedSessionsOnly()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var start = DateTime.UtcNow.Date.AddDays(-3).AddHours(8);
        context.StaffPayrollConfigurations.AddRange(
            new StaffPayrollConfiguration
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                StaffUserId = fixture.Staff.Id,
                HourlyRate = 30m,
                Currency = fixture.Tenant.Currency,
                EffectiveAt = start.AddHours(-1),
                CreatedByUserId = fixture.Admin.Id,
            },
            new StaffPayrollConfiguration
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                StaffUserId = fixture.Staff.Id,
                HourlyRate = 60m,
                Currency = fixture.Tenant.Currency,
                EffectiveAt = start.AddHours(1),
                CreatedByUserId = fixture.Admin.Id,
            });
        context.StaffWorkSessions.AddRange(
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Admin.Id,
                ClockOutByUserId = fixture.Admin.Id,
                ClockInAt = start,
                ClockOutAt = start.AddHours(3),
            },
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Admin.Id,
                ClockInAt = start.AddHours(4),
            });
        await context.SaveChangesAsync();

        var summary = await new StaffWorkSessionService(context, fixture.TenantContext)
            .GetHoursSummaryAsync(
                fixture.Staff.Id,
                new DateTimeOffset(start.AddHours(-1)),
                new DateTimeOffset(start.AddHours(5)),
                CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(1, summary.CompletedSessions);
        Assert.AreEqual(180L, summary.TotalWorkedMinutes);
        Assert.AreEqual(150m, summary.PayableByCurrency!.Single().Amount);
        Assert.AreEqual(60m, summary.HourlyRate);
        Assert.AreEqual(fixture.Tenant.Currency, summary.HourlyRateCurrency);
    }

    [TestMethod]
    public async Task ManagerCanSetOptionalStaffPayrollRateInTenantCurrency()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");

        var setResult = await controller.SetStaffPayrollSettings(
            fixture.Staff.Id,
            new SetStaffPayrollConfigurationRequest { HourlyRate = 42.5m },
            CancellationToken.None);
        var setResponse = (StaffPayrollConfigurationResponse)((OkObjectResult)setResult).Value!;
        Assert.AreEqual(42.5m, setResponse.HourlyRate);
        Assert.AreEqual(fixture.Tenant.Currency, setResponse.Currency);
        Assert.IsNotNull(setResponse.EffectiveAt);

        var getResult = await controller.GetStaffPayrollSettings(fixture.Staff.Id, CancellationToken.None);
        var getResponse = (StaffPayrollConfigurationResponse)((OkObjectResult)getResult).Value!;
        Assert.AreEqual(42.5m, getResponse.HourlyRate);

        var interpreterResult = await controller.SetStaffPayrollSettings(
            fixture.Interpreter.Id,
            new SetStaffPayrollConfigurationRequest { HourlyRate = 50m },
            CancellationToken.None);
        Assert.IsInstanceOfType(interpreterResult, typeof(NotFoundResult));
    }

    [TestMethod]
    public async Task DatabaseUniqueIndexRejectsTwoOpenSessionsForSameTenantUser()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var now = DateTime.UtcNow;
        context.StaffWorkSessions.AddRange(
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Staff.Id,
                ClockInAt = now.AddMinutes(-2),
            },
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Staff.Id,
                ClockInAt = now.AddMinutes(-1),
            });

        await Assert.ThrowsExceptionAsync<DbUpdateException>(
            () => context.SaveChangesAsync());
    }

    [TestMethod]
    public async Task AttendanceQueriesAreTenantScoped()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var otherTenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Other Tenant",
            Subdomain = $"other-{Guid.NewGuid():N}",
        };
        var otherStaff = new User
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            Email = "other-staff@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            IsActive = true,
        };
        context.Tenants.Add(otherTenant);
        context.Users.Add(otherStaff);
        context.StaffWorkSessions.Add(new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            UserId = otherStaff.Id,
            CreatedByUserId = otherStaff.Id,
            ClockInAt = DateTime.UtcNow.AddHours(-1),
        });
        await context.SaveChangesAsync();

        var service = new StaffWorkSessionService(context, fixture.TenantContext);
        fixture.TenantContext.SetUserId(fixture.Staff.Id);
        Assert.IsNull(await service.GetOpenSessionAsync(CancellationToken.None));
        Assert.IsNull(await service.GetHoursSummaryAsync(
            otherStaff.Id,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1),
            CancellationToken.None));
        Assert.AreEqual(0, await context.StaffWorkSessions.CountAsync());
    }

    [TestMethod]
    public async Task ManagerCorrectionRequiresAuthorizationAndValidReasonAndRange()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var session = new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = fixture.Staff.Id,
            CreatedByUserId = fixture.Staff.Id,
            ClockInAt = DateTime.UtcNow.AddHours(-3),
        };
        context.StaffWorkSessions.Add(session);
        await context.SaveChangesAsync();

        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var unauthorized = fixture.CreateWorkSummaryController(context, authorized: false, "Staff");
        var validRequest = new CorrectStaffWorkSessionRequest
        {
            ClockInAt = DateTimeOffset.UtcNow.AddHours(-2),
            ClockOutAt = DateTimeOffset.UtcNow.AddHours(-1),
            Reason = "Approved correction",
        };
        Assert.IsInstanceOfType(
            await unauthorized.CorrectSession(fixture.Staff.Id, session.Id, validRequest, CancellationToken.None),
            typeof(ForbidResult));

        var authorized = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");
        Assert.IsInstanceOfType(
            await authorized.CorrectSession(
                fixture.Staff.Id,
                session.Id,
                validRequest with { Reason = "   " },
                CancellationToken.None),
            typeof(BadRequestObjectResult));
        Assert.IsInstanceOfType(
            await authorized.CorrectSession(
                fixture.Staff.Id,
                session.Id,
                validRequest with
                {
                    ClockInAt = DateTimeOffset.UtcNow.AddHours(-1),
                    ClockOutAt = DateTimeOffset.UtcNow.AddHours(-2),
                },
                CancellationToken.None),
            typeof(BadRequestObjectResult));
        Assert.IsInstanceOfType(
            await authorized.CorrectSession(
                fixture.Staff.Id,
                session.Id,
                validRequest with { ClockInAt = default },
                CancellationToken.None),
            typeof(BadRequestObjectResult));

        var corrected = await authorized.CorrectSession(
            fixture.Staff.Id,
            session.Id,
            validRequest,
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(corrected);
        var updated = await context.StaffWorkSessions.SingleAsync(item => item.Id == session.Id);
        Assert.AreEqual("Approved correction", updated.CorrectionReason);
        Assert.AreEqual(fixture.Admin.Id, updated.LastCorrectedByUserId);
    }

    [TestMethod]
    public void PayrollModalityNormalizationIsLimitedToPayrollMapping()
    {
        Assert.AreEqual("XRay", InterpreterWorkSummaryService.NormalizePayrollModality("DX"));
        Assert.AreEqual("XRay", InterpreterWorkSummaryService.NormalizePayrollModality("DR"));
        Assert.AreEqual("XRay", InterpreterWorkSummaryService.NormalizePayrollModality("CR"));
        Assert.AreEqual("US", InterpreterWorkSummaryService.NormalizePayrollModality("US"));
        Assert.IsNull(InterpreterWorkSummaryService.NormalizePayrollModality("MR"));
    }

    [TestMethod]
    public async Task RatesAreTenantScopedInterpreterOnlyAndSeparateByModality()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var currentTenant = await context.Tenants.SingleAsync();
        currentTenant.Currency = "USD";
        await context.SaveChangesAsync();
        var otherTenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Other Tenant",
            Subdomain = $"other-{Guid.NewGuid():N}",
        };
        var otherInterpreter = new User
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            Email = "other-interpreter@test.local",
            PasswordHash = "hash",
            Role = "Interpreter",
        };
        context.Tenants.Add(otherTenant);
        context.Users.Add(otherInterpreter);
        await context.SaveChangesAsync();

        var service = new InterpreterWorkSummaryService(context, fixture.TenantContext);
        Assert.IsNull(await service.SetRateAsync(otherInterpreter.Id, "XRay", 10m, CancellationToken.None));
        Assert.IsNull(await service.SetRateAsync(fixture.Staff.Id, "US", 10m, CancellationToken.None));

        var xray = await service.SetRateAsync(fixture.Interpreter.Id, "XRay", 20m, CancellationToken.None);
        var ultrasound = await service.SetRateAsync(fixture.Interpreter.Id, "US", 30m, CancellationToken.None);
        Assert.IsNotNull(xray);
        Assert.IsNotNull(ultrasound);
        Assert.AreNotEqual(xray.Id, ultrasound.Id);
        Assert.AreEqual("USD", xray.Currency);
        Assert.AreEqual(2, (await service.GetRatesAsync(CancellationToken.None)).Count);

        fixture.TenantContext.SetTenant(otherTenant.Id);
        fixture.TenantContext.SetUserId(otherInterpreter.Id);
        Assert.AreEqual(0, (await service.GetRatesAsync(CancellationToken.None)).Count);
    }

    [TestMethod]
    public async Task CompletionSnapshotsMappedRateAndSurvivesRequestDeletion()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        context.InterpreterRates.Add(new InterpreterRate
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpreterUserId = fixture.Interpreter.Id,
            Modality = "XRay",
            Amount = 25m,
            Currency = "ILS",
            IsActive = true,
        });
        await context.SaveChangesAsync();

        var request = await context.InterpretationRequests
            .Include(item => item.ImagingStudy)
            .Include(item => item.ImagingOrder)
            .SingleAsync(item => item.Id == fixture.Request.Id);
        request.Status = InterpretationRequestStatuses.Completed;
        request.CompletedAt = new DateTime(2026, 1, 15, 11, 0, 0, DateTimeKind.Utc);
        var service = new InterpreterWorkSummaryService(context, fixture.TenantContext);
        var completedAt = request.CompletedAt.Value;
        await service.AddCompletedWorkItemAsync(request, completedAt, CancellationToken.None);
        await context.SaveChangesAsync();

        context.InterpretationRequests.Remove(request);
        await context.SaveChangesAsync();

        var summary = await service.GetSummaryAsync(
            fixture.Interpreter.Id,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(1, summary.TotalInterpretations);
        Assert.AreEqual(1, summary.InterpretationsWithRate);
        Assert.AreEqual("XRay", summary.Items.Single().PayrollModality);
        Assert.AreEqual(25m, summary.Items.Single().RateAmount);
        Assert.AreEqual("ILS", summary.PayableByCurrency.Single().Currency);
        Assert.AreEqual(25m, summary.PayableByCurrency.Single().Amount);
        Assert.AreEqual("DX", (await context.ImagingStudies.AsNoTracking().SingleAsync()).Modality);
    }

    [TestMethod]
    public async Task UnconfiguredRateCreatesNullPayableAndRateChangesDoNotRewriteSnapshot()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("US");
        await using var context = fixture.CreateContext();
        var request = await context.InterpretationRequests
            .Include(item => item.ImagingStudy)
            .Include(item => item.ImagingOrder)
            .SingleAsync(item => item.Id == fixture.Request.Id);
        request.Status = InterpretationRequestStatuses.Completed;
        request.CompletedAt = DateTime.UtcNow;
        var service = new InterpreterWorkSummaryService(context, fixture.TenantContext);

        await service.AddCompletedWorkItemAsync(request, request.CompletedAt.Value, CancellationToken.None);
        await service.AddCompletedWorkItemAsync(request, request.CompletedAt.Value, CancellationToken.None);
        await context.SaveChangesAsync();

        var snapshot = await context.InterpreterWorkItems.SingleAsync();
        Assert.AreEqual("US", snapshot.PayrollModality);
        Assert.IsNull(snapshot.RateAmount);
        Assert.AreEqual("ILS", snapshot.Currency);

        await service.SetRateAsync(fixture.Interpreter.Id, "US", 99m, CancellationToken.None);
        var unchanged = await context.InterpreterWorkItems.AsNoTracking().SingleAsync();
        Assert.IsNull(unchanged.RateAmount);
        Assert.AreEqual(1, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task InProgressRequestCannotBeRecordedAsCompletedWork()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var request = await context.InterpretationRequests
            .Include(item => item.ImagingStudy)
            .Include(item => item.ImagingOrder)
            .SingleAsync(item => item.Id == fixture.Request.Id);
        var service = new InterpreterWorkSummaryService(context, fixture.TenantContext);

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            service.AddCompletedWorkItemAsync(request, DateTime.UtcNow, CancellationToken.None));
        Assert.AreEqual(0, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task SuccessfulInterpretationCompletionSnapshotsOnceAndRetryDoesNotDuplicate()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        var report = new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = "Imaging findings",
        };
        Assert.AreEqual(InterpretationContentFormat.PlainText, report.ContentFormat);
        context.InterpretationReports.Add(report);
        context.InterpreterRates.Add(new InterpreterRate
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpreterUserId = fixture.Interpreter.Id,
            Modality = "XRay",
            Amount = 42m,
            Currency = "ILS",
            IsActive = true,
        });
        await context.SaveChangesAsync();

        QuestPDF.Settings.License = LicenseType.Community;
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var controller = fixture.CreateInterpreterController(context);
        var completed = await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(completed);
        var pdfDocument = await context.InterpretationReportDocuments.SingleAsync();
        Assert.AreEqual("application/pdf", pdfDocument.ContentType);
        Assert.IsTrue(pdfDocument.Content.Length > 0);
        var snapshot = await context.InterpreterWorkItems.SingleAsync();
        var request = await context.InterpretationRequests.SingleAsync();
        Assert.AreEqual(request.Id, snapshot.InterpretationRequestId);
        Assert.AreEqual(fixture.Interpreter.Id, snapshot.InterpreterUserId);
        Assert.AreEqual(request.CompletedAt, snapshot.CompletedAt);
        Assert.AreEqual("DX", snapshot.OriginalModality);
        Assert.AreEqual("XRay", snapshot.PayrollModality);
        Assert.AreEqual("WS-001", snapshot.AccessionNumber);
        Assert.AreEqual(42m, snapshot.RateAmount);
        Assert.AreEqual("ILS", snapshot.Currency);

        await new InterpreterWorkSummaryService(context, fixture.TenantContext)
            .SetRateAsync(fixture.Interpreter.Id, "XRay", 99m, CancellationToken.None);
        Assert.AreEqual(
            42m,
            (await context.InterpreterWorkItems.AsNoTracking().SingleAsync()).RateAmount);

        Assert.IsInstanceOfType(
            await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None),
            typeof(OkObjectResult));
        Assert.AreEqual(1, await context.InterpreterWorkItems.CountAsync());
        Assert.AreEqual(1, await context.InterpretationReportDocuments.CountAsync());
    }

    [TestMethod]
    public async Task HtmlInterpretationCompletionGeneratesPdfAndSnapshotsOnce()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        var longReport = string.Concat(Enumerable.Range(0, 100)
            .Select(index => $"<p dir=\"rtl\">פסקה {index}: English finding with <strong>emphasis</strong>.</p>"));
        var report = new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = $"""
                <h2 dir="rtl">ממצאים / Findings</h2>
                <p dir="rtl" style="text-align: right;">דוח משולב בעברית ובאנגלית.</p>
                <ul><li>Finding one</li><li>Finding two<ul><li>Nested detail</li></ul></li></ul>
                <table dir="rtl">
                  <tbody>
                    <tr><th rowspan="2">מדד</th><th colspan="2">ערך</th></tr>
                    <tr><td dir="ltr">HR 72</td><td>O2 98%</td></tr>
                  </tbody>
                </table>
                {longReport}
                <img src="https://invalid.example/image.png"><script>alert(1)</script>
                """,
            ContentFormat = InterpretationContentFormat.Html,
        };
        context.InterpretationReports.Add(report);
        await context.SaveChangesAsync();

        QuestPDF.Settings.License = LicenseType.Community;
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var controller = fixture.CreateInterpreterController(context);
        var completed = await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(completed);
        Assert.AreEqual(InterpretationRequestStatuses.Completed, (await context.InterpretationRequests.SingleAsync()).Status);
        Assert.AreEqual(InterpretationContentFormat.Html, report.ContentFormat);
        StringAssert.Contains(report.Content, "<table dir=\"rtl\">");
        Assert.IsFalse(report.Content.Contains("<script", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(report.Content.Contains("<img", StringComparison.OrdinalIgnoreCase));
        var pdfDocument = await context.InterpretationReportDocuments.SingleAsync();
        Assert.AreEqual("application/pdf", pdfDocument.ContentType);
        Assert.IsTrue(pdfDocument.Content.Length > 2_000);
        Assert.IsFalse(string.IsNullOrWhiteSpace(pdfDocument.Sha256));
        Assert.AreEqual(1, await context.InterpreterWorkItems.CountAsync());

        var pdfResponse = (FileContentResult)await controller.GetReportPdf(
            fixture.Request.Id,
            false,
            CancellationToken.None);
        CollectionAssert.AreEqual(pdfDocument.Content, pdfResponse.FileContents);

        var samplePath = Environment.GetEnvironmentVariable("CLIENTA_INTERPRETATION_HTML_PDF_SAMPLE_PATH");
        if (!string.IsNullOrWhiteSpace(samplePath))
            await File.WriteAllBytesAsync(samplePath, pdfDocument.Content);

        Assert.IsInstanceOfType(
            await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None),
            typeof(OkObjectResult));
        Assert.AreEqual(1, await context.InterpretationReportDocuments.CountAsync());
        Assert.AreEqual(1, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task PdfGenerationFailureDoesNotCompleteInterpretationOrCreateDocument()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        context.InterpretationReports.Add(new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = "<p>Findings</p>",
            ContentFormat = InterpretationContentFormat.Html,
        });
        await context.SaveChangesAsync();
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var request = await context.InterpretationRequests.SingleAsync(item => item.Id == fixture.Request.Id);
        var controller = fixture.CreateInterpreterController(
            context,
            new FailingInterpretationPdfService());

        var result = await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<ObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status500InternalServerError, ((ObjectResult)result).StatusCode);
        await context.Entry(request).ReloadAsync();
        Assert.AreEqual(InterpretationRequestStatuses.InProgress, request.Status);
        Assert.IsNull(request.CompletedAt);
        Assert.AreEqual(0, await context.InterpretationReportDocuments.CountAsync());
        Assert.AreEqual(0, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task CompletedHtmlInterpretationWithoutPdfIsRepairedWithoutDuplicatingWork()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        context.InterpretationReports.Add(new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = "<p>Existing completed findings</p>",
            ContentFormat = InterpretationContentFormat.Html,
        });

        var request = await context.InterpretationRequests
            .Include(item => item.ImagingOrder)
            .Include(item => item.ImagingStudy)
            .SingleAsync(item => item.Id == fixture.Request.Id);
        request.Status = InterpretationRequestStatuses.Completed;
        request.CompletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await new InterpreterWorkSummaryService(context, fixture.TenantContext)
            .AddCompletedWorkItemAsync(request, request.CompletedAt.Value, CancellationToken.None);
        await context.SaveChangesAsync();

        QuestPDF.Settings.License = LicenseType.Community;
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var controller = fixture.CreateInterpreterController(context);
        Assert.IsInstanceOfType(
            await controller.SaveReport(
                fixture.Request.Id,
                new SaveInterpreterReportRequest(
                    "<p>updated findings</p>",
                    InterpretationContentFormat.Html),
                CancellationToken.None),
            typeof(ConflictObjectResult));
        var result = await controller.CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        Assert.AreEqual(1, await context.InterpretationReportDocuments.CountAsync());
        Assert.AreEqual(1, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task HtmlInterpretationWithoutTextCannotBeCompleted()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        context.InterpretationReports.Add(new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = "<p></p><table><tbody><tr><td><br></td></tr></tbody></table>",
            ContentFormat = InterpretationContentFormat.Html,
        });
        await context.SaveChangesAsync();

        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var result = await fixture.CreateInterpreterController(context)
            .CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        Assert.AreEqual(InterpretationRequestStatuses.InProgress, (await context.InterpretationRequests.SingleAsync()).Status);
        Assert.AreEqual(0, await context.InterpreterWorkItems.CountAsync());
    }

    [TestMethod]
    public async Task CompletionWithoutReportDoesNotCreateWorkItem()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var result = await fixture.CreateInterpreterController(context)
            .CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        Assert.AreEqual(0, await context.InterpreterWorkItems.CountAsync());
        Assert.AreEqual(0, await context.InterpretationReportDocuments.CountAsync());
        Assert.AreEqual(
            InterpretationRequestStatuses.InProgress,
            (await context.InterpretationRequests.SingleAsync()).Status);
    }

    [TestMethod]
    public async Task SuccessfulCompletionWithoutConfiguredRateCreatesUnratedWorkItem()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("US");
        await using var context = fixture.CreateContext();
        context.InterpretationReports.Add(new InterpretationReport
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            InterpretationRequestId = fixture.Request.Id,
            Content = "Ultrasound findings",
        });
        await context.SaveChangesAsync();

        QuestPDF.Settings.License = LicenseType.Community;
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);
        var completed = await fixture.CreateInterpreterController(context)
            .CompleteInterpretation(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(completed);
        var item = await context.InterpreterWorkItems.SingleAsync();
        Assert.AreEqual("US", item.PayrollModality);
        Assert.IsNull(item.RateAmount);
        Assert.AreEqual("ILS", item.Currency);
    }

    [TestMethod]
    public async Task InterpreterSummaryUsesCompletedAtAndSnapshottedPayableAmounts()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var from = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
        context.InterpreterWorkItems.AddRange(
            CreateWorkItem(fixture, "DX", "XRay", from.AddDays(1), 12m),
            CreateWorkItem(fixture, "CR", "XRay", from.AddDays(2), null),
            CreateWorkItem(fixture, "US", "US", from.AddDays(3), 18m),
            CreateWorkItem(fixture, "US", "US", to, 500m));
        await context.SaveChangesAsync();

        var summary = await new InterpreterWorkSummaryService(context, fixture.TenantContext)
            .GetSummaryAsync(
                fixture.Interpreter.Id,
                new DateTimeOffset(from),
                new DateTimeOffset(to),
                CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(3, summary.TotalInterpretations);
        Assert.AreEqual(2, summary.InterpretationsWithRate);
        Assert.AreEqual(1, summary.InterpretationsWithoutRate);
        Assert.AreEqual(2, summary.CountsByPayrollModality.Single(item => item.PayrollModality == "XRay").Count);
        Assert.AreEqual(1, summary.CountsByPayrollModality.Single(item => item.PayrollModality == "US").Count);
        Assert.AreEqual(30m, summary.PayableByCurrency.Single(item => item.Currency == "ILS").Amount);
    }

    [TestMethod]
    public async Task OverviewAggregatesSelectedTenantAndExcludesOpenSessionsFromHours()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(1);
        context.StaffWorkSessions.AddRange(
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Staff.Id,
                ClockInAt = from.AddHours(9),
                ClockOutAt = from.AddHours(11),
            },
            new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
                CreatedByUserId = fixture.Staff.Id,
                ClockInAt = from.AddHours(12),
            });
        context.InterpreterWorkItems.AddRange(
            CreateWorkItem(fixture, "DX", "XRay", from.AddHours(13), 12m),
            CreateWorkItem(fixture, "US", "US", from.AddHours(14), null),
            CreateWorkItem(fixture, "US", "US", to, 500m));

        var otherTenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Other Tenant",
            Subdomain = $"other-{Guid.NewGuid():N}",
        };
        var otherInterpreter = new User
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            Email = "other-interpreter@test.local",
            PasswordHash = "hash",
            Role = "Interpreter",
        };
        context.Tenants.Add(otherTenant);
        context.Users.Add(otherInterpreter);
        context.InterpreterWorkItems.Add(new InterpreterWorkItem
        {
            Id = Guid.NewGuid(),
            TenantId = otherTenant.Id,
            InterpretationRequestId = Guid.NewGuid(),
            ImagingOrderId = Guid.NewGuid(),
            ImagingStudyId = Guid.NewGuid(),
            InterpreterUserId = otherInterpreter.Id,
            CompletedAt = from.AddHours(15),
            OriginalModality = "DX",
            PayrollModality = "XRay",
            AccessionNumber = "OTHER-TENANT",
            RateAmount = 999m,
            Currency = "USD",
        });
        await context.SaveChangesAsync();

        var overview = await new WorkSummaryOverviewService(
                context,
                fixture.TenantContext,
                new TechnicianWorkSummaryService(context, fixture.TenantContext))
            .GetOverviewAsync(
                new DateTimeOffset(from),
                new DateTimeOffset(to),
                CancellationToken.None);

        Assert.AreEqual(2, overview.MemberCount);
        Assert.AreEqual(1, overview.CompletedSessions);
        Assert.AreEqual(1, overview.WorkingDays);
        Assert.AreEqual(120L, overview.TotalWorkedMinutes);
        Assert.AreEqual(2, overview.TotalInterpretations);
        Assert.AreEqual(1, overview.InterpretationsWithRate);
        Assert.AreEqual(1, overview.InterpretationsWithoutRate);
        Assert.AreEqual(12m, overview.PayableByCurrency.Single().Amount);

        var staff = overview.Members.Single(member => member.Role == "Staff");
        Assert.IsTrue(staff.IsClockedIn);
        Assert.AreEqual(1, staff.CompletedSessions);
        Assert.AreEqual(120L, staff.TotalWorkedMinutes);

        var interpreter = overview.Members.Single(member => member.Role == "Interpreter");
        Assert.AreEqual(2, interpreter.TotalInterpretations);
        Assert.AreEqual(1, interpreter.XRayCount);
        Assert.AreEqual(1, interpreter.USCount);
        Assert.AreEqual(1, interpreter.InterpretationsWithoutRate);
    }

    [TestMethod]
    public async Task OverviewEndpointRequiresManagerAuthorizationAndValidRange()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow;

        var unauthorized = fixture.CreateWorkSummaryController(context, authorized: false, "Admin");
        Assert.IsInstanceOfType(
            await unauthorized.GetOverview(from, to, CancellationToken.None),
            typeof(ForbidResult));

        var authorized = fixture.CreateWorkSummaryController(context, authorized: true, "Admin");
        Assert.IsInstanceOfType(
            await authorized.GetOverview(from, from, CancellationToken.None),
            typeof(BadRequestObjectResult));
        Assert.IsInstanceOfType(
            await authorized.GetOverview(from, to, CancellationToken.None),
            typeof(OkObjectResult));
    }

    [TestMethod]
    public async Task UnsupportedModalityStillCreatesUnratedWorkItem()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("MR");
        await using var context = fixture.CreateContext();
        var request = await context.InterpretationRequests
            .Include(item => item.ImagingStudy)
            .Include(item => item.ImagingOrder)
            .SingleAsync(item => item.Id == fixture.Request.Id);
        request.Status = InterpretationRequestStatuses.Completed;
        request.CompletedAt = DateTime.UtcNow;
        var service = new InterpreterWorkSummaryService(context, fixture.TenantContext);

        await service.AddCompletedWorkItemAsync(request, request.CompletedAt.Value, CancellationToken.None);
        await context.SaveChangesAsync();

        var item = await context.InterpreterWorkItems.SingleAsync();
        Assert.AreEqual("MR", item.OriginalModality);
        Assert.IsNull(item.PayrollModality);
        Assert.IsNull(item.RateAmount);
    }

    private static InterpreterWorkItem CreateWorkItem(
        WorkSummaryFixture fixture,
        string originalModality,
        string? payrollModality,
        DateTime completedAt,
        decimal? rateAmount) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = fixture.Tenant.Id,
        InterpretationRequestId = Guid.NewGuid(),
        ImagingOrderId = Guid.NewGuid(),
        ImagingStudyId = Guid.NewGuid(),
        InterpreterUserId = fixture.Interpreter.Id,
        CompletedAt = completedAt,
        OriginalModality = originalModality,
        PayrollModality = payrollModality,
        AccessionNumber = $"WS-{Guid.NewGuid():N}",
        RateAmount = rateAmount,
        Currency = "ILS",
    };

    private static User CreateManagedUser(
        WorkSummaryFixture fixture,
        string email,
        string role,
        string? roleLabel,
        bool isActive) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = fixture.Tenant.Id,
        Email = email,
        PasswordHash = "hash",
        Role = role,
        RoleLabel = roleLabel,
        IsActive = isActive,
    };

    private static BusinessUser Membership(Guid tenantId, Guid userId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        UserId = userId,
    };
}

internal sealed class WorkSummaryFixture : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private WorkSummaryFixture(SqliteConnection connection) => _connection = connection;

    public required Tenant Tenant { get; init; }
    public required User Staff { get; init; }
    public required User Admin { get; init; }
    public required User Interpreter { get; init; }
    public required Client Client { get; init; }
    public required ImagingStudy Study { get; init; }
    public required ImagingOrder Order { get; init; }
    public required InterpretationRequest Request { get; init; }
    public required TestWorkTenantContext TenantContext { get; init; }

    public static async Task<WorkSummaryFixture> CreateAsync(string modality = "US")
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var fixture = new WorkSummaryFixture(connection)
        {
            TenantContext = new TestWorkTenantContext(),
            Tenant = new Tenant
            {
                Id = Guid.NewGuid(),
                Name = "Work Summary Tenant",
                Subdomain = $"work-{Guid.NewGuid():N}",
                Plan = Clienta.Api.Models.PlanType.Enterprise,
                SubscriptionStatus = Clienta.Api.Models.SubscriptionStatus.Active,
            },
            Staff = new User
            {
                Id = Guid.NewGuid(),
                Email = "staff@test.local",
                PasswordHash = "hash",
                Role = "Staff",
                IsActive = true,
            },
            Admin = new User
            {
                Id = Guid.NewGuid(),
                Email = "admin@test.local",
                PasswordHash = "hash",
                Role = "Admin",
                IsActive = true,
            },
            Interpreter = new User
            {
                Id = Guid.NewGuid(),
                Email = "interpreter@test.local",
                PasswordHash = "hash",
                Role = "Interpreter",
                IsActive = true,
            },
            Client = new Client { Id = Guid.NewGuid(), FullName = "Work Summary Client" },
            Study = new ImagingStudy
            {
                Id = Guid.NewGuid(),
                AccessionNumber = "WS-001",
                StudyInstanceUID = $"study-{Guid.NewGuid():N}",
                Modality = modality,
                LocalStoragePath = string.Empty,
                StorageStatus = ImagingStudyStorageStatuses.Local,
            },
            Order = new ImagingOrder
            {
                Id = Guid.NewGuid(),
                AccessionNumber = "WS-001",
                Modality = modality,
                ScheduledStartTime = DateTime.UtcNow,
            },
            Request = new InterpretationRequest
            {
                Id = Guid.NewGuid(),
                Status = InterpretationRequestStatuses.InProgress,
            },
        };

        fixture.Staff.TenantId = fixture.Tenant.Id;
        fixture.Admin.TenantId = fixture.Tenant.Id;
        fixture.Interpreter.TenantId = fixture.Tenant.Id;
        fixture.Client.TenantId = fixture.Tenant.Id;
        fixture.Study.TenantId = fixture.Tenant.Id;
        fixture.Study.ClientId = fixture.Client.Id;
        fixture.Study.ImagingOrderId = fixture.Order.Id;
        fixture.Order.TenantId = fixture.Tenant.Id;
        fixture.Order.ClientId = fixture.Client.Id;
        fixture.Request.TenantId = fixture.Tenant.Id;
        fixture.Request.ImagingOrderId = fixture.Order.Id;
        fixture.Request.ImagingStudyId = fixture.Study.Id;
        fixture.Request.AssignedInterpreterId = fixture.Interpreter.Id;
        fixture.Request.RequestedByUserId = fixture.Staff.Id;
        fixture.TenantContext.SetTenant(fixture.Tenant.Id);
        fixture.TenantContext.SetUserId(fixture.Staff.Id);

        await using var context = fixture.CreateContext();
        await context.Database.EnsureCreatedAsync();
        context.Tenants.Add(fixture.Tenant);
        context.Users.AddRange(fixture.Staff, fixture.Admin, fixture.Interpreter);
        context.BusinessUsers.AddRange(
            new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Staff.Id,
            },
            new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                UserId = fixture.Interpreter.Id,
                Role = "Interpreter",
            });
        context.TenantFeatures.Add(new TenantFeatures
        {
            TenantId = fixture.Tenant.Id,
            MedicalImagingEnabled = true,
            AttendanceEnabled = true,
        });
        context.Clients.Add(fixture.Client);
        await context.SaveChangesAsync();
        context.ImagingStudies.Add(fixture.Study);
        context.ImagingOrders.Add(fixture.Order);
        await context.SaveChangesAsync();
        context.InterpretationRequests.Add(fixture.Request);
        await context.SaveChangesAsync();
        return fixture;
    }

    public AppDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options,
        TenantContext);

    public InterpreterPortalController CreateInterpreterController(
        AppDbContext context,
        IInterpretationPdfService? pdfService = null)
    {
        var configuration = new ConfigurationBuilder().Build();
        var controller = new InterpreterPortalController(
            context,
            TenantContext,
            (IAmazonS3)null!,
            NullLogger<InterpreterPortalController>.Instance,
            configuration,
            pdfService ?? new InterpretationPdfService(
                (IAmazonS3)null!,
                configuration,
                NullLogger<InterpretationPdfService>.Instance),
            new InterpreterWorkSummaryService(context, TenantContext));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.Role, "Interpreter"),
                }, "test")),
            },
        };
        return controller;
    }

    public WorkSummaryController CreateWorkSummaryController(
        AppDbContext context,
        bool authorized,
        string role)
    {
        var technicianWork = new TechnicianWorkSummaryService(context, TenantContext);
        var featureService = new FeatureService(
            context,
            TenantContext,
            new MedicalImagingEntitlementService(context),
            new AttendanceEntitlementService(context));
        var controller = new WorkSummaryController(
            context,
            TenantContext,
            new TestAuthorizationService(authorized),
            new StaffWorkSessionService(context, TenantContext),
            new InterpreterWorkSummaryService(context, TenantContext),
            technicianWork,
            new WorkSummaryOverviewService(context, TenantContext, technicianWork),
            featureService);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.Role, role),
                }, "test")),
            },
        };
        return controller;
    }

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}

internal sealed class TestWorkTenantContext : ITenantContext
{
    public Guid TenantId { get; private set; }
    public Guid? UserId { get; private set; }
    public void SetTenant(Guid tenantId) => TenantId = tenantId;
    public void SetUserId(Guid userId) => UserId = userId;
}

internal sealed class TestAuthorizationService(bool authorized) : IAuthorizationService
{
    public Task<AuthorizationResult> AuthorizeAsync(
        ClaimsPrincipal user,
        object? resource,
        IEnumerable<IAuthorizationRequirement> requirements) =>
        Task.FromResult(authorized ? AuthorizationResult.Success() : AuthorizationResult.Failed());

    public Task<AuthorizationResult> AuthorizeAsync(
        ClaimsPrincipal user,
        object? resource,
        string policyName) =>
        Task.FromResult(authorized ? AuthorizationResult.Success() : AuthorizationResult.Failed());
}
