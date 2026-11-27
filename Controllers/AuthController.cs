using Microsoft.Extensions.Caching.Memory;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;


namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly JwtService _jwtService;
    private readonly IAuthService _authService;
    private readonly ILogger<AuthController> _logger;
    private readonly ResetRateLimiter _rateLimiter;
    private readonly IEmailService _emailService;
    private readonly IOnboardingLocalizationService _onboardingLocalization;
    private readonly ITenantApprovalService _tenantApprovalService;
    private readonly ITenantAccessValidator _tenantAccessValidator;
    private readonly IConfiguration _configuration;

    public AuthController(
        AppDbContext context,
        JwtService jwtService,
        IAuthService authService,
        ILogger<AuthController> logger,
        ResetRateLimiter rateLimiter,
        IEmailService emailService,
        IOnboardingLocalizationService onboardingLocalization,
        ITenantApprovalService tenantApprovalService,
        ITenantAccessValidator tenantAccessValidator,
        IConfiguration configuration)
    {
        _context = context;
        _jwtService = jwtService;
        _authService = authService;
        _logger = logger;
        _rateLimiter = rateLimiter;
        _emailService = emailService;
        _onboardingLocalization = onboardingLocalization;
        _tenantApprovalService = tenantApprovalService;
        _tenantAccessValidator = tenantAccessValidator;
        _configuration = configuration;
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        try
        {
            var language = _onboardingLocalization.ResolveLanguage(request.Language, Request.Headers["Accept-Language"].ToString());

            if (!TenantProductService.TryParseRegistrationProduct(request.ProductType, out var productType))
            {
                return BadRequest(new
                {
                    code = "PRODUCT_TYPE_REQUIRED",
                    message = "Select CLIENTA Clinic or CLIENTA Business.",
                    field = "productType"
                });
            }

            if (!request.AcceptedTerms)
            {
                return BadRequest(new
                {
                    code = "TERMS_ACCEPTANCE_REQUIRED",
                    message = "You must accept the Terms of Service and Privacy Policy to create an account.",
                    field = "acceptedTerms"
                });
            }

            if (string.IsNullOrWhiteSpace(request.BusinessName))
            {
                return BadRequest(new
                {
                    code = "BUSINESS_NAME_REQUIRED",
                    message = _onboardingLocalization.GetMessage("BUSINESS_NAME_REQUIRED", language),
                    field = "businessName"
                });
            }

            if (string.IsNullOrWhiteSpace(request.FullName))
            {
                return BadRequest(new
                {
                    code = "FULL_NAME_REQUIRED",
                    message = _onboardingLocalization.GetMessage("FULL_NAME_REQUIRED", language),
                    field = "fullName"
                });
            }

            if (string.IsNullOrWhiteSpace(request.Email))
            {
                return BadRequest(new
                {
                    code = "EMAIL_REQUIRED",
                    message = _onboardingLocalization.GetMessage("EMAIL_REQUIRED", language),
                    field = "email"
                });
            }

            if (string.IsNullOrWhiteSpace(request.Phone))
            {
                return BadRequest(new
                {
                    code = "PHONE_REQUIRED",
                    message = _onboardingLocalization.GetMessage("PHONE_REQUIRED", language),
                    field = "phone"
                });
            }

            var normalizedPhone = request.Phone.Trim();
            var phoneDigits = new string(normalizedPhone.Where(char.IsDigit).ToArray());
            if (phoneDigits.Length < 7 || phoneDigits.Length > 15 || !System.Text.RegularExpressions.Regex.IsMatch(normalizedPhone, @"^\+?[0-9()\-\s.]{7,20}$"))
            {
                return BadRequest(new
                {
                    code = "PHONE_INVALID",
                    message = _onboardingLocalization.GetMessage("PHONE_INVALID", language),
                    field = "phone"
                });
            }

            if (string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new
                {
                    code = "PASSWORD_REQUIRED",
                    message = _onboardingLocalization.GetMessage("PASSWORD_REQUIRED", language),
                    field = "password"
                });
            }

            if (request.Password.Length < 6)
            {
                return BadRequest(new
                {
                    code = "PASSWORD_TOO_SHORT",
                    message = _onboardingLocalization.GetMessage("PASSWORD_TOO_SHORT", language),
                    field = "password"
                });
            }

            if (string.IsNullOrWhiteSpace(request.ConfirmPassword) || request.Password != request.ConfirmPassword)
            {
                return BadRequest(new
                {
                    code = "PASSWORDS_DO_NOT_MATCH",
                    message = _onboardingLocalization.GetMessage("PASSWORDS_DO_NOT_MATCH", language),
                    field = "confirmPassword"
                });
            }

            var normalizedEmail = request.Email.Trim().ToLower();

            var existingUser = await _context.Users
                .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail);

            if (existingUser != null)
            {
                return BadRequest(new
                {
                    code = "USER_ALREADY_EXISTS",
                    message = _onboardingLocalization.GetMessage("USER_ALREADY_EXISTS", language),
                    field = "email"
                });
            }
            var subdomain = request.BusinessName
            .Trim()
            .ToLower()
            .Replace(" ", "");

            var existingTenant = await _context.Tenants
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.Subdomain == subdomain);

            if (existingTenant != null)
            {
                return BadRequest(new
                {
                    code = "BUSINESS_ALREADY_EXISTS",
                    message = _onboardingLocalization.GetMessage("BUSINESS_ALREADY_EXISTS", language),
                    field = "businessName"
                });
            }

            DateTime? registrationLocal = null;
            var registrationUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(request.TimeZoneId))
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
                    registrationLocal = TimeZoneInfo.ConvertTimeFromUtc(registrationUtc, tz);
                }
                catch
                {
                    registrationLocal = null;
                }
            }


            var tenant = new Tenant
            {
                Id = Guid.NewGuid(),
                Name = request.BusinessName,
                Phone = normalizedPhone,
                Subdomain = subdomain,
                Plan = PlanType.Trial,
                ProductType = productType,
                SubscriptionStatus = SubscriptionStatus.PendingApproval,
                PreferredLanguage = language,
                TrialStartsAt = null,
                TrialEndsAt = null,
                IsSuspended = false,
                CreatedAt = registrationUtc,

                // Legal consent
                TermsAcceptedAtUtc = registrationUtc,
                TermsVersion = _configuration["Legal:TermsVersion"],
                PrivacyVersion = _configuration["Legal:PrivacyVersion"],
            };
            _context.Tenants.Add(tenant);
            await _context.SaveChangesAsync();


            var user = new User
            {
                Id = Guid.NewGuid(),
                Email = normalizedEmail,
                PasswordHash = HashPassword(request.Password),
                Role = "Admin",
                TenantId = tenant.Id,
                CreatedAt = DateTime.UtcNow,
                FullName = request.FullName.Trim()
            };

            _context.Users.Add(user);
            _context.BusinessUsers.Add(new BusinessUser
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = user.Id,
                Role = user.Role,
                RoleLabel = user.Role
            });
            await _context.SaveChangesAsync();


            await _context.Tenants
                .Where(t => t.Id == tenant.Id)
                .ExecuteUpdateAsync(t => t
                    .SetProperty(x => x.OwnerUserId, user.Id));



            // sending mail for me about every new Tenant (Trial)
            try
            {
                await _emailService.SendEmailAsync(
                    "Clienta-Support@digitalpenpro.com",
                    "🎉 New Clienta Registration (Pending Approval)",
                    BuildRegistrationAdminEmail(tenant, user, request, language, registrationUtc, registrationLocal)
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed sending admin registration notification");
            }


            try
            {
                var emailLanguage = _onboardingLocalization.ResolveLanguage(tenant.PreferredLanguage, Request.Headers["Accept-Language"].ToString());
                var customerWelcome = _onboardingLocalization.BuildPendingApprovalWelcomeEmail(emailLanguage, user.FullName ?? string.Empty);
                await _emailService.SendEmailAsync(
                    user.Email,
                    customerWelcome.Subject,
                    customerWelcome.HtmlBody
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed sending pending-approval welcome email");
            }

            return Ok(new
            {
                success = true,
                message = _onboardingLocalization.GetMessage("REGISTER_PENDING_APPROVAL_SUCCESS", language),
                status = "PendingApproval",
                tenantId = tenant.Id
            });
        }
        catch (DbUpdateException ex)
        {
            return StatusCode(500, new
            {
                code = "DATABASE_ERROR",
                message = ex.InnerException?.Message ?? "Database error"
            });
        }
        catch (Exception)
        {
            return StatusCode(500, new
            {
                code = "UNKNOWN_ERROR",
                message = "Something went wrong"
            });
        }
    }


    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            return InvalidCredentials();

        var normalizedEmail = request.Email.Trim().ToUpperInvariant();
        var matchingUsers = await _context.Users
            .IgnoreQueryFilters()
            .Where(user =>
                user.NormalizedEmail == normalizedEmail ||
                (user.NormalizedEmail == null && user.Email.Trim().ToUpper() == normalizedEmail))
            .Take(2)
            .ToListAsync();

        if (matchingUsers.Count != 1)
            return InvalidCredentials();

        var user = matchingUsers[0];
        if (!user.IsActive || !BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
            return InvalidCredentials();

        var activeMemberships = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(membership => membership.Tenant)
            .Where(membership => membership.UserId == user.Id && membership.IsActive)
            .OrderBy(membership => membership.Tenant.Name)
            .ToListAsync();

        if (activeMemberships.Count == 0)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "NO_ACTIVE_MEMBERSHIPS",
                message = "This account has no active clinic memberships."
            });
        }

        var eligibleMemberships = new List<BusinessUser>();
        foreach (var membership in activeMemberships)
        {
            if (membership.Tenant != null &&
                await TenantAccessErrorAsync(membership.Tenant) == null)
            {
                eligibleMemberships.Add(membership);
            }
        }

        if (eligibleMemberships.Count == 0)
        {
            var suspendedTenant = activeMemberships
                .Select(membership => membership.Tenant)
                .FirstOrDefault(tenant => tenant?.IsSuspended == true);
            if (suspendedTenant != null)
                return TenantAccessError(suspendedTenant);

            var pendingTenant = activeMemberships
                .Select(membership => membership.Tenant)
                .FirstOrDefault(tenant => tenant?.SubscriptionStatus == SubscriptionStatus.PendingApproval);
            if (pendingTenant != null)
                return TenantAccessError(pendingTenant);

            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "TENANT_ACCESS_UNAVAILABLE",
                message = "No clinic membership is currently available."
            });
        }

        if (eligibleMemberships.Count == 1)
            return await CompleteMembershipLoginAsync(user, eligibleMemberships[0]);

        var selectionToken = _jwtService.GenerateMembershipSelectionToken(user.Id);
        return Ok(new
        {
            selectionRequired = true,
            selectionToken = selectionToken.Token,
            expiresAtUtc = selectionToken.ExpiresAtUtc,
            memberships = eligibleMemberships.Select(membership => new
            {
                id = membership.Id,
                tenantName = membership.Tenant.Name,
                roleLabel = membership.RoleLabel,
                role = membership.Role
            })
        });
    }

    [AllowAnonymous]
    [HttpPost("login/select-membership")]
    public async Task<IActionResult> SelectMembership(MembershipSelectionLoginRequest request)
    {
        var userId = _jwtService.TryValidateMembershipSelectionToken(request.SelectionToken);
        if (!userId.HasValue)
        {
            return Unauthorized(new
            {
                code = "INVALID_SELECTION_TOKEN",
                message = "The clinic selection session is invalid or expired. Please sign in again."
            });
        }

        var user = await _context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(candidate => candidate.Id == userId.Value);

        if (user == null || !user.IsActive)
            return InvalidCredentials();

        var membership = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(candidate => candidate.Tenant)
            .FirstOrDefaultAsync(candidate =>
                candidate.Id == request.MembershipId &&
                candidate.UserId == user.Id);

        if (membership == null)
        {
            return Forbid();
        }

        if (!membership.IsActive)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "MEMBERSHIP_INACTIVE",
                message = "This clinic membership is inactive."
            });
        }

        if (membership.Tenant == null)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "TENANT_ACCESS_UNAVAILABLE",
                message = "This clinic is unavailable."
            });

        var accessError = await TenantAccessErrorAsync(membership.Tenant);
        if (accessError != null)
            return accessError;

        return await CompleteMembershipLoginAsync(user, membership);
    }

    private IActionResult InvalidCredentials() => Unauthorized(new
    {
        code = "INVALID_CREDENTIALS",
        message = "Email or password is incorrect"
    });

    private ObjectResult? TenantAccessError(Tenant tenant)
    {
        if (tenant.IsSuspended)
        {
            var language = _onboardingLocalization.ResolveLanguage(
                tenant.PreferredLanguage,
                Request.Headers["Accept-Language"].ToString());
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "ACCOUNT_SUSPENDED",
                message = _onboardingLocalization.GetMessage("ACCOUNT_SUSPENDED", language)
            });
        }

        if (tenant.SubscriptionStatus == SubscriptionStatus.PendingApproval)
        {
            var language = _onboardingLocalization.ResolveLanguage(
                tenant.PreferredLanguage,
                Request.Headers["Accept-Language"].ToString());
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "ACCOUNT_PENDING_APPROVAL",
                message = _onboardingLocalization.GetMessage("PENDING_APPROVAL_LOGIN", language)
            });
        }

        return null;
    }

    private async Task<ObjectResult?> TenantAccessErrorAsync(Tenant tenant)
    {
        var accessError = TenantAccessError(tenant);
        if (accessError != null)
            return accessError;

        if (await _tenantAccessValidator.IsTenantAllowedAsync(tenant.Id, HttpContext.RequestAborted))
            return null;

        var language = _onboardingLocalization.ResolveLanguage(
            tenant.PreferredLanguage,
            Request.Headers["Accept-Language"].ToString());
        return StatusCode(StatusCodes.Status403Forbidden, new
        {
            code = "ACCOUNT_SUSPENDED",
            message = _onboardingLocalization.GetMessage("ACCOUNT_SUSPENDED", language)
        });
    }

    private async Task<IActionResult> CompleteMembershipLoginAsync(User user, BusinessUser membership)
    {
        user.LastLoginAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        var permissions = await _context.BusinessUserPermissions
            .IgnoreQueryFilters()
            .Where(permission => permission.BusinessUserId == membership.Id)
            .Select(permission => permission.Permission.Key)
            .ToListAsync();

        var token = _jwtService.GenerateToken(
            user,
            membership.TenantId,
            membership.Role,
            permissions);

        return Ok(new
        {
            token,
            user = new
            {
                id = user.Id,
                email = user.Email,
                name = user.FullName,
                role = membership.Role.ToLowerInvariant(),
                roleLabel = membership.RoleLabel,
                businessId = membership.TenantId,
                permissions,
                stampUrl = user.StampUrl,
                useStamp = user.UseStamp
            }
        });
    }

    [AllowAnonymous]
    [HttpPost("approve-tenant/{tenantId:guid}")]
    public async Task<IActionResult> ApproveTenant(
        Guid tenantId,
        [FromHeader(Name = "X-Approval-Key")] string? approvalKey,
        CancellationToken cancellationToken)
    {
        var configuredApprovalKey = _configuration["Onboarding:ApprovalApiKey"];

        if (string.IsNullOrWhiteSpace(configuredApprovalKey))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "APPROVAL_NOT_CONFIGURED",
                message = "Approval endpoint is not configured."
            });
        }

        if (string.IsNullOrWhiteSpace(approvalKey) || approvalKey != configuredApprovalKey)
        {
            return Unauthorized(new
            {
                code = "INVALID_APPROVAL_KEY",
                message = "Invalid approval key."
            });
        }

        try
        {
            await _tenantApprovalService.ApproveTenantAsync(tenantId, cancellationToken);

            return Ok(new
            {
                success = true,
                status = SubscriptionStatus.Trialing.ToString(),
                tenantId
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                code = "APPROVAL_INVALID_STATE",
                message = ex.Message
            });
        }
    }

    /// <summary>
    /// Get current authenticated user
    /// </summary>
    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser()
    {
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tenantIdClaim = User.FindFirst("tenant_id")?.Value;

        if (!Guid.TryParse(userId, out var userGuid) ||
            !Guid.TryParse(tenantIdClaim, out var tenantId))
            return Unauthorized();

        var user = await _context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(candidate => candidate.Id == userGuid);

        if (user == null || !user.IsActive)
            return Unauthorized();

        var membership = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(candidate => candidate.Tenant)
            .FirstOrDefaultAsync(candidate =>
                candidate.UserId == user.Id &&
                candidate.TenantId == tenantId);

        if (membership == null || !membership.IsActive || membership.Tenant == null)
            return Unauthorized();

        var accessError = await TenantAccessErrorAsync(membership.Tenant);
        if (accessError != null)
            return accessError;

        var permissions = await _context.BusinessUserPermissions
            .IgnoreQueryFilters()
            .Where(permission => permission.BusinessUserId == membership.Id)
            .Select(permission => permission.Permission.Key)
            .ToListAsync();

        return Ok(new
        {
            id = user.Id.ToString(),
            email = user.Email,
            name = user.FullName,
            role = membership.Role.ToLowerInvariant(),
            roleLabel = membership.RoleLabel,
            businessId = membership.TenantId.ToString(),
            permissions = permissions,
            stampUrl = user.StampUrl,
            useStamp = user.UseStamp
        });
    }

    /// <summary>
    /// Invite a new user (Admin only)
    /// </summary>
    [Authorize(Roles = "Admin")]
    [HttpPost("invite")]
    public async Task<IActionResult> InviteUser([FromBody] InviteUserRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
            return BadRequest("Email is required");

        // Get current tenant from context
        var tenant = HttpContext.Items["TenantContext"] as ITenantContext;
        if (tenant?.TenantId == Guid.Empty)
            return Unauthorized("No business context");

        if (tenant == null)
        {
            return BadRequest("Tenant not found");
        }
        var success = await _authService.InviteUserAsync(request.Email, tenant.TenantId);

        if (!success)
            return BadRequest("User already exists");

        return Ok(new { message = "Invitation sent successfully" });
    }

    /// <summary>
    /// Accept an invite and set password
    /// </summary>
    [AllowAnonymous]
    [HttpPost("accept-invite")]
    public async Task<IActionResult> AcceptInvite([FromBody] AcceptInviteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Token) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest("Token and password are required");
        }

        if (request.Password.Length < 8)
            return BadRequest("Password must be at least 8 characters");

        var success = await _authService.AcceptInviteAsync(
            request.Token,
            request.Password,
            request.FullName);

        if (!success)
            return BadRequest("Invalid or expired token");

        return Ok(new { message = "Account activated successfully" });
    }

    /// <summary>
    /// Request password reset (send reset email)
    /// </summary>
    [AllowAnonymous]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] RequestPasswordResetRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
            return BadRequest("Email is required");

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        // ✔ Rate limit
        if (!_rateLimiter.CanRequest(request.Email, ip))
        {
            return Ok(new
            {
                message = "If an account exists, a password reset email will be sent"
            });
        }

        await _authService.RequestPasswordResetAsync(request.Email);

        return Ok(new
        {
            message = "If an account exists, a password reset email will be sent"
        });
    }

    /// <summary>
    /// Confirm password reset with token
    /// </summary>
    [AllowAnonymous]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Token) ||
            string.IsNullOrWhiteSpace(request.NewPassword))
            return BadRequest("Token and new password are required");

        if (request.NewPassword.Length < 8)
            return BadRequest("Password must be at least 8 characters");

        // Extract tenantId from request or use a default (needs to be added to request model)
        var tenantId = Guid.Empty; // TODO: Extract from token subdomain or request

        var success = await _authService.ResetPasswordAsync(
            request.Token,
            request.NewPassword);

        if (!success)
            return BadRequest("Invalid or expired token");

        return Ok(new { message = "Password reset successfully" });
    }

    /// <summary>
    /// Debug endpoint to view all claims in the current JWT token
    /// </summary>
    [Authorize]
    [HttpGet("debug/claims")]
    public IActionResult GetClaims()
    {
        var claims = User.Claims.Select(c => new
        {
            Type = c.Type,
            Value = c.Value
        }).ToList();

        return Ok(new
        {
            isAuthenticated = User.Identity?.IsAuthenticated,
            claims = claims
        });
    }

    private string HashPassword(string password)
    {
        return BCrypt.Net.BCrypt.HashPassword(password);
    }

    private static string BuildRegistrationAdminEmail(
        Tenant tenant,
        User user,
        RegisterRequest request,
        string preferredLanguage,
        DateTime registrationUtc,
        DateTime? registrationLocal)
    {
        var localSection = registrationLocal.HasValue
            ? $"<p><strong>Registration Date & Time (Local):</strong> {registrationLocal.Value:yyyy-MM-dd HH:mm:ss}</p>"
            : string.Empty;

        return $@"
            <h2>New Clienta Registration Received</h2>
            <p><strong>Business Name:</strong> {tenant.Name}</p>
            <p><strong>Owner:</strong> {user.FullName}</p>
            <p><strong>Phone:</strong> {(string.IsNullOrWhiteSpace(tenant.Phone) ? "N/A" : tenant.Phone)}</p>
            <p><strong>Email:</strong> {user.Email}</p>
            <p><strong>Preferred Language:</strong> {preferredLanguage}</p>
            <p><strong>CLIENTA Product:</strong> {tenant.ProductType}</p>
            <p><strong>Business Type:</strong> {(string.IsNullOrWhiteSpace(request.BusinessType) ? "N/A" : request.BusinessType)}</p>
            <p><strong>Registration Date & Time (UTC):</strong> {registrationUtc:yyyy-MM-dd HH:mm:ss} UTC</p>
            {localSection}
            <p><strong>Tenant Id:</strong> {tenant.Id}</p>
            <p><strong>Subdomain:</strong> {tenant.Subdomain}</p>
            <p><strong>Trial Plan:</strong> {tenant.Plan} (starts after approval)</p>
            <p><strong>Status:</strong> {tenant.SubscriptionStatus}</p>
        ";
    }
}

public record LoginRequest(string Email, string Password);

