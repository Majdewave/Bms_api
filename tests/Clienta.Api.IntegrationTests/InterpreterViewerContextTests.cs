using System.Security.Claims;
using Clienta.Api.Authorization;
using Clienta.Api.Data;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class InterpreterViewerContextTests
{
    [TestMethod]
    public void CreatedContext_IsOpaqueAndBoundToTenantUserRequestAndInstance()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var studyId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var metadata = new InterpreterViewerInstanceMetadata(
            instanceId,
            "LocalAndS3",
            "private-bucket",
            "private/object-key");

        var created = service.Create(
            tenantId,
            userId,
            requestId,
            studyId,
            [metadata]);

        Assert.AreEqual(43, created.ViewerSessionToken.Length);
        Assert.IsFalse(created.ViewerSessionToken.Contains(tenantId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(created.ViewerSessionToken.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(created.ViewerSessionToken.Contains(requestId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(created.ViewerSessionToken.Contains(studyId.ToString(), StringComparison.OrdinalIgnoreCase));

        var valid = service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId);
        Assert.IsTrue(valid.IsHit);
        Assert.AreEqual(studyId, valid.Context!.ImagingStudyId);
        Assert.AreEqual(metadata, valid.Instance);

        Assert.IsFalse(service.TryResolve(created.ViewerSessionToken, Guid.NewGuid(), userId, requestId, instanceId).IsHit);
        Assert.IsFalse(service.TryResolve(created.ViewerSessionToken, tenantId, Guid.NewGuid(), requestId, instanceId).IsHit);
        Assert.IsFalse(service.TryResolve(created.ViewerSessionToken, tenantId, userId, Guid.NewGuid(), instanceId).IsHit);
        Assert.IsFalse(service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, Guid.NewGuid()).IsHit);
        Assert.IsFalse(service.TryResolve(new string('a', 43), tenantId, userId, requestId, instanceId).IsHit);
    }

    [TestMethod]
    public void ContextUsesAbsoluteThirtySecondExpiration()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var service = new InterpreterViewerContextService(cache, timeProvider);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var created = service.Create(
            tenantId,
            userId,
            requestId,
            Guid.NewGuid(),
            [new InterpreterViewerInstanceMetadata(instanceId, "LocalAndS3", "bucket", "key")]);

        timeProvider.Advance(TimeSpan.FromSeconds(20));
        Assert.IsTrue(service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId).IsHit);

        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.IsFalse(service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId).IsHit);
    }

    [TestMethod]
    public void ClientContext_IsOpaqueAndBoundToTenantUserStudyWithSixtySecondAbsoluteExpiry()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var now = DateTimeOffset.UtcNow;
        var timeProvider = new ManualTimeProvider(now);
        var service = new InterpreterViewerContextService(cache, timeProvider);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var studyId = Guid.NewGuid();
        var created = service.CreateClientViewerContext(tenantId, userId, studyId);

        Assert.AreEqual(now.AddSeconds(60), created.ExpiresAt);
        Assert.AreEqual(43, created.ViewerSessionToken.Length);
        Assert.IsFalse(created.ViewerSessionToken.Contains(tenantId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(created.ViewerSessionToken.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(created.ViewerSessionToken.Contains(studyId.ToString(), StringComparison.OrdinalIgnoreCase));

        var valid = service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId);
        Assert.IsTrue(valid.IsHit);
        Assert.AreEqual(studyId, valid.Context!.ImagingStudyId);
        Assert.IsTrue(valid.Context.AuthorizationValidated);
        Assert.IsFalse(service.TryResolveClientViewerContext(created.ViewerSessionToken, Guid.NewGuid(), userId).IsHit);
        Assert.IsFalse(service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, Guid.NewGuid()).IsHit);
        Assert.IsFalse(service.TryResolveClientViewerContext(new string('a', 43), tenantId, userId).IsHit);

        timeProvider.Advance(TimeSpan.FromSeconds(59));
        Assert.IsTrue(service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId).IsHit);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.IsFalse(service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId).IsHit);
        Assert.IsFalse(service.TryResolveClientViewerContext(string.Empty, tenantId, userId).IsHit);
    }

    [TestMethod]
    public async Task ClientContextIsRouteSpecificAndConcurrentLookupsReuseOneContext()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var studyId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var created = service.CreateClientViewerContext(tenantId, userId, studyId);
        var httpContext = CreateClientFileHttpContext(tenantId, userId, instanceId);

        ClientViewerAuthorizationContextHttpContext.SetLookup(
            httpContext,
            service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId));
        Assert.IsTrue(ClientViewerAuthorizationContextHttpContext.TryGetValidatedContext(httpContext, out var context));
        Assert.AreEqual(studyId, context.ImagingStudyId);

        httpContext.Request.Path = "/api/imaging/studies";
        Assert.IsFalse(ClientViewerAuthorizationContextHttpContext.TryGetValidatedContext(httpContext, out _));

        var lookups = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () => service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId))));
        Assert.IsTrue(lookups.All(lookup => lookup.IsHit));
    }

    [TestMethod]
    public async Task ClientFileContextSkipsOnlyTheValidatedAuthorizationGates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var tenantContext = new ViewerTestTenantContext();
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options,
            tenantContext);
        await db.Database.EnsureCreatedAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var created = service.CreateClientViewerContext(tenantId, userId, Guid.NewGuid());
        var validContext = CreateClientFileHttpContext(tenantId, userId, instanceId);
        ClientViewerAuthorizationContextHttpContext.SetLookup(
            validContext,
            service.TryResolveClientViewerContext(created.ViewerSessionToken, tenantId, userId));
        validContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AuthorizeAttribute()),
            "authorized endpoint"));

        var membershipFastPathContinued = false;
        await new Clienta.Api.Middleware.TenantMiddleware(_ =>
        {
            membershipFastPathContinued = true;
            return Task.CompletedTask;
        }).Invoke(validContext, tenantContext, db);
        Assert.IsTrue(membershipFastPathContinued);
        Assert.AreEqual(userId, tenantContext.UserId);

        using var requestServices = new ServiceCollection()
            .AddMemoryCache()
            .BuildServiceProvider();
        validContext.RequestServices = requestServices;
        var subscriptionFastPathContinued = false;
        await new SubscriptionMiddleware(
            _ =>
            {
                subscriptionFastPathContinued = true;
                return Task.CompletedTask;
            },
            NullLogger<SubscriptionMiddleware>.Instance)
            .Invoke(validContext, tenantContext, db);
        Assert.IsTrue(subscriptionFastPathContinued);

        var features = new CountingFeatureService { IsEnabled = false };
        var filter = new RequireMedicalImagingEntitlementFilter(
            features,
            new ViewerTestTenantContext(tenantId, userId));
        var actionContext = CreateActionExecutingContext(validContext);
        var filterContinued = false;
        await filter.OnActionExecutionAsync(actionContext, () =>
        {
            filterContinued = true;
            return Task.FromResult(new ActionExecutedContext(actionContext, [], new object()));
        });
        Assert.IsTrue(filterContinued);
        Assert.AreEqual(0, features.IsEnabledCalls);

        var permissionRequirement = new PermissionRequirement("view_clients");
        var authorizationContext = new AuthorizationHandlerContext(
            [permissionRequirement],
            validContext.User,
            resource: null);
        await new PermissionHandler(db, new HttpContextAccessor { HttpContext = validContext })
            .HandleAsync(authorizationContext);
        Assert.IsTrue(authorizationContext.HasSucceeded);

        validContext.Request.Path = "/api/imaging/studies";
        var unrelatedRequirement = new PermissionRequirement("view_clients");
        var unrelatedAuthorizationContext = new AuthorizationHandlerContext(
            [unrelatedRequirement],
            validContext.User,
            resource: null);
        await new PermissionHandler(db, new HttpContextAccessor { HttpContext = validContext })
            .HandleAsync(unrelatedAuthorizationContext);
        Assert.IsFalse(unrelatedAuthorizationContext.HasSucceeded);
    }

    [TestMethod]
    public void ValidatedContext_IsLimitedToTheBoundInterpreterFileRoute()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var created = service.Create(
            tenantId,
            userId,
            requestId,
            Guid.NewGuid(),
            [new InterpreterViewerInstanceMetadata(instanceId, "LocalAndS3", "bucket", "key")]);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path =
            $"/api/interpreter/interpretation-requests/{requestId}/instances/{instanceId}/file";
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tenant_id", tenantId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, "Interpreter"),
        ], "test"));
        InterpreterViewerContextHttpContext.SetLookup(
            httpContext,
            service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId));

        Assert.IsTrue(InterpreterViewerContextHttpContext.TryGetValidatedContext(httpContext, out _));

        httpContext.Request.Path =
            $"/api/interpreter/interpretation-requests/{Guid.NewGuid()}/instances/{instanceId}/file";
        Assert.IsFalse(InterpreterViewerContextHttpContext.TryGetValidatedContext(httpContext, out _));

        httpContext.Request.Path = "/api/interpreter/interpretation-requests";
        Assert.IsFalse(InterpreterViewerContextHttpContext.TryGetValidatedContext(httpContext, out _));
    }

    [TestMethod]
    public async Task ValidContextSkipsMembershipAndSubscriptionQueriesOnlyOnTheFileRoute()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var tenantContext = new ViewerTestTenantContext();
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options,
            tenantContext);
        await db.Database.EnsureCreatedAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var created = service.Create(
            tenantId,
            userId,
            requestId,
            Guid.NewGuid(),
            [new InterpreterViewerInstanceMetadata(instanceId, "LocalAndS3", "bucket", "key")]);
        var validContext = CreateFileHttpContext(tenantId, userId, requestId, instanceId);
        InterpreterViewerContextHttpContext.SetLookup(
            validContext,
            service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId));
        validContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AuthorizeAttribute()),
            "authorized endpoint"));

        var tenantContextMiddlewareContinued = false;
        await new Clienta.Api.Middleware.TenantMiddleware(_ =>
        {
            tenantContextMiddlewareContinued = true;
            return Task.CompletedTask;
        }).Invoke(validContext, tenantContext, db);
        Assert.IsTrue(tenantContextMiddlewareContinued);
        Assert.AreEqual(userId, tenantContext.UserId);

        var normalContext = CreateFileHttpContext(tenantId, userId, requestId, instanceId);
        normalContext.Request.Path = "/api/interpreter/interpretation-requests";
        normalContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new AuthorizeAttribute()),
            "authorized endpoint"));
        var normalRouteContinued = false;
        await new Clienta.Api.Middleware.TenantMiddleware(_ =>
        {
            normalRouteContinued = true;
            return Task.CompletedTask;
        }).Invoke(normalContext, tenantContext, db);
        Assert.IsFalse(normalRouteContinued);
        Assert.AreEqual(StatusCodes.Status401Unauthorized, normalContext.Response.StatusCode);

        using var requestServices = new ServiceCollection()
            .AddMemoryCache()
            .BuildServiceProvider();
        validContext.RequestServices = requestServices;
        var subscriptionFastPathContinued = false;
        await new SubscriptionMiddleware(
            _ =>
            {
                subscriptionFastPathContinued = true;
                return Task.CompletedTask;
            },
            NullLogger<SubscriptionMiddleware>.Instance)
            .Invoke(validContext, tenantContext, db);
        Assert.IsTrue(subscriptionFastPathContinued);

        normalContext.RequestServices = requestServices;
        var subscriptionNormalPathContinued = false;
        await new SubscriptionMiddleware(
            _ =>
            {
                subscriptionNormalPathContinued = true;
                return Task.CompletedTask;
            },
            NullLogger<SubscriptionMiddleware>.Instance)
            .Invoke(normalContext, tenantContext, db);
        Assert.IsFalse(subscriptionNormalPathContinued);
        Assert.AreEqual(StatusCodes.Status403Forbidden, normalContext.Response.StatusCode);
    }

    [TestMethod]
    public async Task ViewerFilterSkipsFeatureQueryOnlyForAValidatedFileContext()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new InterpreterViewerContextService(cache, TimeProvider.System);
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var created = service.Create(
            tenantId,
            userId,
            requestId,
            Guid.NewGuid(),
            [new InterpreterViewerInstanceMetadata(instanceId, "LocalAndS3", "bucket", "key")]);
        var httpContext = CreateFileHttpContext(tenantId, userId, requestId, instanceId);
        InterpreterViewerContextHttpContext.SetLookup(
            httpContext,
            service.TryResolve(created.ViewerSessionToken, tenantId, userId, requestId, instanceId));
        var features = new CountingFeatureService { IsEnabled = false };
        var filter = new RequireInterpreterViewerContextOrMedicalImagingFilter(
            features,
            new ViewerTestTenantContext(tenantId, userId));

        var fastPathAction = CreateActionExecutingContext(httpContext);
        var fastPathContinued = false;
        await filter.OnActionExecutionAsync(fastPathAction, () =>
        {
            fastPathContinued = true;
            return Task.FromResult(new ActionExecutedContext(
                fastPathAction,
                [],
                new object()));
        });

        Assert.IsTrue(fastPathContinued);
        Assert.AreEqual(0, features.IsEnabledCalls);

        httpContext.Request.Path = "/api/interpreter/interpretation-requests";
        var normalAction = CreateActionExecutingContext(httpContext);
        var normalPathContinued = false;
        await filter.OnActionExecutionAsync(normalAction, () =>
        {
            normalPathContinued = true;
            return Task.FromResult(new ActionExecutedContext(
                normalAction,
                [],
                new object()));
        });

        Assert.IsFalse(normalPathContinued);
        Assert.AreEqual(1, features.IsEnabledCalls);
        Assert.AreEqual(StatusCodes.Status403Forbidden, (normalAction.Result as ObjectResult)?.StatusCode);
    }

    private static DefaultHttpContext CreateFileHttpContext(
        Guid tenantId,
        Guid userId,
        Guid requestId,
        Guid instanceId)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path =
            $"/api/interpreter/interpretation-requests/{requestId}/instances/{instanceId}/file";
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tenant_id", tenantId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, "Interpreter"),
        ], "test"));
        return httpContext;
    }

    private static DefaultHttpContext CreateClientFileHttpContext(
        Guid tenantId,
        Guid userId,
        Guid instanceId)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path = $"/api/imaging/instances/{instanceId}/file";
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tenant_id", tenantId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, "Staff"),
        ], "test"));
        return httpContext;
    }

    private static ActionExecutingContext CreateActionExecutingContext(HttpContext httpContext)
    {
        var actionContext = new ActionContext(httpContext, new RouteData(), new ControllerActionDescriptor());
        return new ActionExecutingContext(
            actionContext,
            [],
            new Dictionary<string, object?>(),
            new object());
    }

    private sealed class CountingFeatureService : IFeatureService
    {
        public bool IsEnabled { get; init; }
        public int IsEnabledCalls { get; private set; }

        public Task<TenantFeatures> GetAsync() => throw new NotSupportedException();

        public Task<TenantFeatures> GetEffectiveAsync() => throw new NotSupportedException();

        public Task<bool> IsEnabledAsync(string feature)
        {
            IsEnabledCalls++;
            return Task.FromResult(IsEnabled);
        }
    }

    private sealed class ViewerTestTenantContext(Guid tenantId, Guid userId) : ITenantContext
    {
        public ViewerTestTenantContext() : this(Guid.Empty, Guid.Empty) { }

        public Guid TenantId { get; private set; } = tenantId;
        public Guid? UserId { get; private set; } = userId;

        public void SetTenant(Guid value) => TenantId = value;
        public void SetUserId(Guid value) => UserId = value;
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
