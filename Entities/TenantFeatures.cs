namespace Clienta.Api.Entities;

public class TenantFeatures : ITenantEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }

    public bool ReportsEnabled { get; set; } = false;
    public bool InvoicesEnabled { get; set; } = false;
    public bool QuotesEnabled { get; set; } = false;
    public bool PrescriptionsEnabled { get; set; } = false;
    public bool DrugsEnabled { get; set; } = false;
    public bool BeforeAfterPhotosEnabled { get; set; } = false;
    public bool VisitSummariesEnabled { get; set; } = false;
    public bool TeamChatEnabled { get; set; } = false;
    public bool QueueDisplayEnabled { get; set; } = false;

    // Feature Settings
    public bool WhatsAppEnabled { get; set; } = false;
    public bool NotDocumentedEnabled { get; set; } = true;
    public bool MedicalImagingEnabled { get; set; } = false;
    public bool AttendanceEnabled { get; set; } = false;

    // PM (Project Management) foundation - Phase 1A. Tenant-wide, defaults to false for all tenants.
    public bool PmEnabled { get; set; } = false;

    public virtual Tenant Tenant { get; set; } = default!;
}