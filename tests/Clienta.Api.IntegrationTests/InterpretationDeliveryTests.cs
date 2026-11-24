using Clienta.Api.Controllers;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.Claims;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class InterpretationDeliveryTests
{
    [TestMethod]
    public async Task CompletedResultCanBeMarkedSentAndCorrectedToNotSent()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var interpretation = await context.InterpretationRequests.FindAsync(fixture.Request.Id);
        Assert.IsNotNull(interpretation);
        interpretation.Status = InterpretationRequestStatuses.Completed;
        interpretation.CompletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        fixture.TenantContext.SetUserId(fixture.Staff.Id);

        var controller = CreateController(fixture, context, "Staff");
        var initiallyUnsent = await context.InterpretationRequests.FindAsync(fixture.Request.Id);
        Assert.IsNotNull(initiallyUnsent);
        Assert.IsNull(initiallyUnsent.SentToClientAt);
        Assert.IsNull(initiallyUnsent.SentToClientByUserId);

        var marked = await controller.UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(marked);
        var sentAt = interpretation.SentToClientAt;
        Assert.IsNotNull(sentAt);
        Assert.AreEqual(fixture.Staff.Id, interpretation.SentToClientByUserId);

        fixture.TenantContext.SetUserId(fixture.Admin.Id);
        var repeated = await CreateController(fixture, context, "Admin").UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(repeated);
        Assert.AreEqual(sentAt, interpretation.SentToClientAt);
        Assert.AreEqual(fixture.Staff.Id, interpretation.SentToClientByUserId);

        var corrected = await CreateController(fixture, context, "Admin").UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(false),
            CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(corrected);
        Assert.IsNull(interpretation.SentToClientAt);
        Assert.IsNull(interpretation.SentToClientByUserId);
    }

    [TestMethod]
    public async Task DeliveryStatusCanOnlyBeChangedForCompletedTenantInterpretationsByClinicRoles()
    {
        await using var fixture = await WorkSummaryFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var interpretation = await context.InterpretationRequests.FindAsync(fixture.Request.Id);
        Assert.IsNotNull(interpretation);
        fixture.TenantContext.SetUserId(fixture.Staff.Id);

        var incomplete = await CreateController(fixture, context, "Staff").UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);
        Assert.IsInstanceOfType<ConflictObjectResult>(incomplete);

        interpretation.Status = InterpretationRequestStatuses.Completed;
        interpretation.CompletedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        var interpreter = await CreateController(fixture, context, "Interpreter").UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);
        Assert.IsInstanceOfType<ForbidResult>(interpreter);
        Assert.IsNull(interpretation.SentToClientAt);

        var foreignTenant = new Clienta.Api.Entities.Tenant
        {
            Id = Guid.NewGuid(),
            Name = "Foreign tenant",
            Subdomain = $"foreign-{Guid.NewGuid():N}",
        };
        context.Tenants.Add(foreignTenant);
        interpretation.TenantId = foreignTenant.Id;
        await context.SaveChangesAsync();

        var foreignResult = await CreateController(fixture, context, "Admin").UpdateDeliveryStatus(
            fixture.Request.Id,
            new UpdateInterpretationDeliveryStatusRequest(true),
            CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(foreignResult);
        Assert.IsNull(interpretation.SentToClientAt);
    }

    private static ImagingInterpretationsController CreateController(
        WorkSummaryFixture fixture,
        Clienta.Api.Data.AppDbContext context,
        string role)
    {
        var controller = new ImagingInterpretationsController(context, fixture.TenantContext, null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.Role, role) },
                    "test")),
            },
        };
        return controller;
    }
}
