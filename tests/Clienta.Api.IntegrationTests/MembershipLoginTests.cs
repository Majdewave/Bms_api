using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ControllerLoginRequest = Clienta.Api.Controllers.LoginRequest;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public class MembershipLoginTests
{
    [TestMethod]
    public async Task SingleMembershipLogin_IssuesTenantRoleAndMembershipPermissionsDirectly()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = await app.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Email == fixture.OwnerEmail);
        var membership = await app.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.UserId == user.Id);
        var permission = new Permission { Id = Guid.NewGuid(), Key = "clinic-a:read", Name = "Clinic A read" };
        app.Permissions.Add(permission);
        app.BusinessUserPermissions.Add(new BusinessUserPermission
        {
            Id = Guid.NewGuid(),
            BusinessUserId = membership.Id,
            PermissionId = permission.Id
        });
        await app.SaveChangesAsync();

        var controller = CreateController(fixture, app, master);
        var result = await controller.Login(new ControllerLoginRequest(fixture.OwnerEmail, fixture.TenantPassword));

        Assert.IsInstanceOfType(result, typeof(OkObjectResult));
        var response = (OkObjectResult)result;
        using var responseJson = JsonDocument.Parse(JsonSerializer.Serialize(response.Value));
        Assert.IsFalse(responseJson.RootElement.TryGetProperty("selectionRequired", out _));
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(responseJson.RootElement.GetProperty("token").GetString());

        Assert.AreEqual(fixture.Tenant.Id.ToString(), jwt.Claims.Single(claim => claim.Type == "tenant_id").Value);
        Assert.AreEqual("Owner", jwt.Claims.Single(claim => claim.Type == ClaimTypes.Role).Value);
        CollectionAssert.AreEqual(
            new[] { "clinic-a:read" },
            jwt.Claims.Where(claim => claim.Type == "permission").Select(claim => claim.Value).ToArray());
    }

    [TestMethod]
    public async Task MultipleMembershipLogin_RequiresSelection_AndUsesSelectedRoleAndPermissions()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = await app.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Email == fixture.OwnerEmail);
        var secondMembership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TrialTenant.Id,
            UserId = user.Id,
            Role = "Interpreter",
            RoleLabel = "Interpreter"
        };
        var clinicAPermission = new Permission { Id = Guid.NewGuid(), Key = "clinic-a:read", Name = "Clinic A read" };
        var clinicBPermission = new Permission { Id = Guid.NewGuid(), Key = "clinic-b:interpret", Name = "Clinic B interpret" };
        var clinicAMembership = await app.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(membership => membership.UserId == user.Id && membership.TenantId == fixture.Tenant.Id);

        app.BusinessUsers.Add(secondMembership);
        app.Permissions.AddRange(clinicAPermission, clinicBPermission);
        app.BusinessUserPermissions.AddRange(
            new BusinessUserPermission
            {
                Id = Guid.NewGuid(),
                BusinessUserId = clinicAMembership.Id,
                PermissionId = clinicAPermission.Id
            },
            new BusinessUserPermission
            {
                Id = Guid.NewGuid(),
                BusinessUserId = secondMembership.Id,
                PermissionId = clinicBPermission.Id
            });
        await app.SaveChangesAsync();

        var controller = CreateController(fixture, app, master);
        var login = await controller.Login(new ControllerLoginRequest(fixture.OwnerEmail, fixture.TenantPassword));
        Assert.IsInstanceOfType(login, typeof(OkObjectResult));
        var challenge = (OkObjectResult)login;
        using var challengeJson = JsonDocument.Parse(JsonSerializer.Serialize(challenge.Value));
        var challengeRoot = challengeJson.RootElement;

        Assert.IsTrue(challengeRoot.GetProperty("selectionRequired").GetBoolean());
        Assert.IsFalse(challengeRoot.TryGetProperty("token", out _));
        var selectionToken = challengeRoot.GetProperty("selectionToken").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(selectionToken));
        var membershipId = challengeRoot.GetProperty("memberships").EnumerateArray()
            .Single(option => option.GetProperty("id").GetGuid() == secondMembership.Id)
            .GetProperty("id").GetGuid();

        var result = await controller.SelectMembership(new MembershipSelectionLoginRequest(selectionToken!, membershipId));
        Assert.IsInstanceOfType(result, typeof(OkObjectResult));
        var completed = (OkObjectResult)result;
        using var resultJson = JsonDocument.Parse(JsonSerializer.Serialize(completed.Value));
        var token = resultJson.RootElement.GetProperty("token").GetString();
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);

        Assert.AreEqual(fixture.TrialTenant.Id.ToString(), jwt.Claims.Single(claim => claim.Type == "tenant_id").Value);
        Assert.AreEqual("Interpreter", jwt.Claims.Single(claim => claim.Type == ClaimTypes.Role).Value);
        CollectionAssert.AreEqual(
            new[] { "clinic-b:interpret" },
            jwt.Claims.Where(claim => claim.Type == "permission").Select(claim => claim.Value).ToArray());
    }

    [TestMethod]
    public async Task Login_DeniesIdentityWithoutActiveMemberships()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = await app.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Email == fixture.OwnerEmail);
        var membership = await app.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.UserId == user.Id);
        membership.IsActive = false;
        await app.SaveChangesAsync();

        var controller = CreateController(fixture, app, master);
        var result = await controller.Login(new ControllerLoginRequest(fixture.OwnerEmail, fixture.TenantPassword));

        Assert.IsInstanceOfType(result, typeof(ObjectResult));
        var forbidden = (ObjectResult)result;
        Assert.AreEqual(StatusCodes.Status403Forbidden, forbidden.StatusCode);
    }

    [TestMethod]
    public async Task RemovingOneMembership_PreservesPasswordAndLoginUsesRemainingMembership()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "shared.staff@test.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(fixture.TenantPassword),
            TenantId = fixture.Tenant.Id,
            Role = "Staff",
            RoleLabel = "Doctor",
            FullName = "Shared Staff"
        };
        var clinicAMembership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = user.Id,
            Role = "Staff",
            RoleLabel = "Doctor"
        };
        var clinicBMembership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TrialTenant.Id,
            UserId = user.Id,
            Role = "Interpreter",
            RoleLabel = "Interpreter"
        };
        app.Users.Add(user);
        app.BusinessUsers.AddRange(clinicAMembership, clinicBMembership);
        await app.SaveChangesAsync();

        var initialLogin = await CreateController(fixture, app, master)
            .Login(new ControllerLoginRequest(user.Email, fixture.TenantPassword));
        Assert.IsInstanceOfType<OkObjectResult>(initialLogin);
        using (var initialJson = JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)initialLogin).Value)))
            Assert.IsTrue(initialJson.RootElement.GetProperty("selectionRequired").GetBoolean());

        var deleteResult = await CreateStaffDeleteController(app, fixture.TrialTenant.Id)
            .Delete(user.Id);
        Assert.IsInstanceOfType<NoContentResult>(deleteResult);

        var login = await CreateController(fixture, app, master)
            .Login(new ControllerLoginRequest(user.Email, fixture.TenantPassword));
        Assert.IsInstanceOfType<OkObjectResult>(login);
        using var loginJson = JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)login).Value));
        Assert.IsFalse(loginJson.RootElement.TryGetProperty("selectionRequired", out _));
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(loginJson.RootElement.GetProperty("token").GetString());
        Assert.AreEqual(fixture.Tenant.Id.ToString(), jwt.Claims.Single(claim => claim.Type == "tenant_id").Value);
        Assert.AreEqual("Staff", jwt.Claims.Single(claim => claim.Type == ClaimTypes.Role).Value);

        var persistedUser = await app.Users.IgnoreQueryFilters().SingleAsync(candidate => candidate.Id == user.Id);
        Assert.AreEqual(user.PasswordHash, persistedUser.PasswordHash);
        Assert.IsTrue(await app.BusinessUsers.IgnoreQueryFilters()
            .AnyAsync(membership => membership.Id == clinicAMembership.Id));
        Assert.IsFalse(await app.BusinessUsers.IgnoreQueryFilters()
            .AnyAsync(membership => membership.Id == clinicBMembership.Id));
    }

    [TestMethod]
    public async Task RemovingLastSingleTenantMembership_PreservesIdentityAndLoginReportsNoActiveMemberships()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "single.clinic.staff@test.local",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(fixture.TenantPassword),
            TenantId = fixture.Tenant.Id,
            Role = "Staff",
            RoleLabel = "Reception",
            FullName = "Single Clinic Staff"
        };
        var membership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            UserId = user.Id,
            Role = "Staff",
            RoleLabel = "Reception"
        };
        app.Users.Add(user);
        app.BusinessUsers.Add(membership);
        await app.SaveChangesAsync();

        var deleteResult = await CreateStaffDeleteController(app, fixture.Tenant.Id).Delete(user.Id);

        Assert.IsInstanceOfType<NoContentResult>(deleteResult);
        Assert.IsTrue(await app.Users.IgnoreQueryFilters().AnyAsync(candidate => candidate.Id == user.Id));
        Assert.IsFalse(await app.BusinessUsers.IgnoreQueryFilters().AnyAsync(item => item.Id == membership.Id));

        var login = await CreateController(fixture, app, master)
            .Login(new ControllerLoginRequest(user.Email, fixture.TenantPassword));
        Assert.IsInstanceOfType<ObjectResult>(login);
        var forbidden = (ObjectResult)login;
        Assert.AreEqual(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        using var errorJson = JsonDocument.Parse(JsonSerializer.Serialize(forbidden.Value));
        Assert.AreEqual("NO_ACTIVE_MEMBERSHIPS", errorJson.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task MembershipSelection_DeniesMembershipOwnedByAnotherIdentity()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = await app.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Email == fixture.OwnerEmail);
        var otherUserMembership = await app.BusinessUsers.IgnoreQueryFilters()
            .SingleAsync(membership => membership.TenantId == fixture.TrialTenant.Id);
        app.BusinessUsers.Add(new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TrialTenant.Id,
            UserId = user.Id,
            Role = "Staff"
        });
        await app.SaveChangesAsync();

        var controller = CreateController(fixture, app, master);
        var login = await controller.Login(new ControllerLoginRequest(fixture.OwnerEmail, fixture.TenantPassword));
        Assert.IsInstanceOfType(login, typeof(OkObjectResult));
        var challenge = (OkObjectResult)login;
        using var challengeJson = JsonDocument.Parse(JsonSerializer.Serialize(challenge.Value));
        var selectionToken = challengeJson.RootElement.GetProperty("selectionToken").GetString();

        var result = await controller.SelectMembership(
            new MembershipSelectionLoginRequest(selectionToken!, otherUserMembership.Id));

        Assert.IsInstanceOfType<ForbidResult>(result);
    }

    [TestMethod]
    public async Task MembershipSelection_DeniesMembershipMadeInactiveAfterChallenge()
    {
        await using var fixture = await PlatformLifecycleTestFixture.CreateAsync();
        await using var app = fixture.CreateAppContext();
        await using var master = fixture.CreateMasterContext();
        var user = await app.Users.IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Email == fixture.OwnerEmail);
        var secondMembership = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.TrialTenant.Id,
            UserId = user.Id,
            Role = "Technician"
        };
        app.BusinessUsers.Add(secondMembership);
        await app.SaveChangesAsync();

        var controller = CreateController(fixture, app, master);
        var login = await controller.Login(new ControllerLoginRequest(fixture.OwnerEmail, fixture.TenantPassword));
        Assert.IsInstanceOfType(login, typeof(OkObjectResult));
        var challenge = (OkObjectResult)login;
        using var challengeJson = JsonDocument.Parse(JsonSerializer.Serialize(challenge.Value));
        var selectionToken = challengeJson.RootElement.GetProperty("selectionToken").GetString();

        secondMembership.IsActive = false;
        await app.SaveChangesAsync();
        var result = await controller.SelectMembership(
            new MembershipSelectionLoginRequest(selectionToken!, secondMembership.Id));

        Assert.IsInstanceOfType(result, typeof(ObjectResult));
        var forbidden = (ObjectResult)result;
        Assert.AreEqual(StatusCodes.Status403Forbidden, forbidden.StatusCode);
    }

    private static AuthController CreateController(
        PlatformLifecycleTestFixture fixture,
        AppDbContext app,
        Clienta.Api.Data.MasterDbContext master)
    {
        var controller = fixture.CreateAuthController(
            app,
            fixture.CreateTenantApprovalService(app, master),
            new Clienta.Api.Services.TenantAccessValidator(master));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
        return controller;
    }

    private static StaffController CreateStaffDeleteController(AppDbContext app, Guid tenantId)
    {
        var tenantContext = new TestTenantContext();
        tenantContext.SetTenant(tenantId);
        var controller = new StaffController(
            app,
            tenantContext,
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
        return controller;
    }
}
