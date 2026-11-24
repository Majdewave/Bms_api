using Clienta.Api.Entities;
using Clienta.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class TechnicianPayrollTests
{
    [TestMethod]
    public async Task ReceivedStudyCreatesOneRateSnapshotAcrossRetriesAndAdditionalInstances()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        var order = await context.ImagingOrders.SingleAsync();
        order.PerformingTechnicianId = technician.Id;
        var rate = new TechnicianRate
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            TechnicianUserId = technician.Id,
            Modality = "XRay",
            Amount = 20,
            Currency = "ILS",
        };
        context.TechnicianRates.Add(rate);
        await context.SaveChangesAsync();

        var service = new TechnicianWorkSummaryService(context, fixture.TenantContext);
        await service.AddReceivedStudyWorkItemAsync(order.Id, fixture.Study.Id, CancellationToken.None);
        Assert.AreEqual(0, await context.TechnicianWorkItems.CountAsync());

        var series = await AddReceivedInstanceAsync(context, fixture, 1);
        await service.AddReceivedStudyWorkItemAsync(order.Id, fixture.Study.Id, CancellationToken.None);
        await context.SaveChangesAsync();

        rate.Amount = 35;
        await context.SaveChangesAsync();
        await AddReceivedInstanceAsync(context, fixture, 2, series.Id);
        await service.AddReceivedStudyWorkItemAsync(order.Id, fixture.Study.Id, CancellationToken.None);
        await context.SaveChangesAsync();

        var item = await context.TechnicianWorkItems.SingleAsync();
        Assert.AreEqual(20m, item.RateAmount);
        Assert.AreEqual("ILS", item.Currency);
        Assert.AreEqual("DX", item.OriginalModality);
        Assert.AreEqual("XRay", item.PayrollModality);
        Assert.AreEqual(fixture.Study.ReceivedAt, item.PerformedAt);
        Assert.AreEqual(order.AccessionNumber, item.AccessionNumber);

        var summary = await service.GetSummaryAsync(
            technician.Id,
            new DateTimeOffset(fixture.Study.ReceivedAt.AddMinutes(-1)),
            new DateTimeOffset(fixture.Study.ReceivedAt.AddDays(1)),
            CancellationToken.None);
        Assert.IsNotNull(summary);
        Assert.AreEqual(1, summary.TotalExaminations);
        Assert.AreEqual(1, summary.ExaminationsWithRate);
        Assert.AreEqual(0, summary.ExaminationsWithoutRate);
        Assert.AreEqual(20m, summary.PayableByCurrency.Single().Amount);
    }

    [TestMethod]
    public async Task ReceivedStudyWithoutRateIsCountedAsUnratedAndNotAsZeroPay()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("US");
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        var order = await context.ImagingOrders.SingleAsync();
        order.PerformingTechnicianId = technician.Id;
        await context.SaveChangesAsync();
        await AddReceivedInstanceAsync(context, fixture, 1);

        var service = new TechnicianWorkSummaryService(context, fixture.TenantContext);
        await service.AddReceivedStudyWorkItemAsync(order.Id, fixture.Study.Id, CancellationToken.None);
        await context.SaveChangesAsync();

        var item = await context.TechnicianWorkItems.SingleAsync();
        Assert.IsNull(item.RateAmount);
        Assert.IsNull(item.Currency);
        Assert.AreEqual("US", item.PayrollModality);

        var summary = await service.GetSummaryAsync(
            technician.Id,
            new DateTimeOffset(fixture.Study.ReceivedAt.AddMinutes(-1)),
            new DateTimeOffset(fixture.Study.ReceivedAt.AddDays(1)),
            CancellationToken.None);
        Assert.IsNotNull(summary);
        Assert.AreEqual(1, summary.ExaminationsWithoutRate);
        Assert.AreEqual(0, summary.PayableByCurrency.Count);
    }

    [TestMethod]
    public async Task TechnicianRatesAreTenantScopedAndUseTenantCurrency()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        await context.SaveChangesAsync();
        var service = new TechnicianWorkSummaryService(context, fixture.TenantContext);

        var rate = await service.SetRateAsync(
            technician.Id,
            "XRay",
            20,
            CancellationToken.None);
        Assert.IsNotNull(rate);
        Assert.AreEqual("XRay", rate.Modality);
        Assert.AreEqual(20m, rate.Amount);
        Assert.AreEqual(fixture.Tenant.Currency, rate.Currency);

        var otherTenantTechnicianId = Guid.NewGuid();
        Assert.IsNull(await service.SetRateAsync(
            otherTenantTechnicianId,
            "US",
            35,
            CancellationToken.None));
        Assert.IsNull(await service.SetRateAsync(
            fixture.Interpreter.Id,
            "US",
            35,
            CancellationToken.None));
    }

    [TestMethod]
    public async Task OverviewIncludesTechnicianExaminationAndPayableMetrics()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        context.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = technician.Id,
        });
        context.TechnicianWorkItems.Add(new TechnicianWorkItem
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            ImagingOrderId = fixture.Order.Id,
            ImagingStudyId = fixture.Study.Id,
            TechnicianUserId = technician.Id,
            PerformedAt = fixture.Study.ReceivedAt,
            OriginalModality = "CR",
            PayrollModality = "XRay",
            AccessionNumber = fixture.Order.AccessionNumber,
            RateAmount = 20,
            Currency = "ILS",
        });
        context.StaffWorkSessions.Add(CreateSession(
            fixture,
            technician.Id,
            fixture.Study.ReceivedAt.AddHours(1),
            fixture.Study.ReceivedAt.AddHours(2)));
        await context.SaveChangesAsync();

        var overview = await new WorkSummaryOverviewService(
                context,
                fixture.TenantContext,
                new TechnicianWorkSummaryService(context, fixture.TenantContext))
            .GetOverviewAsync(
                new DateTimeOffset(fixture.Study.ReceivedAt.AddMinutes(-1)),
                new DateTimeOffset(fixture.Study.ReceivedAt.AddDays(1)),
                CancellationToken.None);

        var member = overview.Members.Single(item => item.UserId == technician.Id);
        Assert.AreEqual("Technician", member.Role);
        Assert.AreEqual(1, member.TotalExaminations);
        Assert.AreEqual(1, member.ExaminationsWithRate);
        Assert.AreEqual(0, member.ExaminationsWithoutRate);
        Assert.AreEqual(1, member.XRayCount);
        Assert.AreEqual(20m, member.PayableByCurrency.Single().Amount);
        Assert.AreEqual(60L, member.TotalWorkedMinutes);
        Assert.AreEqual(1, member.CompletedSessions);
        Assert.AreEqual(1, member.WorkingDays);
        Assert.IsFalse(member.IsClockedIn);
    }

    [TestMethod]
    public async Task HourlyTechnicianPayableUsesCompletedHoursAndRetainsExamCounts()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("DX");
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        var now = DateTime.UtcNow;
        var from = new DateTimeOffset(now.AddDays(-1));
        var to = new DateTimeOffset(now.AddDays(1));
        context.TechnicianPayrollConfigurations.Add(new TechnicianPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            TechnicianUserId = technician.Id,
            PaymentMethod = TechnicianPaymentMethods.Hourly,
            HourlyRate = 55m,
            Currency = "ILS",
            EffectiveAt = now.AddDays(-1),
            CreatedByUserId = fixture.Admin.Id,
        });
        context.TechnicianWorkItems.Add(CreateWorkItem(fixture, technician.Id, now.AddHours(-1), 500m));
        context.StaffWorkSessions.Add(CreateSession(fixture, technician.Id, now.AddHours(-2), now.AddMinutes(-30)));
        await context.SaveChangesAsync();

        var summary = await new TechnicianWorkSummaryService(context, fixture.TenantContext)
            .GetSummaryAsync(technician.Id, from, to, CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(TechnicianPaymentMethods.Hourly, summary.PaymentMethod);
        Assert.AreEqual(55m, summary.HourlyRate);
        Assert.AreEqual(90L, summary.CompletedWorkMinutes);
        Assert.AreEqual(1, summary.TotalExaminations);
        Assert.AreEqual(500m, summary.Items.Single().RateAmount);
        Assert.AreEqual(82.5m, summary.PayableByCurrency.Single().Amount);
    }

    [TestMethod]
    public async Task HourlyTechnicianUsesFullCrossMidnightDurationAndPrecisePayrollMinutes()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        var startUtc = new DateTimeOffset(2026, 11, 21, 23, 22, 20, TimeSpan.FromHours(2)).UtcDateTime;
        var endUtc = new DateTimeOffset(2026, 11, 22, 0, 36, 9, TimeSpan.FromHours(2)).UtcDateTime;
        context.Users.Add(technician);
        context.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = technician.Id,
        });
        context.TechnicianPayrollConfigurations.Add(new TechnicianPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            TechnicianUserId = technician.Id,
            PaymentMethod = TechnicianPaymentMethods.Hourly,
            HourlyRate = 60m,
            Currency = "ILS",
            EffectiveAt = startUtc.AddHours(-1),
            CreatedByUserId = fixture.Admin.Id,
        });
        context.StaffWorkSessions.Add(CreateSession(fixture, technician.Id, startUtc, endUtc));
        await context.SaveChangesAsync();

        var dayStart = new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.FromHours(2));
        var dayEnd = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.FromHours(2));
        var summary = await new TechnicianWorkSummaryService(context, fixture.TenantContext)
            .GetSummaryAsync(technician.Id, dayStart, dayEnd, CancellationToken.None);
        var overview = await new WorkSummaryOverviewService(
                context,
                fixture.TenantContext,
                new TechnicianWorkSummaryService(context, fixture.TenantContext))
            .GetOverviewAsync(dayStart, dayEnd, CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(74L, summary.CompletedWorkMinutes);
        Assert.AreEqual(73.82m, summary.PayableByCurrency.Single().Amount);
        var member = overview.Members.Single(item => item.UserId == technician.Id);
        Assert.AreEqual(74L, member.TotalWorkedMinutes);
        Assert.AreEqual(1, member.WorkingDays);
        Assert.AreEqual(73.82m, member.PayableByCurrency.Single().Amount);
    }

    [TestMethod]
    public async Task MissingHourlyRateIsUnconfiguredWhileSessionsAndExamsRemainVisible()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("US");
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        var now = DateTime.UtcNow;
        context.TechnicianPayrollConfigurations.Add(new TechnicianPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            TechnicianUserId = technician.Id,
            PaymentMethod = TechnicianPaymentMethods.Hourly,
            HourlyRate = null,
            Currency = "ILS",
            EffectiveAt = now.AddDays(-1),
            CreatedByUserId = fixture.Admin.Id,
        });
        context.TechnicianWorkItems.Add(CreateWorkItem(fixture, technician.Id, now.AddHours(-1), null));
        context.StaffWorkSessions.Add(CreateSession(fixture, technician.Id, now.AddHours(-3), now.AddHours(-1)));
        await context.SaveChangesAsync();

        var summary = await new TechnicianWorkSummaryService(context, fixture.TenantContext)
            .GetSummaryAsync(
                technician.Id,
                new DateTimeOffset(now.AddDays(-1)),
                new DateTimeOffset(now.AddDays(1)),
                CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(TechnicianPaymentMethods.Hourly, summary.PaymentMethod);
        Assert.IsNull(summary.HourlyRate);
        Assert.AreEqual(120L, summary.CompletedWorkMinutes);
        Assert.AreEqual(1, summary.TotalExaminations);
        Assert.AreEqual(0, summary.PayableByCurrency.Count);
    }

    [TestMethod]
    public async Task PerExamTechnicianPayableDoesNotIncludeCompletedWorkHours()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync("CR");
        await using var context = fixture.CreateContext();
        var technician = CreateTechnician(fixture);
        context.Users.Add(technician);
        var now = DateTime.UtcNow;
        context.TechnicianWorkItems.Add(CreateWorkItem(fixture, technician.Id, now.AddHours(-1), 25m));
        context.StaffWorkSessions.Add(CreateSession(fixture, technician.Id, now.AddHours(-3), now.AddHours(-1)));
        await context.SaveChangesAsync();

        var summary = await new TechnicianWorkSummaryService(context, fixture.TenantContext)
            .GetSummaryAsync(
                technician.Id,
                new DateTimeOffset(now.AddDays(-1)),
                new DateTimeOffset(now.AddDays(1)),
                CancellationToken.None);

        Assert.IsNotNull(summary);
        Assert.AreEqual(TechnicianPaymentMethods.PerExam, summary.PaymentMethod);
        Assert.AreEqual(1, summary.TotalExaminations);
        Assert.AreEqual(0L, summary.CompletedWorkMinutes);
        Assert.AreEqual(25m, summary.PayableByCurrency.Single().Amount);
    }

    [DataTestMethod]
    [DataRow("DX", "XRay")]
    [DataRow("DR", "XRay")]
    [DataRow("CR", "XRay")]
    [DataRow("US", "US")]
    [DataRow("MR", null)]
    public void PayrollModalityMappingDoesNotChangeOriginalModality(string modality, string? expected)
    {
        Assert.AreEqual(expected, TechnicianWorkSummaryService.NormalizePayrollModality(modality));
    }

    private static User CreateTechnician(WorkSummaryFixture fixture) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = fixture.Tenant.Id,
        Email = $"technician-{Guid.NewGuid():N}@test.local",
        FullName = "Test Technician",
        PasswordHash = "hash",
        Role = "Technician",
        IsActive = true,
    };

    private static TechnicianWorkItem CreateWorkItem(
        WorkSummaryFixture fixture,
        Guid technicianUserId,
        DateTime performedAt,
        decimal? rateAmount) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = fixture.Tenant.Id,
        ImagingOrderId = fixture.Order.Id,
        ImagingStudyId = fixture.Study.Id,
        TechnicianUserId = technicianUserId,
        PerformedAt = performedAt,
        OriginalModality = fixture.Study.Modality,
        PayrollModality = TechnicianWorkSummaryService.NormalizePayrollModality(fixture.Study.Modality),
        AccessionNumber = fixture.Order.AccessionNumber,
        RateAmount = rateAmount,
        Currency = rateAmount.HasValue ? "ILS" : null,
    };

    private static StaffWorkSession CreateSession(
        WorkSummaryFixture fixture,
        Guid technicianUserId,
        DateTime clockInAt,
        DateTime clockOutAt) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = fixture.Tenant.Id,
        UserId = technicianUserId,
        CreatedByUserId = fixture.Admin.Id,
        ClockOutByUserId = fixture.Admin.Id,
        ClockInAt = clockInAt,
        ClockOutAt = clockOutAt,
    };

    private static async Task<ImagingSeries> AddReceivedInstanceAsync(
        Clienta.Api.Data.AppDbContext context,
        WorkSummaryFixture fixture,
        int instanceNumber,
        Guid? seriesId = null)
    {
        var series = seriesId.HasValue
            ? await context.ImagingSeries.SingleAsync(item => item.Id == seriesId.Value)
            : new ImagingSeries
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.Tenant.Id,
                ImagingStudyId = fixture.Study.Id,
                SeriesInstanceUID = $"series-{Guid.NewGuid():N}",
                Modality = fixture.Study.Modality,
                SeriesNumber = 1,
            };
        if (!seriesId.HasValue)
        {
            context.ImagingSeries.Add(series);
            await context.SaveChangesAsync();
        }

        context.ImagingInstances.Add(new ImagingInstance
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            ImagingStudyId = fixture.Study.Id,
            ImagingSeriesId = series.Id,
            SOPInstanceUID = $"sop-{Guid.NewGuid():N}",
            SOPClassUID = "test-sop-class",
            InstanceNumber = instanceNumber,
            LocalFilePath = $"instance-{instanceNumber}.dcm",
            StorageStatus = ImagingStudyStorageStatuses.Local,
        });
        await context.SaveChangesAsync();
        return series;
    }
}
