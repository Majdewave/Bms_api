using System.Security.Claims;
using Clienta.Api.Data;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Middleware
{
    public class TenantMiddleware
    {
        private readonly RequestDelegate _next;

        public TenantMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task Invoke(HttpContext context, ITenantContext tenantContext, AppDbContext db)
        {
            var principal = context.User;
            var tenantIdClaim = principal?.Claims?
                .FirstOrDefault(c => c.Type == "tenant_id");
            var userIdClaim = principal?.FindFirst(ClaimTypes.NameIdentifier);
            var hasUserId = Guid.TryParse(userIdClaim?.Value, out var userId);
            var endpoint = context.GetEndpoint();
            var isTenantJwt = principal != null &&
                principal.Identity?.IsAuthenticated == true &&
                principal.HasClaim(claim => claim.Type == ClaimTypes.Role) &&
                !principal.HasClaim(claim => claim.Type == "gateway_credential_id") &&
                !principal.HasClaim("token_scope", "platform");
            var requiresAuthorization = endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0;
            var allowsAnonymous = endpoint?.Metadata.GetMetadata<IAllowAnonymous>() != null;

            if (tenantIdClaim != null &&
                Guid.TryParse(tenantIdClaim.Value, out var tenantId))
            {
                tenantContext.SetTenant(tenantId);

                if (isTenantJwt && requiresAuthorization && !allowsAnonymous)
                {
                    if (!hasUserId)
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }

                    if (!InterpreterViewerContextHttpContext.TryGetValidatedContext(context, out _) &&
                        !ClientViewerAuthorizationContextHttpContext.TryGetValidatedContext(context, out _))
                    {
                        var hasActiveMembership = await db.BusinessUsers
                            .IgnoreQueryFilters()
                            .AnyAsync(membership =>
                                membership.UserId == userId &&
                                membership.TenantId == tenantId &&
                                membership.IsActive,
                                context.RequestAborted);
                        if (!hasActiveMembership)
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return;
                        }
                    }

                    tenantContext.SetUserId(userId);
                }
                else if (hasUserId)
                {
                    tenantContext.SetUserId(userId);
                }
            }

            await _next(context);
        }
    }
}