using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Clienta.Api.Authorization;
using Clienta.Api.Data;
using Clienta.Api.Services;
using Clienta.Api.Entities;
using Clienta.Api.DTOs;
using Clienta.Api.Models;

namespace Clienta.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/staff")]
public class StaffController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly IWebHostEnvironment _env;
    private readonly IFileStorage _fileStorage;
    private readonly IAuthService _authService;
    private readonly IAuthorizationService _authorization;

    public StaffController(
        AppDbContext context,
        ITenantContext tenant,
        IWebHostEnvironment env,
        IFileStorage fileStorage,
        IAuthService authService,
        IAuthorizationService authorization)
    {
        _context = context;
        _tenant = tenant;
        _env = env;
        _fileStorage = fileStorage;
        _authService = authService;
        _authorization = authorization;
    }

    private Task<bool> IsBusinessTenantAsync() => _context.Tenants.AsNoTracking()
        .AnyAsync(tenant => tenant.Id == _tenant.TenantId && tenant.ProductType == TenantProductType.Business);

    private async Task<bool> CanReadDirectoryAsync()
    {
        var isBusiness = await IsBusinessTenantAsync();
        var hasManagePermission = (await _authorization.AuthorizeAsync(User, resource: null, policyName: "manage_staff")).Succeeded;
        return StaffManagementAccessRules.CanReadDirectory(isBusiness, User.IsInRole("Staff"), hasManagePermission);
    }

    private async Task<bool> CanManageStaffAsync()
    {
        var isBusiness = await IsBusinessTenantAsync();
        var hasManagePermission = (await _authorization.AuthorizeAsync(User, resource: null, policyName: "manage_staff")).Succeeded;
        return StaffManagementAccessRules.CanManage(isBusiness, User.IsInRole("Admin"), hasManagePermission);
    }

    private async Task<List<Guid>> GetDepartmentIdsAsync(Guid staffId)
    {
        return await _context.StaffDepartments
            .Where(sd => sd.StaffId == staffId)
            .OrderBy(sd => sd.CreatedAt)
            .Select(sd => sd.DepartmentId)
            .ToListAsync();
    }

    private static string? NormalizeRole(string? role) => role?.Trim() switch
    {
        "Admin" => "Admin",
        "Staff" => "Staff",
        "Interpreter" => "Interpreter",
        "Technician" => "Technician",
        _ => null
    };

    private static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    private async Task<IActionResult?> ValidatePermissionKeysAsync(IEnumerable<string>? permissionKeys)
    {
        var requestedKeys = permissionKeys?.Distinct(StringComparer.Ordinal).ToList() ?? [];
        if (requestedKeys.Count == 0)
            return null;

        var knownKeys = await _context.Permissions
            .AsNoTracking()
            .Where(permission => requestedKeys.Contains(permission.Key))
            .Select(permission => permission.Key)
            .ToListAsync();
        var unknownKeys = requestedKeys.Except(knownKeys, StringComparer.Ordinal).ToArray();

        return unknownKeys.Length == 0
            ? null
            : BadRequest(new
            {
                code = "UNKNOWN_PERMISSION_KEYS",
                message = $"Unknown permission key(s): {string.Join(", ", unknownKeys)}.",
                invalidKeys = unknownKeys
            });
    }

    private Task<List<User>> FindUsersByEmailAsync(string normalizedEmail) =>
        _context.Users
            .IgnoreQueryFilters()
            .Where(user =>
                user.NormalizedEmail == normalizedEmail ||
                (user.NormalizedEmail == null && user.Email.Trim().ToUpper() == normalizedEmail))
            .ToListAsync();

    private async Task SyncBusinessUserPermissionsAsync(
        BusinessUser businessUser,
        IEnumerable<string>? permissionKeys)
    {
        var existingPermissions = await _context.BusinessUserPermissions
            .Where(permission => permission.BusinessUserId == businessUser.Id)
            .ToListAsync();
        _context.BusinessUserPermissions.RemoveRange(existingPermissions);

        var requestedKeys = permissionKeys?.Distinct(StringComparer.Ordinal).ToList() ?? [];
        if (requestedKeys.Count == 0)
            return;

        var permissions = await _context.Permissions
            .Where(permission => requestedKeys.Contains(permission.Key))
            .ToListAsync();

        foreach (var permission in permissions)
        {
            _context.BusinessUserPermissions.Add(new BusinessUserPermission
            {
                Id = Guid.NewGuid(),
                BusinessUserId = businessUser.Id,
                PermissionId = permission.Id
            });
        }
    }

    private async Task SyncDepartmentsAsync(Guid staffId, IEnumerable<Guid>? departmentIds, bool requiresDepartment)
    {
        var normalizedDepartmentIds = departmentIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList() ?? new List<Guid>();

        if (requiresDepartment && normalizedDepartmentIds.Count == 0)
        {
            throw new InvalidOperationException("At least one department must be selected for non-admin staff.");
        }

        var existingLinks = await _context.StaffDepartments
            .Where(sd => sd.StaffId == staffId)
            .ToListAsync();

        _context.StaffDepartments.RemoveRange(existingLinks);

        if (normalizedDepartmentIds.Count == 0)
        {
            return;
        }

        var validDepartmentIds = await _context.Departments
            .Where(department => normalizedDepartmentIds.Contains(department.Id))
            .Select(department => department.Id)
            .ToListAsync();

        if (validDepartmentIds.Count != normalizedDepartmentIds.Count)
        {
            throw new InvalidOperationException("One or more selected departments are invalid.");
        }

        foreach (var departmentId in validDepartmentIds)
        {
            _context.StaffDepartments.Add(new StaffDepartment
            {
                Id = Guid.NewGuid(),
                TenantId = _tenant.TenantId,
                StaffId = staffId,
                DepartmentId = departmentId,
            });
        }
    }

    private async Task<StaffResponse> BuildResponseAsync(BusinessUser businessUser)
    {
        var user = businessUser.User;
        var permissionKeys = await _context.BusinessUserPermissions
            .Where(permission => permission.BusinessUserId == businessUser.Id)
            .Select(permission => permission.Permission.Key)
            .ToListAsync();
        var departmentIds = await GetDepartmentIdsAsync(businessUser.Id);

        return BuildResponse(
            businessUser,
            permissionKeys,
            departmentIds,
            await IsOwnerAsync(user.Id));
    }

    private Task<bool> IsOwnerAsync(Guid userId) => _context.Tenants
        .AnyAsync(tenant => tenant.Id == _tenant.TenantId && tenant.OwnerUserId == userId);

    private async Task<bool> HasCurrentBusinessCapabilitiesAsync()
    {
        var tenant = await _context.Tenants
            .AsNoTracking()
            .Where(item => item.Id == _tenant.TenantId)
            .Select(item => new { item.ProductType, item.Plan })
            .FirstOrDefaultAsync();

        return tenant is not null &&
            BusinessPlanEntitlement.HasCurrentBusinessCapabilities(tenant.ProductType, tenant.Plan);
    }

    private static StaffResponse BuildResponse(BusinessUser businessUser, IReadOnlyList<string> permissions, IReadOnlyList<Guid> departmentIds, bool isOwner) => new(
        businessUser.Id,
        businessUser.UserId,
        businessUser.User.Email,
        businessUser.User.FullName ?? string.Empty,
        businessUser.RoleLabel ?? string.Empty,
        businessUser.Role,
        businessUser.IsActive,
        permissions.ToList(),
        departmentIds.ToList(),
        businessUser.User.LastLoginAt,
        businessUser.User.StampUrl,
        businessUser.User.UseStamp,
        isOwner);

    private static StaffResponse BuildResponse(User user, Guid id, IReadOnlyList<string> permissions, IReadOnlyList<Guid> departmentIds, bool isOwner) => new(
        id,
        user.Id,
        user.Email,
        user.FullName ?? string.Empty,
        user.RoleLabel ?? string.Empty,
        user.Role,
        user.IsActive,
        permissions.ToList(),
        departmentIds.ToList(),
        user.LastLoginAt,
        user.StampUrl,
        user.UseStamp,
        isOwner);

    // GET /api/staff
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        if (!await CanReadDirectoryAsync()) return Forbid();
        var businessStaffReadOnly = await IsBusinessTenantAsync() && User.IsInRole("Staff");
        var ownerUserId = await _context.Tenants
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.OwnerUserId)
            .FirstOrDefaultAsync();

        var staff = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(bu => bu.User)
            .Where(bu => bu.TenantId == _tenant.TenantId)
            .ToListAsync();

        var staffIds = staff.Select(member => member.Id).ToList();
        var permissionRows = await _context.BusinessUserPermissions
            .Where(permission => staffIds.Contains(permission.BusinessUserId))
            .Select(permission => new
            {
                permission.BusinessUserId,
                PermissionKey = permission.Permission.Key
            })
            .ToListAsync();

        var permissionMap = permissionRows
            .GroupBy(row => row.BusinessUserId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.PermissionKey).ToList());

        var departmentMap = await _context.StaffDepartments
            .Where(sd => staffIds.Contains(sd.StaffId))
            .GroupBy(sd => sd.StaffId)
            .ToDictionaryAsync(group => group.Key, group => group.Select(item => item.DepartmentId).OrderBy(id => id).ToList());

        var staffResponse = staff.Select(bu => BuildResponse(
            bu,
            permissionMap.TryGetValue(bu.Id, out var keys) ? keys : new List<string>(),
            departmentMap.TryGetValue(bu.Id, out var ids) ? ids : new List<Guid>(),
            bu.User.Id == ownerUserId
        )).ToList();

        if (ownerUserId.HasValue && staff.All(member => member.UserId != ownerUserId.Value))
        {
            var owner = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(user => user.Id == ownerUserId.Value && user.TenantId == _tenant.TenantId);

            if (owner != null)
            {
                staffResponse.Add(BuildResponse(owner, owner.Id, [], [], true));
            }
        }

        if (businessStaffReadOnly)
        {
            return Ok(staffResponse.Select(member => new
            {
                member.Id,
                member.FullName,
                member.RoleLabel,
                member.Role,
                member.IsOwner,
            }));
        }

        return Ok(staffResponse);
    }

    // GET /api/staff/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        if (!await CanManageStaffAsync()) return Forbid();
        // Find BusinessUser by Id and TenantId
        var businessUser = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(bu => bu.User)
            .FirstOrDefaultAsync(bu =>(bu.Id == id || bu.UserId == id) && bu.TenantId == _tenant.TenantId);
      
        if (businessUser == null)
        {
            var owner = await _context.Users.FirstOrDefaultAsync(user =>
                user.Id == id &&
                user.TenantId == _tenant.TenantId &&
                _context.Tenants.Any(tenant => tenant.Id == _tenant.TenantId && tenant.OwnerUserId == user.Id));

            return owner == null ? NotFound() : Ok(BuildResponse(owner, owner.Id, [], [], true));
        }

        return Ok(await BuildResponseAsync(businessUser));
    }

    // POST /api/staff
    [HttpPost]
    public async Task<IActionResult> Create(CreateStaffRequest request)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Forbid();
        if (!await CanManageStaffAsync()) return Forbid();

        var role = NormalizeRole(request.Role);
        if (role == null)
            return BadRequest("Role must be Admin, Staff, Interpreter, or Technician.");

        var permissionError = await ValidatePermissionKeysAsync(request.Permissions);
        if (permissionError != null)
            return permissionError;

        var normalizedEmail = NormalizeEmail(request.Email);
        if (normalizedEmail.Length == 0)
            return BadRequest("Email is required.");

        var matchingUsers = await FindUsersByEmailAsync(normalizedEmail);
        if (matchingUsers.Count > 1)
            return Conflict("Multiple existing accounts use this email. Resolve the duplicate identities before adding this user.");

        var user = matchingUsers.SingleOrDefault();
        var isNewUser = user == null;
        if (user != null)
        {
            var existingMembership = await _context.BusinessUsers
                .IgnoreQueryFilters()
                .AnyAsync(membership =>
                    membership.UserId == user.Id &&
                    membership.TenantId == _tenant.TenantId);

            if (existingMembership)
                return Conflict("User already belongs to this clinic.");
        }

        var permissions = role == "Staff" ? request.Permissions : [];
        var departmentIds = role is "Interpreter" or "Technician" ? [] : request.DepartmentIds;

        if (isNewUser && role != "Interpreter" && string.IsNullOrWhiteSpace(request.Password))
            return BadRequest("Password is required for Admin, Staff, and Technician users.");

        var now = DateTime.UtcNow;
        if (isNewUser)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Email = request.Email.Trim(),
                NormalizedEmail = normalizedEmail,
                PasswordHash = role == "Interpreter"
                    ? string.Empty
                    : BCrypt.Net.BCrypt.HashPassword(request.Password!),
                Role = role,
                RoleLabel = request.RoleLabel,
                FullName = request.FullName,
                UseStamp = request.UseStamp,
                IsActive = role != "Interpreter",
                CreatedAt = now,
                TenantId = _tenant.TenantId
            };

            _context.Users.Add(user);
        }
        else if (user!.NormalizedEmail == null)
        {
            user.NormalizedEmail = normalizedEmail;
        }

        var resolvedUser = user ?? throw new InvalidOperationException("Failed to resolve staff identity.");
        var businessUser = new BusinessUser
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            UserId = resolvedUser.Id,
            User = resolvedUser,
            Role = role,
            RoleLabel = request.RoleLabel,
            IsActive = isNewUser ? role != "Interpreter" : true,
            CreatedAt = now
        };
        _context.BusinessUsers.Add(businessUser);

        if (role == "Staff" && permissions.Any())
        {
            var allowedPermissions = await _context.Permissions
                .Where(permission => permissions.Contains(permission.Key))
                .ToListAsync();

            foreach (var permission in allowedPermissions)
            {
                _context.BusinessUserPermissions.Add(new BusinessUserPermission
                {
                    Id = Guid.NewGuid(),
                    BusinessUserId = businessUser.Id,
                    PermissionId = permission.Id
                });

                if (isNewUser)
                {
                    _context.UserPermissions.Add(new UserPermission
                    {
                        Id = Guid.NewGuid(),
                        UserId = resolvedUser.Id,
                        PermissionId = permission.Id
                    });
                }
            }
        }

        try
        {
            await SyncDepartmentsAsync(
                businessUser.Id,
                departmentIds,
                role == "Staff" && !(await HasCurrentBusinessCapabilitiesAsync()));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }

        await _context.SaveChangesAsync();

        if (isNewUser && role == "Interpreter")
        {
            var inviteSent = await _authService.SendInviteToExistingUserAsync(
                resolvedUser.Id,
                _tenant.TenantId);

            if (!inviteSent)
            {
                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    "Interpreter was created, but the invitation could not be sent.");
            }
        }

        return CreatedAtAction(nameof(GetAll), await BuildResponseAsync(businessUser));
    }

    // PUT /api/staff/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(Guid id, UpdateStaffRequest request)
    {
        if (!await CanManageStaffAsync()) return Forbid();
        var ownerUserId = await _context.Tenants
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.OwnerUserId)
            .FirstOrDefaultAsync();

        var businessUser = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(bu => bu.User)
            .FirstOrDefaultAsync(bu => (bu.Id == id || bu.UserId == id) && bu.TenantId == _tenant.TenantId);

        var user = businessUser?.User;
        if (user == null && ownerUserId == id)
        {
            user = await _context.Users.FirstOrDefaultAsync(candidate =>
                candidate.Id == id && candidate.TenantId == _tenant.TenantId);
        }

        if (user == null)
            return NotFound();

        var role = NormalizeRole(request.Role);
        if (role == null)
            return BadRequest("Role must be Admin, Staff, Interpreter, or Technician.");

        var permissionError = await ValidatePermissionKeysAsync(request.Permissions);
        if (permissionError != null)
            return permissionError;

        var isOwner = ownerUserId == user.Id;
        if (isOwner && (!request.IsActive || role != "Admin"))
            return Conflict("The tenant owner cannot be deactivated or changed from the Admin role.");

        if (isOwner && !string.IsNullOrWhiteSpace(request.Password) && _tenant.UserId != user.Id)
            return Forbid();

        var permissions = role == "Staff" ? request.Permissions : [];
        var departmentIds = role is "Interpreter" or "Technician" ? [] : request.DepartmentIds;
        var hasOtherMemberships = businessUser != null && await _context.BusinessUsers
            .IgnoreQueryFilters()
            .AnyAsync(membership =>
                membership.UserId == user.Id &&
                membership.TenantId != _tenant.TenantId);
        var updateLegacyUser = businessUser == null ||
            (!hasOtherMemberships && user.TenantId == _tenant.TenantId);

        if (!updateLegacyUser &&
            (NormalizeEmail(request.Email) != (user.NormalizedEmail ?? NormalizeEmail(user.Email)) ||
             !string.IsNullOrWhiteSpace(request.Password)))
        {
            return Conflict("Email and password are shared by the existing account and cannot be changed from this tenant membership.");
        }

        if (updateLegacyUser)
        {
            var normalizedEmail = NormalizeEmail(request.Email);
            if (normalizedEmail.Length == 0)
                return BadRequest("Email is required.");

            var matchingUsers = await FindUsersByEmailAsync(normalizedEmail);
            if (matchingUsers.Any(candidate => candidate.Id != user.Id))
                return Conflict("Email already exists.");

            user.Email = request.Email.Trim();
            user.NormalizedEmail = normalizedEmail;
            user.FullName = request.FullName;
            user.RoleLabel = request.RoleLabel;
            user.IsActive = request.IsActive;
            user.UseStamp = request.UseStamp;
            user.Role = role;

            if (!string.IsNullOrWhiteSpace(request.Password))
                user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

            if (!isOwner)
            {
                var existingPermissions = await _context.UserPermissions
                    .Where(permission => permission.UserId == user.Id)
                    .ToListAsync();
                _context.UserPermissions.RemoveRange(existingPermissions);

                if (role == "Staff" && permissions.Any())
                {
                    var allowedPermissions = await _context.Permissions
                        .Where(permission => permissions.Contains(permission.Key))
                        .ToListAsync();

                    foreach (var permission in allowedPermissions)
                    {
                        _context.UserPermissions.Add(new UserPermission
                        {
                            Id = Guid.NewGuid(),
                            UserId = user.Id,
                            PermissionId = permission.Id
                        });
                    }
                }
            }
        }

        if (businessUser != null)
        {
            businessUser.Role = role;
            businessUser.RoleLabel = request.RoleLabel;
            businessUser.IsActive = request.IsActive;
            businessUser.UpdatedAt = DateTime.UtcNow;

            if (!isOwner)
            {
                await SyncBusinessUserPermissionsAsync(businessUser, permissions);
            }

            try
            {
                await SyncDepartmentsAsync(
                    businessUser.Id,
                    departmentIds,
                    role == "Staff" && !(await HasCurrentBusinessCapabilitiesAsync()));
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        await _context.SaveChangesAsync();

        return businessUser == null
            ? Ok(BuildResponse(user, user.Id, [], [], true))
            : Ok(await BuildResponseAsync(businessUser));
    }

    // POST /api/staff/{id}/stamp
    [HttpPost("{id}/stamp")]
    public async Task<IActionResult> UploadStamp(Guid id, IFormFile file)
    {
        if (!await CanManageStaffAsync()) return Forbid();
        if (file == null || file.Length == 0)
            return BadRequest("No file uploaded");

        var allowedMimeTypes = new[] { "image/jpeg", "image/png", "image/gif", "image/webp" };
        if (!allowedMimeTypes.Contains(file.ContentType?.ToLower()))
            return BadRequest("Only image files are allowed (JPEG, PNG, GIF, WebP)");

        const long maxFileSize = 2 * 1024 * 1024;
        if (file.Length > maxFileSize)
            return BadRequest("File size must not exceed 2MB");

        // Find BusinessUser by id (not User)
        var businessUser = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .Include(bu => bu.User)
            .FirstOrDefaultAsync(bu => bu.Id == id && bu.TenantId == _tenant.TenantId);

        if (businessUser == null)
            return NotFound("Staff not found");

        if (businessUser.User.TenantId != _tenant.TenantId ||
            await _context.BusinessUsers.IgnoreQueryFilters()
                .AnyAsync(membership =>
                    membership.UserId == businessUser.UserId &&
                    membership.TenantId != _tenant.TenantId))
        {
            return Conflict("The shared account stamp cannot be changed from this tenant membership.");
        }

        var fileExtension = Path.GetExtension(file.FileName).ToLower();
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var fileName = $"stamp_{id}_{timestamp}{fileExtension}";
        var key = $"tenants/{_tenant.TenantId}/staff/{id}/{fileName}";

        if (!string.IsNullOrWhiteSpace(businessUser.User.StampUrl))
        {
            if (Uri.TryCreate(businessUser.User.StampUrl, UriKind.Absolute, out var oldUri))
            {
                var oldKey = oldUri.AbsolutePath.TrimStart('/');
                await _fileStorage.DeleteAsync(oldKey);
            }
        }

        using var stream = file.OpenReadStream();
        var stampUrl = await _fileStorage.UploadAsync(stream, key, file.ContentType);

        businessUser.User.StampUrl = stampUrl;
        businessUser.User.UseStamp = true;

        await _context.SaveChangesAsync();

        return Ok(new { stampUrl = businessUser.User.StampUrl, useStamp = businessUser.User.UseStamp });
    }

    // DELETE /api/staff/{userId}
    [HttpDelete("{userId:guid}")]
    public async Task<IActionResult> Delete(Guid userId)
    {
        if (!await CanManageStaffAsync()) return Forbid();

        var tenantId = _tenant.TenantId;
        var ownerUserId = await _context.Tenants
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.OwnerUserId)
            .FirstOrDefaultAsync();

        if (ownerUserId == userId)
            return Conflict("The tenant owner cannot be deleted.");

        var businessUser = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(membership =>
                membership.UserId == userId &&
                membership.TenantId == tenantId);
        if (businessUser == null)
            return NotFound();

        var user = await _context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(candidate => candidate.Id == userId);
        if (user == null)
            return NotFound();

        var membershipPermissions = await _context.BusinessUserPermissions
            .Where(permission => permission.BusinessUserId == businessUser.Id)
            .ToListAsync();
        _context.BusinessUserPermissions.RemoveRange(membershipPermissions);

        var departmentLinks = await _context.StaffDepartments
            .Where(link => link.TenantId == tenantId && link.StaffId == businessUser.Id)
            .ToListAsync();
        _context.StaffDepartments.RemoveRange(departmentLinks);

        var appointments = await _context.Appointments
            .Where(appointment =>
                appointment.TenantId == tenantId &&
                appointment.StaffId == businessUser.Id)
            .ToListAsync();
        foreach (var appointment in appointments)
            appointment.StaffId = null;

        var currentUserId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        Guid? performedByUserId = null;
        if (Guid.TryParse(currentUserId, out var parsedUserId))
            performedByUserId = parsedUserId;

        var currentUser = performedByUserId.HasValue
            ? await _context.Users.IgnoreQueryFilters()
                .FirstOrDefaultAsync(candidate => candidate.Id == performedByUserId.Value)
            : null;
        var performedByLabel = currentUser != null
            ? $"{currentUser.Role} - {currentUser.FullName}"
            : "Admin";

        _context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = performedByUserId,
            EntityName = businessUser.Role,
            ActionType = "staff_deleted",
            EntityId = userId.ToString(),
            NewValues = user.FullName ?? user.Email,
            PerformedBy = performedByLabel,
            CreatedAt = DateTime.UtcNow
        });

        _context.BusinessUsers.Remove(businessUser);
        await _context.SaveChangesAsync();

        return NoContent();
    }
}