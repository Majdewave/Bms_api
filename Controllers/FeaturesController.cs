using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/features")]
[Authorize]
public class FeaturesController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly IFeatureService _featureService;
    private readonly ITenantContext _tenantContext;
    private readonly IUserDepartmentFeatureAccessService _userDepartmentFeatureAccessService;
    private readonly IPmAccessService _pmAccessService;
    private readonly IMedicalImagingEntitlementService _medicalImagingEntitlementService;
    private readonly IAttendanceEntitlementService _attendanceEntitlementService;

    public FeaturesController(
        AppDbContext context,
        IFeatureService featureService,
        ITenantContext tenantContext,
        IUserDepartmentFeatureAccessService userDepartmentFeatureAccessService,
        IPmAccessService pmAccessService,
        IMedicalImagingEntitlementService medicalImagingEntitlementService,
        IAttendanceEntitlementService attendanceEntitlementService)
    {
        _context = context;
        _featureService = featureService;
        _tenantContext = tenantContext;
        _userDepartmentFeatureAccessService = userDepartmentFeatureAccessService;
        _pmAccessService = pmAccessService;
        _medicalImagingEntitlementService = medicalImagingEntitlementService;
        _attendanceEntitlementService = attendanceEntitlementService;
    }

    // Read-only PM flag check for Phase 2 frontend routing. Deliberately separate from
    // Get()/Update() so the existing tenant feature save contract is never touched.
    [HttpGet("pm-status")]
    public async Task<IActionResult> GetPmStatus()
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Ok(new { pmEnabled = false });

        var pmEnabled = await _pmAccessService.IsPmEnabledAsync(_tenantContext.TenantId);
        return Ok(new { pmEnabled });
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var features = await _featureService.GetAsync();
        var medicalImagingEntitled = await _medicalImagingEntitlementService.IsEntitledAsync(_tenantContext.TenantId);
        var attendanceEntitled = await _attendanceEntitlementService.IsEntitledAsync(_tenantContext.TenantId);
        var dto = new UpdateTenantFeaturesRequest(
            features.ReportsEnabled,
            features.InvoicesEnabled,
            features.QuotesEnabled,
            features.PrescriptionsEnabled,
            features.DrugsEnabled,
            features.BeforeAfterPhotosEnabled,
            features.VisitSummariesEnabled,
            features.TeamChatEnabled,
            features.QueueDisplayEnabled,
            features.WhatsAppEnabled,
            features.NotDocumentedEnabled,
            medicalImagingEntitled && features.MedicalImagingEnabled,
            attendanceEntitled && features.AttendanceEnabled
        );
        return Ok(dto);
    }

    [HttpGet("medical-imaging-entitlement")]
    public async Task<IActionResult> GetMedicalImagingEntitlement(CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var entitled = await _medicalImagingEntitlementService
            .IsEntitledAsync(_tenantContext.TenantId, cancellationToken);
        return Ok(new { entitled });
    }

    [HttpGet("attendance-entitlement")]
    public async Task<IActionResult> GetAttendanceEntitlement(CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var entitled = await _attendanceEntitlementService
            .IsEntitledAsync(_tenantContext.TenantId, cancellationToken);
        return Ok(new { entitled });
    }

    [HttpGet("commercial-capabilities")]
    public async Task<IActionResult> GetCommercialCapabilities()
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var features = await _featureService.GetEffectiveAsync();
        return Ok(new UpdateTenantFeaturesRequest(
            features.ReportsEnabled,
            features.InvoicesEnabled,
            features.QuotesEnabled,
            features.PrescriptionsEnabled,
            features.DrugsEnabled,
            features.BeforeAfterPhotosEnabled,
            features.VisitSummariesEnabled,
            features.TeamChatEnabled,
            features.QueueDisplayEnabled,
            features.WhatsAppEnabled,
            features.NotDocumentedEnabled,
            features.MedicalImagingEnabled,
            features.AttendanceEnabled));
    }

    [HttpGet("effective")]
    public async Task<IActionResult> GetEffective()
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var effectiveFeatures = await _userDepartmentFeatureAccessService.GetCurrentUserEffectiveFeaturesAsync();
        return Ok(effectiveFeatures);
    }

    // Department-scoped check, distinct from the user-aggregate GET("effective") above.
    [HttpGet("effective/{featureKey}")]
    public async Task<IActionResult> GetEffectiveForFeature(string featureKey, [FromQuery] Guid? departmentId)
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var enabled = await _userDepartmentFeatureAccessService.IsFeatureEnabledAsync(departmentId, featureKey);
        return Ok(new { enabled });
    }

    [HttpPut]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(UpdateTenantFeaturesRequest request)
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved");

        var features = await _featureService.GetAsync();

        features.ReportsEnabled = request.ReportsEnabled;
        features.InvoicesEnabled = request.InvoicesEnabled;
        features.QuotesEnabled = request.QuotesEnabled;
        features.PrescriptionsEnabled = request.PrescriptionsEnabled;
        features.DrugsEnabled = request.DrugsEnabled;
        features.BeforeAfterPhotosEnabled = request.BeforeAfterPhotosEnabled;
        features.VisitSummariesEnabled = request.VisitSummariesEnabled;
        features.TeamChatEnabled = request.TeamChatEnabled;
        features.QueueDisplayEnabled = request.QueueDisplayEnabled;
        features.WhatsAppEnabled = request.WhatsAppEnabled;
        features.NotDocumentedEnabled = request.NotDocumentedEnabled;
        if (await _medicalImagingEntitlementService.IsEntitledAsync(_tenantContext.TenantId))
            features.MedicalImagingEnabled = request.MedicalImagingEnabled;
        if (request.AttendanceEnabled.HasValue &&
            await _attendanceEntitlementService.IsEntitledAsync(_tenantContext.TenantId))
        {
            features.AttendanceEnabled = request.AttendanceEnabled.Value;
        }

        await _context.SaveChangesAsync();

        return Ok(features);
    }
}
