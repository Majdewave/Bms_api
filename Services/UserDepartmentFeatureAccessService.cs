using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Services;

public interface IUserDepartmentFeatureAccessService
{
    Task<bool> IsFeatureEnabledAsync(Guid? departmentId, string featureKey);
    Task<bool> CanCurrentUserAccessFeatureAsync(string featureKey);
    Task<bool> CanUserAccessFeatureAsync(Guid tenantId, Guid userId, string featureKey);
    Task<EffectiveDepartmentFeaturesResponse> GetCurrentUserEffectiveFeaturesAsync();
}

public class UserDepartmentFeatureAccessService : IUserDepartmentFeatureAccessService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IDepartmentFeatureResolver _departmentFeatureResolver;
    private readonly IMedicalImagingEntitlementService _medicalImagingEntitlementService;
    private readonly IAttendanceEntitlementService _attendanceEntitlementService;

    private static readonly string[] FirstConsumerFeatureKeys =
    [
        "quotesEnabled",
        "prescriptionsEnabled",
        "drugsEnabled",
        "consentFormsEnabled",
        "visitSummariesEnabled",
        "beforeAfterPhotosEnabled",
        "teamChatEnabled",
        "whatsAppEnabled",
        "notDocumentedEnabled",
        "medicalImagingEnabled",
        "attendanceEnabled"
    ];

    public UserDepartmentFeatureAccessService(
        AppDbContext db,
        ITenantContext tenantContext,
        IDepartmentFeatureResolver departmentFeatureResolver,
        IMedicalImagingEntitlementService medicalImagingEntitlementService,
        IAttendanceEntitlementService attendanceEntitlementService)
    {
        _db = db;
        _tenantContext = tenantContext;
        _departmentFeatureResolver = departmentFeatureResolver;
        _medicalImagingEntitlementService = medicalImagingEntitlementService;
        _attendanceEntitlementService = attendanceEntitlementService;
    }

    public async Task<bool> CanCurrentUserAccessFeatureAsync(string featureKey)
    {
        return await IsFeatureEnabledAsync(null, featureKey);
    }

    public async Task<bool> IsFeatureEnabledAsync(Guid? departmentId, string featureKey)
    {
        var tenantId = _tenantContext.TenantId;
        var userId = _tenantContext.UserId;

        if (tenantId == Guid.Empty || userId is null || userId.Value == Guid.Empty)
        {
            return false;
        }

        if (IsMedicalImagingFeature(featureKey) &&
            !await _medicalImagingEntitlementService.IsEntitledAsync(tenantId))
        {
            return false;
        }
        if (IsAttendanceFeature(featureKey) &&
            !await _attendanceEntitlementService.IsEntitledAsync(tenantId))
        {
            return false;
        }

        if (departmentId.HasValue)
        {
            var departmentBelongsToTenant = await _db.Departments
                .AsNoTracking()
                .AnyAsync(d => d.Id == departmentId.Value && d.TenantId == tenantId);

            if (!departmentBelongsToTenant)
                return false;

            var user = await _db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userId.Value && u.TenantId == tenantId);

            var isAdmin = string.Equals(user?.Role, "Admin", StringComparison.OrdinalIgnoreCase);

            if (!isAdmin)
            {
                var assigned = await _db.StaffDepartments
                    .AsNoTracking()
                    .AnyAsync(sd => sd.TenantId == tenantId && sd.Staff.UserId == userId.Value && sd.DepartmentId == departmentId.Value);

                if (!assigned)
                    return false;
            }

            return await _departmentFeatureResolver.IsFeatureEnabledAsync(tenantId, departmentId.Value, featureKey);
        }

        return await CanUserAccessFeatureAsync(tenantId, userId.Value, featureKey);
    }

    public async Task<bool> CanUserAccessFeatureAsync(Guid tenantId, Guid userId, string featureKey)
    {
        if (tenantId == Guid.Empty || userId == Guid.Empty || string.IsNullOrWhiteSpace(featureKey))
        {
            return false;
        }

        if (IsMedicalImagingFeature(featureKey) &&
            !await _medicalImagingEntitlementService.IsEntitledAsync(tenantId))
        {
            return false;
        }
        if (IsAttendanceFeature(featureKey) &&
            !await _attendanceEntitlementService.IsEntitledAsync(tenantId))
        {
            return false;
        }

        var departmentIds = await _db.StaffDepartments
            .AsNoTracking()
            .Where(sd => sd.TenantId == tenantId && sd.Staff.UserId == userId)
            .Select(sd => sd.DepartmentId)
            .Distinct()
            .ToListAsync();

        if (departmentIds.Count == 0)
        {
            return await _departmentFeatureResolver.IsFeatureEnabledAsync(tenantId, null, featureKey);
        }

        foreach (var departmentId in departmentIds)
        {
            var isEnabled = await _departmentFeatureResolver.IsFeatureEnabledAsync(tenantId, departmentId, featureKey);
            if (isEnabled)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<EffectiveDepartmentFeaturesResponse> GetCurrentUserEffectiveFeaturesAsync()
    {
        var tenantId = _tenantContext.TenantId;
        var userId = _tenantContext.UserId;

        if (tenantId == Guid.Empty || userId is null || userId.Value == Guid.Empty)
        {
            return new EffectiveDepartmentFeaturesResponse(
                false,
                false,
                false,
                false,
                false,
                false,
                false,
                false,
                false,
                false,
                false
            );
        }

        var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in FirstConsumerFeatureKeys)
        {
            results[key] = await CanUserAccessFeatureAsync(tenantId, userId.Value, key);
        }

        return new EffectiveDepartmentFeaturesResponse(
            results["quotesEnabled"],
            results["prescriptionsEnabled"],
            results["drugsEnabled"],
            results["consentFormsEnabled"],
            results["visitSummariesEnabled"],
            results["beforeAfterPhotosEnabled"],
            results["teamChatEnabled"],
            results["whatsAppEnabled"],
            results["notDocumentedEnabled"],
            results["medicalImagingEnabled"],
            results["attendanceEnabled"]
        );
    }

    private static bool IsMedicalImagingFeature(string featureKey) =>
        string.Equals(featureKey.Trim(), "medicalImagingEnabled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(featureKey.Trim(), "medicalImaging", StringComparison.OrdinalIgnoreCase);

    private static bool IsAttendanceFeature(string featureKey) =>
        string.Equals(featureKey.Trim(), "attendanceEnabled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(featureKey.Trim(), "attendance", StringComparison.OrdinalIgnoreCase);
}