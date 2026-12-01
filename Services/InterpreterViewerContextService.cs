using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Clienta.Api.Services;

public sealed record InterpreterViewerInstanceMetadata(
    Guid InstanceId,
    string? StorageStatus,
    string? S3Bucket,
    string? S3Key);

public sealed record InterpreterViewerAuthorizationContext(
    Guid TenantId,
    Guid UserId,
    Guid InterpretationRequestId,
    Guid ImagingStudyId,
    DateTimeOffset ExpiresAt,
    IReadOnlyDictionary<Guid, InterpreterViewerInstanceMetadata> Instances);

public sealed record InterpreterViewerContextCreated(
    string ViewerSessionToken,
    DateTimeOffset ExpiresAt);

public sealed record InterpreterViewerContextLookup(
    bool IsHit,
    long LookupMs,
    InterpreterViewerAuthorizationContext? Context,
    InterpreterViewerInstanceMetadata? Instance);

public sealed record ClientViewerAuthorizationContext(
    Guid TenantId,
    Guid UserId,
    Guid ImagingStudyId,
    DateTimeOffset ExpiresAt,
    bool AuthorizationValidated);

public sealed record ClientViewerContextCreated(
    string ViewerSessionToken,
    DateTimeOffset ExpiresAt);

public sealed record ClientViewerContextLookup(
    bool IsHit,
    long LookupMs,
    ClientViewerAuthorizationContext? Context);

public interface IInterpreterViewerContextService
{
    InterpreterViewerContextCreated Create(
        Guid tenantId,
        Guid userId,
        Guid interpretationRequestId,
        Guid imagingStudyId,
        IEnumerable<InterpreterViewerInstanceMetadata> instances);

    InterpreterViewerContextLookup TryResolve(
        string token,
        Guid tenantId,
        Guid userId,
        Guid interpretationRequestId,
        Guid instanceId);

    ClientViewerContextCreated CreateClientViewerContext(
        Guid tenantId,
        Guid userId,
        Guid imagingStudyId);

    ClientViewerContextLookup TryResolveClientViewerContext(
        string token,
        Guid tenantId,
        Guid userId);
}

public sealed class InterpreterViewerContextService : IInterpreterViewerContextService
{
    public static readonly TimeSpan ContextLifetime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ClientContextLifetime = TimeSpan.FromSeconds(60);
    private const string CacheKeyPrefix = "interpreter-viewer-context:";
    private const string ClientCacheKeyPrefix = "client-viewer-context:";
    private readonly IMemoryCache _cache;
    private readonly TimeProvider _timeProvider;

    public InterpreterViewerContextService(IMemoryCache cache, TimeProvider timeProvider)
    {
        _cache = cache;
        _timeProvider = timeProvider;
    }

    public InterpreterViewerContextCreated Create(
        Guid tenantId,
        Guid userId,
        Guid interpretationRequestId,
        Guid imagingStudyId,
        IEnumerable<InterpreterViewerInstanceMetadata> instances)
    {
        var token = CreateOpaqueToken();
        var expiresAt = _timeProvider.GetUtcNow().Add(ContextLifetime);
        var instanceMap = new ReadOnlyDictionary<Guid, InterpreterViewerInstanceMetadata>(
            instances.ToDictionary(instance => instance.InstanceId));
        var context = new InterpreterViewerAuthorizationContext(
            tenantId,
            userId,
            interpretationRequestId,
            imagingStudyId,
            expiresAt,
            instanceMap);

        _cache.Set(
            GetCacheKey(token),
            context,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpiration = expiresAt
            });

        return new InterpreterViewerContextCreated(token, expiresAt);
    }

    public ClientViewerContextCreated CreateClientViewerContext(
        Guid tenantId,
        Guid userId,
        Guid imagingStudyId)
    {
        var token = CreateOpaqueToken();
        var expiresAt = _timeProvider.GetUtcNow().Add(ClientContextLifetime);
        var context = new ClientViewerAuthorizationContext(
            tenantId,
            userId,
            imagingStudyId,
            expiresAt,
            AuthorizationValidated: true);

        _cache.Set(
            GetClientCacheKey(token),
            context,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpiration = expiresAt
            });

        return new ClientViewerContextCreated(token, expiresAt);
    }

    public InterpreterViewerContextLookup TryResolve(
        string token,
        Guid tenantId,
        Guid userId,
        Guid interpretationRequestId,
        Guid instanceId)
    {
        var stopwatch = Stopwatch.StartNew();
        InterpreterViewerAuthorizationContext? context = null;
        InterpreterViewerInstanceMetadata? instance = null;

        if (IsOpaqueToken(token) &&
            _cache.TryGetValue(GetCacheKey(token), out InterpreterViewerAuthorizationContext? cachedContext) &&
            cachedContext != null &&
            cachedContext.ExpiresAt > _timeProvider.GetUtcNow() &&
            cachedContext.TenantId == tenantId &&
            cachedContext.UserId == userId &&
            cachedContext.InterpretationRequestId == interpretationRequestId &&
            cachedContext.Instances.TryGetValue(instanceId, out var cachedInstance))
        {
            context = cachedContext;
            instance = cachedInstance;
        }

        return new InterpreterViewerContextLookup(
            context != null,
            stopwatch.ElapsedMilliseconds,
            context,
            instance);
    }

    public ClientViewerContextLookup TryResolveClientViewerContext(
        string token,
        Guid tenantId,
        Guid userId)
    {
        var stopwatch = Stopwatch.StartNew();
        ClientViewerAuthorizationContext? context = null;

        if (IsOpaqueToken(token) &&
            _cache.TryGetValue(GetClientCacheKey(token), out ClientViewerAuthorizationContext? cachedContext) &&
            cachedContext != null &&
            cachedContext.AuthorizationValidated &&
            cachedContext.ExpiresAt > _timeProvider.GetUtcNow() &&
            cachedContext.TenantId == tenantId &&
            cachedContext.UserId == userId)
        {
            context = cachedContext;
        }

        return new ClientViewerContextLookup(
            context != null,
            stopwatch.ElapsedMilliseconds,
            context);
    }

    private static string CreateOpaqueToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool IsOpaqueToken(string? token)
    {
        if (token is null || token.Length != 43)
            return false;

        foreach (var character in token)
        {
            if (!(character is >= 'A' and <= 'Z') &&
                !(character is >= 'a' and <= 'z') &&
                !(character is >= '0' and <= '9') &&
                character is not '-' and not '_')
            {
                return false;
            }
        }

        return true;
    }

    private static string GetCacheKey(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return CacheKeyPrefix + Convert.ToHexString(hash);
    }

    private static string GetClientCacheKey(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return ClientCacheKeyPrefix + Convert.ToHexString(hash);
    }
}

