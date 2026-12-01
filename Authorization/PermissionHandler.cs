using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Clienta.Api.Data;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Http;

namespace Clienta.Api.Authorization; 

public class PermissionHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly AppDbContext _context;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public PermissionHandler(
        AppDbContext context,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _context = context;
        _httpContextAccessor = httpContextAccessor;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (string.Equals(requirement.Permission, "view_clients", StringComparison.Ordinal) &&
            _httpContextAccessor?.HttpContext is { } httpContext &&
            ClientViewerAuthorizationContextHttpContext.TryGetValidatedContext(httpContext, out _))
        {
            context.Succeed(requirement);
            return;
        }

        var userId =
            context.User.FindFirst("sub")?.Value ??
            context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        if (string.IsNullOrEmpty(userId))
            return;

        if (!Guid.TryParse(userId, out var userGuid))
            return;

        var tenantId = context.User.FindFirst("tenant_id")?.Value;
        if (!Guid.TryParse(tenantId, out var tenantGuid))
            return;

        var membershipId = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(membership =>
                membership.UserId == userGuid &&
                membership.TenantId == tenantGuid &&
                membership.IsActive)
            .Select(membership => (Guid?)membership.Id)
            .FirstOrDefaultAsync();

        if (!membershipId.HasValue)
            return;

        // Admin role bypasses permission checks only within an active membership.
        if (context.User.IsInRole("Admin"))
        {
            context.Succeed(requirement);
            return;
        }

        var permissions = await _context.BusinessUserPermissions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(permission => permission.BusinessUserId == membershipId.Value)
            .Select(up => up.Permission.Key)
            .ToListAsync();

        // direct permission
        if (permissions.Contains(requirement.Permission))
        {
            context.Succeed(requirement);
            return;
        }

        // manage_* also allows view_*
        if (requirement.Permission.StartsWith("view_"))
        {
            var managePermission = requirement.Permission.Replace("view_", "manage_");

            if (permissions.Contains(managePermission))
            {
                context.Succeed(requirement);
                return;
            }
        }
    }
}