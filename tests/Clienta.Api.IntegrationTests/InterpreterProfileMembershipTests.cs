using Amazon.S3;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.Claims;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class InterpreterProfileMembershipTests
{
    [TestMethod]
    public async Task SecondaryTenantInterpreter_CanGetAndUpdateGlobalProfile()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id, fixture.ClinicB.Id, "Interpreter");

        var profile = await controller.GetProfile(CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(profile);
        Assert.AreEqual(fixture.Interpreter.Id, ((InterpreterProfileDto)((OkObjectResult)profile).Value!).Id);

        var update = await controller.UpdateProfile(
            new UpdateInterpreterProfileRequest("Updated Interpreter", "555-0101", "LIC-2"),
            CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(update);
        var savedUser = await context.Users.IgnoreQueryFilters()
            .SingleAsync(user => user.Id == fixture.Interpreter.Id);
        Assert.AreEqual("Updated Interpreter", savedUser.FullName);
        Assert.AreEqual("555-0101", savedUser.Phone);
        Assert.AreEqual("LIC-2", savedUser.LicenseNumber);
    }

    [TestMethod]
    public async Task InterpreterProfile_IsNotFoundWithoutSelectedTenantMembership()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var membership = await context.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(item => item.UserId == fixture.Interpreter.Id && item.TenantId == fixture.ClinicB.Id);
        context.BusinessUsers.Remove(membership);
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, fixture.Interpreter.Id, fixture.ClinicB.Id, "Interpreter");
        Assert.IsInstanceOfType<NotFoundResult>(
            await controller.GetProfile(CancellationToken.None));
    }

    [TestMethod]
    public async Task InterpreterProfile_IsNotFoundForInactiveSelectedTenantMembership()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var membership = await context.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(item => item.UserId == fixture.Interpreter.Id && item.TenantId == fixture.ClinicB.Id);
        membership.IsActive = false;
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, fixture.Interpreter.Id, fixture.ClinicB.Id, "Interpreter");
        Assert.IsInstanceOfType<NotFoundResult>(
            await controller.GetProfile(CancellationToken.None));
    }

    [TestMethod]
    public async Task InterpreterProfile_IsNotFoundForNonInterpreterSelectedTenantMembership()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var membership = await context.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(item => item.UserId == fixture.Interpreter.Id && item.TenantId == fixture.ClinicB.Id);
        membership.Role = "Staff";
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, fixture.Interpreter.Id, fixture.ClinicB.Id, "Interpreter");
        Assert.IsInstanceOfType<NotFoundResult>(
            await controller.GetProfile(CancellationToken.None));
    }

    [TestMethod]
    public async Task UserWithoutSelectedTenantMembership_CannotReadOrUpdateAnotherInterpreterProfile()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var clinicAUser = new User
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.ClinicA.Id,
            Email = "clinic-a-staff@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            FullName = "Clinic A Staff",
        };
        context.Users.Add(clinicAUser);
        context.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.ClinicA.Id,
            UserId = clinicAUser.Id,
            Role = "Staff",
            RoleLabel = "Doctor",
            IsActive = true,
        });
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, clinicAUser.Id, fixture.ClinicB.Id, "Interpreter");
        Assert.IsInstanceOfType<NotFoundResult>(
            await controller.GetProfile(CancellationToken.None));
        Assert.IsInstanceOfType<NotFoundResult>(
            await controller.UpdateProfile(
                new UpdateInterpreterProfileRequest("Unauthorized Update", null, null),
                CancellationToken.None));

        var savedInterpreter = await context.Users.IgnoreQueryFilters()
            .SingleAsync(user => user.Id == fixture.Interpreter.Id);
        Assert.AreEqual("Clinic B Interpreter", savedInterpreter.FullName);
    }

    [TestMethod]
    public async Task PrimaryTenantInterpreterProfile_RemainsAvailable()
    {
        await using var fixture = await InterpreterProfileFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var membership = await context.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(item => item.UserId == fixture.Interpreter.Id && item.TenantId == fixture.ClinicA.Id);
        membership.Role = "Interpreter";
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, fixture.Interpreter.Id, fixture.ClinicA.Id, "Interpreter");
        Assert.IsInstanceOfType<OkObjectResult>(
            await controller.GetProfile(CancellationToken.None));
    }
}

internal sealed class InterpreterProfileFixture : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    private InterpreterProfileFixture()
    {
        TenantContext = new TestTenantContext();
        ClinicA = new Tenant { Id = Guid.NewGuid(), Name = "Clinic A", Subdomain = $"a-{Guid.NewGuid():N}" };
        ClinicB = new Tenant { Id = Guid.NewGuid(), Name = "Clinic B", Subdomain = $"b-{Guid.NewGuid():N}" };
        Interpreter = new User
        {
            Id = Guid.NewGuid(),
            TenantId = ClinicA.Id,
            Email = "shared-interpreter@test.local",
            PasswordHash = "hash",
            Role = "Staff",
            FullName = "Clinic B Interpreter",
            IsActive = true,
        };
    }

    public TestTenantContext TenantContext { get; }
    public Tenant ClinicA { get; }
    public Tenant ClinicB { get; }
    public User Interpreter { get; }

    public static async Task<InterpreterProfileFixture> CreateAsync()
    {
        var fixture = new InterpreterProfileFixture();
        await fixture._connection.OpenAsync();
        fixture.TenantContext.SetTenant(fixture.ClinicA.Id);
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);

        await using var context = fixture.CreateContext();
        await context.Database.EnsureCreatedAsync();
        context.Tenants.AddRange(fixture.ClinicA, fixture.ClinicB);
        context.Users.Add(fixture.Interpreter);
        await context.SaveChangesAsync();
        context.BusinessUsers.AddRange(
            new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.ClinicA.Id,
                UserId = fixture.Interpreter.Id,
                Role = "Staff",
                RoleLabel = "Doctor",
                IsActive = true,
            },
            new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = fixture.ClinicB.Id,
                UserId = fixture.Interpreter.Id,
                Role = "Interpreter",
                RoleLabel = "Interpreter",
                IsActive = true,
            });
        await context.SaveChangesAsync();
        return fixture;
    }

    public AppDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options,
        TenantContext);

    public InterpreterPortalController CreateController(
        AppDbContext context,
        Guid userId,
        Guid tenantId,
        string role)
    {
        TenantContext.SetUserId(userId);
        TenantContext.SetTenant(tenantId);
        var configuration = new ConfigurationBuilder().Build();
        var controller = new InterpreterPortalController(
            context,
            TenantContext,
            (IAmazonS3)null!,
            NullLogger<InterpreterPortalController>.Instance,
            configuration,
            new InterpretationPdfService((IAmazonS3)null!, configuration, NullLogger<InterpretationPdfService>.Instance),
            new InterpreterWorkSummaryService(context, TenantContext));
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

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}