public static class ClientViewerAuthorizationContextHttpContext
{
    private static readonly object LookupItemKey = new();

    public static void SetLookup(HttpContext httpContext, ClientViewerContextLookup lookup)
    {
        httpContext.Items[LookupItemKey] = lookup;
    }

    public static ClientViewerContextLookup? GetLookup(HttpContext httpContext)
    {
        return httpContext.Items.TryGetValue(LookupItemKey, out var value)
            ? value as ClientViewerContextLookup
            : null;
    }

    public static bool TryGetValidatedContext(
        HttpContext httpContext,
        out ClientViewerAuthorizationContext context)
    {
        context = null!;
        if (!TryGetFileRouteInstanceId(httpContext, out _))
            return false;

        var lookup = GetLookup(httpContext);
        if (lookup is not { IsHit: true, Context: not null } ||
            !lookup.Context.AuthorizationValidated ||
            lookup.Context.ExpiresAt <= DateTimeOffset.UtcNow ||
            !Guid.TryParse(httpContext.User.FindFirst("tenant_id")?.Value, out var tenantId) ||
            lookup.Context.TenantId != tenantId ||
            !Guid.TryParse(httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId) ||
            lookup.Context.UserId != userId ||
            lookup.Context.ImagingStudyId == Guid.Empty)
        {
            return false;
        }

        context = lookup.Context;
        return true;
    }

    public static bool TryGetFileRouteInstanceId(
        HttpContext httpContext,
        out Guid instanceId)
    {
        instanceId = Guid.Empty;

        if (!HttpMethods.IsGet(httpContext.Request.Method))
            return false;

        var segments = httpContext.Request.Path.Value?
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is { Length: 5 } &&
            string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[1], "imaging", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[2], "instances", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(segments[3], out instanceId) &&
            string.Equals(segments[4], "file", StringComparison.OrdinalIgnoreCase);
    }
}

public static class InterpreterViewerContextHttpContext
{
    public const string SessionHeaderName = "X-Clienta-Viewer-Session";
    private static readonly object LookupItemKey = new();

    public static void SetLookup(HttpContext httpContext, InterpreterViewerContextLookup lookup)
    {
        httpContext.Items[LookupItemKey] = lookup;
    }

    public static InterpreterViewerContextLookup? GetLookup(HttpContext httpContext)
    {
        return httpContext.Items.TryGetValue(LookupItemKey, out var value)
            ? value as InterpreterViewerContextLookup
            : null;
    }

    public static bool TryGetValidatedContext(
        HttpContext httpContext,
        out InterpreterViewerAuthorizationContext context)
    {
        context = null!;
        if (!TryGetFileRouteIds(httpContext, out var requestId, out var instanceId))
            return false;

        var lookup = GetLookup(httpContext);
        if (lookup is not { IsHit: true, Context: not null } ||
            lookup.Context.InterpretationRequestId != requestId ||
            lookup.Context.ExpiresAt <= DateTimeOffset.UtcNow ||
            !Guid.TryParse(httpContext.User.FindFirst("tenant_id")?.Value, out var tenantId) ||
            lookup.Context.TenantId != tenantId ||
            !Guid.TryParse(httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId) ||
            lookup.Context.UserId != userId ||
            !string.Equals(
                httpContext.User.FindFirst(ClaimTypes.Role)?.Value,
                "Interpreter",
                StringComparison.OrdinalIgnoreCase) ||
            !lookup.Context.Instances.ContainsKey(instanceId))
        {
            return false;
        }

        context = lookup.Context;
        return true;
    }

    public static bool TryGetFileRouteIds(
        HttpContext httpContext,
        out Guid requestId,
        out Guid instanceId)
    {
        requestId = Guid.Empty;
        instanceId = Guid.Empty;

        if (!HttpMethods.IsGet(httpContext.Request.Method))
            return false;

        var segments = httpContext.Request.Path.Value?
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is { Length: 7 } &&
            string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[1], "interpreter", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[2], "interpretation-requests", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(segments[3], out requestId) &&
            string.Equals(segments[4], "instances", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(segments[5], out instanceId) &&
            string.Equals(segments[6], "file", StringComparison.OrdinalIgnoreCase);
    }
}
