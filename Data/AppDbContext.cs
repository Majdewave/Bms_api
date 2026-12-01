// ...existing code...
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Clienta.Api.Entities;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Clienta.Api.Services.WhatsApp;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Clienta.Api.Data;

public class AppDbContext : DbContext
{
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<AppDbContext> _logger;

    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ITenantContext tenantContext,
        ILogger<AppDbContext>? logger = null)
        : base(options)
    {
        _tenantContext = tenantContext;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AppDbContext>.Instance;
}

    public DbSet<User> Users => Set<User>();
    public DbSet<BusinessUserPermission> BusinessUserPermissions => Set<BusinessUserPermission>();
    public DbSet<PlatformUser> PlatformUsers => Set<PlatformUser>();
    public DbSet<PlatformSettings> PlatformSettings => Set<PlatformSettings>();
    public DbSet<CommercialPlanConfiguration> CommercialPlanConfigurations => Set<CommercialPlanConfiguration>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserPermission> UserPermissions => Set<UserPermission>();
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<BusinessUser> BusinessUsers => Set<BusinessUser>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<DepartmentFeature> DepartmentFeatures => Set<DepartmentFeature>();
    public DbSet<StaffDepartment> StaffDepartments => Set<StaffDepartment>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<ClientFile> ClientFiles => Set<ClientFile>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<UserToken> UserTokens => Set<UserToken>();
    public DbSet<PendingTenantRegistration> PendingTenantRegistrations => Set<PendingTenantRegistration>();
    public DbSet<ProcessedStripeEvent> ProcessedStripeEvents => Set<ProcessedStripeEvent>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<TenantFeatures> TenantFeatures => Set<TenantFeatures>();
    public DbSet<QueueDisplaySettings> QueueDisplaySettings => Set<QueueDisplaySettings>();
    public DbSet<QueueDisplayAdvertisementImage> QueueDisplayAdvertisementImages => Set<QueueDisplayAdvertisementImage>();
    public DbSet<Invoice> Invoices { get; set; } = null!;
    public DbSet<InvoiceLineItem> InvoiceLineItems { get; set; } = null!;
    public DbSet<Quote> Quotes { get; set; } = null!;
    public DbSet<QuoteLineItem> QuoteLineItems { get; set; } = null!;
    public DbSet<Prescription> Prescriptions { get; set; } = null!;
    public DbSet<ClientConsent> ClientConsents { get; set; } = null!;
    public DbSet<ClientTreatmentPhoto> ClientTreatmentPhotos { get; set; } = null!;
    public DbSet<ConsentTemplate> ConsentTemplates { get; set; } = null!;
    public DbSet<Drug> Drugs { get; set; } = null!;
    public DbSet<Business> Businesses { get; set; } = null!;
    // Removed Staffs DbSet
    public DbSet<VisitSummary> VisitSummaries { get; set; } = null!;
    public DbSet<TenantIntegration> TenantIntegrations { get; set; } = null!;
    public DbSet<ExternalAccountingDocument> ExternalAccountingDocuments { get; set; } = null!;
    public DbSet<ExternalAccountingOperation> ExternalAccountingOperations => Set<ExternalAccountingOperation>();
    public DbSet<WhatsAppSettings> WhatsAppSettings { get; set; } = null!;
    public DbSet<WhatsAppTemplate> WhatsAppTemplates { get; set; } = null!;
    public DbSet<WhatsAppMessage> WhatsAppMessages { get; set; } = null!;
    public DbSet<WhatsAppOAuthState> WhatsAppOAuthStates { get; set; } = null!;
    public DbSet<ImagingOrder> ImagingOrders { get; set; } = null!;
    public DbSet<ImagingOrderDocument> ImagingOrderDocuments { get; set; } = null!;
    public DbSet<ImagingStudy> ImagingStudies { get; set; } = null!;
    public DbSet<ImagingSeries> ImagingSeries { get; set; } = null!;
    public DbSet<ImagingInstance> ImagingInstances { get; set; } = null!;
    public DbSet<ImagingAnnotation> ImagingAnnotations { get; set; } = null!;
    public DbSet<ImagingGatewayCredential> ImagingGatewayCredentials { get; set; } = null!;
    public DbSet<InterpretationRequest> InterpretationRequests { get; set; } = null!;
    public DbSet<InterpretationReport> InterpretationReports { get; set; } = null!;
    public DbSet<InterpretationReportTemplate> InterpretationReportTemplates { get; set; } = null!;
    public DbSet<InterpretationReportDocument> InterpretationReportDocuments { get; set; } = null!;
    public DbSet<StaffWorkSession> StaffWorkSessions => Set<StaffWorkSession>();
    public DbSet<InterpreterRate> InterpreterRates => Set<InterpreterRate>();
    public DbSet<InterpreterWorkItem> InterpreterWorkItems => Set<InterpreterWorkItem>();
    public DbSet<TechnicianRate> TechnicianRates => Set<TechnicianRate>();
    public DbSet<TechnicianWorkItem> TechnicianWorkItems => Set<TechnicianWorkItem>();
    public DbSet<TechnicianPayrollConfiguration> TechnicianPayrollConfigurations => Set<TechnicianPayrollConfiguration>();
    public DbSet<StaffPayrollConfiguration> StaffPayrollConfigurations => Set<StaffPayrollConfiguration>();

    // PM (Project Management) foundation - Phase 1A.
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ClientContact> ClientContacts => Set<ClientContact>();
    public DbSet<BillingMilestone> BillingMilestones => Set<BillingMilestone>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentConfirmationRequest> PaymentConfirmationRequests => Set<PaymentConfirmationRequest>();
    public DbSet<PaymentConfirmationProof> PaymentConfirmationProofs => Set<PaymentConfirmationProof>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Appointment>()
            .HasOne(a => a.Staff)
            .WithMany()
            .HasForeignKey(a => a.StaffId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Appointment>()
            .HasOne(a => a.Department)
            .WithMany()
            .HasForeignKey(a => a.DepartmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<VisitSummary>()
            .HasOne(v => v.Appointment)
            .WithMany()
            .HasForeignKey(v => v.AppointmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<VisitSummary>()
            .HasIndex(v => v.AppointmentId);

        modelBuilder.Entity<Tenant>()
            .HasOne(t => t.OwnerUser)
            .WithMany()
            .HasForeignKey(t => t.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        var drugsComparer = new ValueComparer<List<string>>(
            (left, right) =>
                (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
            list => (list ?? new List<string>())
                .Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
            list => (list ?? new List<string>()).ToList());

        modelBuilder.Entity<Prescription>()
            .Property(p => p.Drugs)
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>()
            )
            .Metadata.SetValueComparer(drugsComparer);


        // Tenant isolation for Drugs
        modelBuilder.Entity<Drug>()
            .HasQueryFilter(d => _tenantContext.TenantId == Guid.Empty || d.TenantId == _tenantContext.TenantId);

        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<UserPermission>()
            .HasOne(p => p.User)
            .WithMany(u => u.Permissions)
            .HasForeignKey(p => p.UserId);

        modelBuilder.Entity<BusinessUser>()
            .HasIndex(businessUser => new { businessUser.UserId, businessUser.TenantId })
            .IsUnique();

        modelBuilder.Entity<BusinessUserPermission>()
            .HasOne(permission => permission.BusinessUser)
            .WithMany(businessUser => businessUser.Permissions)
            .HasForeignKey(permission => permission.BusinessUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<BusinessUserPermission>()
            .HasOne(permission => permission.Permission)
            .WithMany()
            .HasForeignKey(permission => permission.PermissionId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<BusinessUserPermission>()
            .HasIndex(permission => new { permission.BusinessUserId, permission.PermissionId })
            .IsUnique();

        modelBuilder.Entity<PlatformUser>()
            .Property(pu => pu.Role)
            .HasConversion<string>();

        modelBuilder.Entity<PlatformUser>()
            .HasIndex(pu => pu.Email)
            .IsUnique();

        modelBuilder.Entity<PlatformSettings>()
            .HasKey(settings => settings.Id);

        modelBuilder.ApplyConfiguration(new CommercialPlanConfigurationEntityConfiguration());

        // Global Tenant Filters (CRITICAL for shared database multi-tenancy)
        modelBuilder.Entity<User>()
            .HasQueryFilter(u => _tenantContext.TenantId == Guid.Empty || u.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Client>()
            .HasQueryFilter(c => _tenantContext.TenantId == Guid.Empty || c.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Department>()
            .HasQueryFilter(d => _tenantContext.TenantId == Guid.Empty || d.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<DepartmentFeature>()
            .HasQueryFilter(df => _tenantContext.TenantId == Guid.Empty || df.Department.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Service>()
            .HasQueryFilter(s => _tenantContext.TenantId == Guid.Empty || s.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<StaffDepartment>()
            .HasQueryFilter(sd => _tenantContext.TenantId == Guid.Empty || sd.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Appointment>()
            .HasQueryFilter(a => _tenantContext.TenantId == Guid.Empty || a.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingOrder>()
            .HasQueryFilter(io => _tenantContext.TenantId == Guid.Empty || io.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<TechnicianRate>()
            .HasQueryFilter(rate => _tenantContext.TenantId == Guid.Empty || rate.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<TechnicianWorkItem>()
            .HasQueryFilter(item => _tenantContext.TenantId == Guid.Empty || item.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasQueryFilter(document => _tenantContext.TenantId == Guid.Empty || document.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingStudy>()
            .HasQueryFilter(study => _tenantContext.TenantId == Guid.Empty || study.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingSeries>()
            .HasQueryFilter(series => _tenantContext.TenantId == Guid.Empty || series.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingInstance>()
            .HasQueryFilter(instance => _tenantContext.TenantId == Guid.Empty || instance.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingAnnotation>()
            .HasQueryFilter(annotation => _tenantContext.TenantId == Guid.Empty || annotation.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ImagingGatewayCredential>()
            .HasQueryFilter(c => _tenantContext.TenantId == Guid.Empty || c.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpretationRequest>()
            .HasQueryFilter(request => _tenantContext.TenantId == Guid.Empty || request.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpretationReport>()
            .HasQueryFilter(report => _tenantContext.TenantId == Guid.Empty || report.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .HasQueryFilter(template => _tenantContext.TenantId == Guid.Empty || template.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasQueryFilter(document => _tenantContext.TenantId == Guid.Empty || document.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<StaffWorkSession>()
            .HasQueryFilter(session => _tenantContext.TenantId == Guid.Empty || session.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .HasQueryFilter(configuration => _tenantContext.TenantId == Guid.Empty || configuration.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpreterRate>()
            .HasQueryFilter(rate => _tenantContext.TenantId == Guid.Empty || rate.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<InterpreterWorkItem>()
            .HasQueryFilter(item => _tenantContext.TenantId == Guid.Empty || item.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<StaffWorkSession>()
            .Property(session => session.CorrectionReason)
            .HasMaxLength(500);

        modelBuilder.Entity<StaffWorkSession>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(session => session.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffWorkSession>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffWorkSession>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(session => session.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffWorkSession>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(session => session.ClockOutByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffWorkSession>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(session => session.LastCorrectedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffWorkSession>()
            .HasIndex(session => new { session.TenantId, session.UserId, session.ClockInAt });

        modelBuilder.Entity<StaffWorkSession>()
            .HasIndex(session => new { session.TenantId, session.UserId })
            .IsUnique()
            .HasFilter("\"ClockOutAt\" IS NULL");

        modelBuilder.Entity<InterpreterRate>()
            .Property(rate => rate.Modality)
            .HasMaxLength(16);

        modelBuilder.Entity<InterpreterRate>()
            .Property(rate => rate.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<InterpreterRate>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(rate => rate.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpreterRate>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(rate => rate.InterpreterUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpreterRate>()
            .HasIndex(rate => new { rate.TenantId, rate.InterpreterUserId, rate.Modality })
            .IsUnique()
            .HasFilter("\"IsActive\" = TRUE");

        modelBuilder.Entity<InterpreterWorkItem>()
            .Property(item => item.OriginalModality)
            .HasMaxLength(16);

        modelBuilder.Entity<InterpreterWorkItem>()
            .Property(item => item.PayrollModality)
            .HasMaxLength(16);

        modelBuilder.Entity<InterpreterWorkItem>()
            .Property(item => item.AccessionNumber)
            .HasMaxLength(128);

        modelBuilder.Entity<InterpreterWorkItem>()
            .Property(item => item.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<InterpreterWorkItem>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(item => item.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpreterWorkItem>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(item => item.InterpreterUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpreterWorkItem>()
            .HasIndex(item => new { item.TenantId, item.InterpretationRequestId })
            .IsUnique();

        modelBuilder.Entity<InterpreterWorkItem>()
            .HasIndex(item => new { item.TenantId, item.InterpreterUserId, item.CompletedAt });

        modelBuilder.Entity<ImagingOrder>()
            .HasOne(order => order.PerformingTechnician)
            .WithMany()
            .HasForeignKey(order => order.PerformingTechnicianId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<TechnicianRate>()
            .Property(rate => rate.Modality)
            .HasMaxLength(16);

        modelBuilder.Entity<TechnicianRate>()
            .Property(rate => rate.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<TechnicianRate>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(rate => rate.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianRate>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(rate => rate.TechnicianUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianRate>()
            .HasIndex(rate => new { rate.TenantId, rate.TechnicianUserId, rate.Modality })
            .IsUnique()
            .HasFilter("\"IsActive\" = TRUE");

        modelBuilder.Entity<TechnicianWorkItem>()
            .Property(item => item.OriginalModality)
            .HasMaxLength(16);

        modelBuilder.Entity<TechnicianWorkItem>()
            .Property(item => item.PayrollModality)
            .HasMaxLength(16);

        modelBuilder.Entity<TechnicianWorkItem>()
            .Property(item => item.AccessionNumber)
            .HasMaxLength(128);

        modelBuilder.Entity<TechnicianWorkItem>()
            .Property(item => item.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<TechnicianWorkItem>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(item => item.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianWorkItem>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(item => item.TechnicianUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianWorkItem>()
            .HasIndex(item => new { item.TenantId, item.ImagingStudyId })
            .IsUnique();

        modelBuilder.Entity<TechnicianWorkItem>()
            .HasIndex(item => new { item.TenantId, item.TechnicianUserId, item.PerformedAt });

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .Property(configuration => configuration.PaymentMethod)
            .HasMaxLength(16);

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .Property(configuration => configuration.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(configuration => configuration.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(configuration => configuration.TechnicianUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(configuration => configuration.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TechnicianPayrollConfiguration>()
            .HasIndex(configuration => new
            {
                configuration.TenantId,
                configuration.TechnicianUserId,
                configuration.EffectiveAt
            })
            .IsUnique();

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .Property(configuration => configuration.Currency)
            .HasMaxLength(3);

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(configuration => configuration.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(configuration => configuration.StaffUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(configuration => configuration.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<StaffPayrollConfiguration>()
            .HasIndex(configuration => new
            {
                configuration.TenantId,
                configuration.StaffUserId,
                configuration.EffectiveAt
            })
            .IsUnique();

        modelBuilder.Entity<ImagingAnnotation>()
            .HasOne(a => a.ImagingInstance)
            .WithMany(i => i.Annotations)
            .HasForeignKey(a => a.ImagingInstanceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingAnnotation>()
            .HasOne(a => a.CreatedByUser)
            .WithMany()
            .HasForeignKey(a => a.CreatedByUserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ImagingAnnotation>()
            .HasOne(a => a.UpdatedByUser)
            .WithMany()
            .HasForeignKey(a => a.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ImagingAnnotation>()
            .HasIndex(a => new { a.TenantId, a.AnnotationUid })
            .IsUnique();

        modelBuilder.Entity<ImagingAnnotation>()
            .HasIndex(a => a.ImagingInstanceId);

        modelBuilder.Entity<ImagingAnnotation>()
            .HasIndex(a => new { a.TenantId, a.ImagingInstanceId, a.FrameNumber });

        modelBuilder.Entity<ImagingAnnotation>()
            .HasCheckConstraint("CK_ImagingAnnotations_FrameNumber_GreaterThanZero", "\"FrameNumber\" >= 1");

        modelBuilder.Entity<Note>()
            .HasQueryFilter(n => _tenantContext.TenantId == Guid.Empty || n.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ClientConsent>()
            .HasQueryFilter(c => _tenantContext.TenantId == Guid.Empty || c.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ClientTreatmentPhoto>()
            .HasQueryFilter(p => _tenantContext.TenantId == Guid.Empty || p.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ConsentTemplate>()
            .HasQueryFilter(t => _tenantContext.TenantId == Guid.Empty || t.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ClientFile>()
            .HasQueryFilter(f => _tenantContext.TenantId == Guid.Empty || f.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ClientFile>()
            .HasOne(f => f.Project)
            .WithMany()
            .HasForeignKey(f => f.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // Explicit so EF keeps the pre-existing single-column index alongside the composite one.
        modelBuilder.Entity<ClientFile>()
            .HasIndex(f => f.TenantId);

        modelBuilder.Entity<ClientFile>()
            .HasIndex(f => new { f.TenantId, f.ProjectId });

        modelBuilder.Entity<ClientFile>(e =>
        {
            e.HasOne<ExternalAccountingDocument>()
                .WithMany()
                .HasForeignKey(f => f.ExternalAccountingDocumentId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(f => new { f.TenantId, f.ExternalAccountingDocumentId })
                .IsUnique()
                .HasFilter("\"ExternalAccountingDocumentId\" IS NOT NULL")
                .HasDatabaseName("IX_ClientFiles_Tenant_ExternalAccountingDocument");
        });

        // PM (Project Management) foundation - Phase 1A.
        modelBuilder.Entity<Project>()
            .HasQueryFilter(p => _tenantContext.TenantId == Guid.Empty || p.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Project>()
            .HasOne(p => p.Client)
            .WithMany()
            .HasForeignKey(p => p.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Project>()
            .HasIndex(p => new { p.TenantId, p.ClientId });

        modelBuilder.Entity<Project>()
            .HasIndex(p => new { p.TenantId, p.Status });

        modelBuilder.Entity<ClientContact>()
            .HasQueryFilter(cc => _tenantContext.TenantId == Guid.Empty || cc.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<ClientContact>()
            .HasOne(cc => cc.Client)
            .WithMany()
            .HasForeignKey(cc => cc.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ClientContact>()
            .HasIndex(cc => new { cc.TenantId, cc.ClientId });

        modelBuilder.Entity<BillingMilestone>()
            .HasQueryFilter(m => _tenantContext.TenantId == Guid.Empty || m.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<BillingMilestone>()
            .HasOne(m => m.Project)
            .WithMany()
            .HasForeignKey(m => m.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<BillingMilestone>()
            .HasOne(m => m.Invoice)
            .WithMany()
            .HasForeignKey(m => m.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<BillingMilestone>()
            .HasIndex(m => new { m.TenantId, m.ProjectId, m.SortOrder });

        modelBuilder.Entity<BillingMilestone>()
            .HasIndex(m => new { m.TenantId, m.InvoiceId });

        modelBuilder.Entity<Payment>()
            .HasQueryFilter(payment => _tenantContext.TenantId == Guid.Empty || payment.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Payment>()
            .HasOne(payment => payment.Invoice)
            .WithMany()
            .HasForeignKey(payment => payment.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Payment>()
            .HasAlternateKey(payment => new { payment.TenantId, payment.InvoiceId, payment.Id })
            .HasName("AK_Payments_TenantId_InvoiceId_Id");

        modelBuilder.Entity<Payment>()
            .HasIndex(payment => new { payment.TenantId, payment.InvoiceId, payment.Status });

        modelBuilder.Entity<Payment>()
            .HasIndex(payment => new { payment.TenantId, payment.ClientId });

        modelBuilder.Entity<Payment>()
            .HasIndex(payment => new { payment.TenantId, payment.ProjectId });

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasQueryFilter(request => _tenantContext.TenantId == Guid.Empty || request.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<PaymentConfirmationProof>()
            .HasQueryFilter(proof => _tenantContext.TenantId == Guid.Empty || proof.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasOne(request => request.Tenant)
            .WithMany()
            .HasForeignKey(request => request.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasOne(request => request.Invoice)
            .WithMany()
            .HasForeignKey(request => request.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasOne(request => request.Client)
            .WithMany()
            .HasForeignKey(request => request.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasOne(request => request.Project)
            .WithMany()
            .HasForeignKey(request => request.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasOne(request => request.SubmittedPayment)
            .WithMany()
            .HasForeignKey(request => request.SubmittedPaymentId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasIndex(request => request.TokenHash)
            .IsUnique();

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasIndex(request => new { request.TenantId, request.InvoiceId });

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasIndex(request => new { request.TenantId, request.Status, request.ExpiresAt });

        modelBuilder.Entity<PaymentConfirmationRequest>()
            .HasIndex(request => request.SubmittedPaymentId)
            .HasFilter("\"SubmittedPaymentId\" IS NOT NULL")
            .IsUnique();

        modelBuilder.Entity<PaymentConfirmationProof>()
            .HasOne(proof => proof.Tenant)
            .WithMany()
            .HasForeignKey(proof => proof.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationProof>()
            .HasOne(proof => proof.PaymentConfirmationRequest)
            .WithOne(request => request.Proof)
            .HasForeignKey<PaymentConfirmationProof>(proof => proof.PaymentConfirmationRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PaymentConfirmationProof>()
            .HasIndex(proof => proof.PaymentConfirmationRequestId)
            .IsUnique();

        modelBuilder.Entity<PaymentConfirmationProof>()
            .HasIndex(proof => proof.TenantId);

        modelBuilder.Entity<Quote>()
            .HasQueryFilter(quote => _tenantContext.TenantId == Guid.Empty || quote.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Quote>()
            .HasOne<Project>()
            .WithMany()
            .HasForeignKey(q => q.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Quote>()
            .HasIndex(q => new { q.TenantId, q.ProjectId });

        modelBuilder.Entity<Invoice>()
            .HasQueryFilter(invoice => _tenantContext.TenantId == Guid.Empty || invoice.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Invoice>()
            .HasOne<Project>()
            .WithMany()
            .HasForeignKey(i => i.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Invoice>()
            .HasIndex(i => new { i.TenantId, i.ProjectId });

        modelBuilder.Entity<TenantFeatures>()
            .HasQueryFilter(tf => _tenantContext.TenantId == Guid.Empty || tf.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<QueueDisplaySettings>()
            .HasQueryFilter(qds => _tenantContext.TenantId == Guid.Empty || qds.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<QueueDisplayAdvertisementImage>()
            .HasQueryFilter(ad => _tenantContext.TenantId == Guid.Empty || ad.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<UserToken>()
            .HasQueryFilter(ut => _tenantContext.TenantId == Guid.Empty || ut.TenantId == _tenantContext.TenantId);

        // Tenant unique index on Subdomain
        modelBuilder.Entity<Tenant>()
            .HasIndex(t => t.Subdomain)
            .IsUnique();

        modelBuilder.Entity<Department>()
            .HasIndex(d => new { d.TenantId, d.Name })
            .IsUnique();

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasIndex(document => new { document.InterpretationRequestId, document.Version })
            .IsUnique();

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasOne(document => document.InterpretationRequest)
            .WithMany()
            .HasForeignKey(document => document.InterpretationRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasOne(document => document.InterpretationReport)
            .WithMany()
            .HasForeignKey(document => document.InterpretationReportId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasOne(document => document.Tenant)
            .WithMany()
            .HasForeignKey(document => document.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasOne(document => document.CreatedByUser)
            .WithMany()
            .HasForeignKey(document => document.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportDocument>()
            .HasOne(document => document.DeletedByUser)
            .WithMany()
            .HasForeignKey(document => document.DeletedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(request => request.SentToClientByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        var clientIdNumberIndexFilter = Database.IsSqlite()
            ? "\"IdNumber\" IS NOT NULL AND trim(\"IdNumber\") <> ''"
            : "\"IdNumber\" IS NOT NULL AND btrim(\"IdNumber\") <> ''";

        modelBuilder.Entity<Client>()
            .HasIndex(c => new { c.TenantId, c.IdNumber })
            .IsUnique()
            .HasFilter(clientIdNumberIndexFilter);

        modelBuilder.Entity<Department>()
            .HasOne(d => d.Tenant)
            .WithMany(t => t.Departments)
            .HasForeignKey(d => d.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DepartmentFeature>()
            .HasIndex(df => new { df.DepartmentId, df.FeatureKey })
            .IsUnique();

        modelBuilder.Entity<DepartmentFeature>()
            .HasOne(df => df.Department)
            .WithMany(d => d.Features)
            .HasForeignKey(df => df.DepartmentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Appointment>()
            .HasOne(a => a.Department)
            .WithMany()
            .HasForeignKey(a => a.DepartmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Service>()
            .HasOne(s => s.Department)
            .WithMany()
            .HasForeignKey(s => s.DepartmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<StaffDepartment>()
            .HasIndex(sd => new { sd.TenantId, sd.StaffId, sd.DepartmentId })
            .IsUnique();

        modelBuilder.Entity<StaffDepartment>()
            .HasOne(sd => sd.Tenant)
            .WithMany()
            .HasForeignKey(sd => sd.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StaffDepartment>()
            .HasOne(sd => sd.Staff)
            .WithMany(bu => bu.StaffDepartments)
            .HasForeignKey(sd => sd.StaffId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StaffDepartment>()
            .HasOne(sd => sd.Department)
            .WithMany(d => d.StaffDepartments)
            .HasForeignKey(sd => sd.DepartmentId)
            .OnDelete(DeleteBehavior.Cascade);

        // UserToken relationships and unique index for tenant isolation
        modelBuilder.Entity<UserToken>()
            .HasIndex(t => new { t.TenantId, t.TokenHash })
            .IsUnique();

        modelBuilder.Entity<UserToken>()
            .HasOne(ut => ut.Tenant)
            .WithMany()
            .HasForeignKey(ut => ut.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserToken>()
            .HasOne(ut => ut.User)
            .WithMany()
            .HasForeignKey(ut => ut.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TenantFeatures>()
            .HasIndex(tf => tf.TenantId)
            .IsUnique();

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.ReportsEnabled)
            .HasDefaultValue(true);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.InvoicesEnabled)
            .HasDefaultValue(true);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.QuotesEnabled)
            .HasDefaultValue(false);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.PrescriptionsEnabled)
            .HasDefaultValue(false);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.BeforeAfterPhotosEnabled)
            .HasDefaultValue(true);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.TeamChatEnabled)
            .HasDefaultValue(false);

        modelBuilder.Entity<TenantFeatures>()
            .Property(tf => tf.QueueDisplayEnabled)
            .HasDefaultValue(false);

        modelBuilder.Entity<QueueDisplaySettings>()
            .HasIndex(qds => qds.TenantId)
            .IsUnique();

        modelBuilder.Entity<QueueDisplaySettings>()
            .HasIndex(qds => qds.PublicToken)
            .IsUnique();

        modelBuilder.Entity<QueueDisplaySettings>()
            .Property(qds => qds.PrivacyMode)
            .HasDefaultValue(QueueDisplayPrivacyMode.FullName);

        modelBuilder.Entity<QueueDisplaySettings>()
            .Property(qds => qds.Theme)
            .HasDefaultValue(QueueDisplayTheme.Default);

        modelBuilder.Entity<QueueDisplaySettings>()
            .Property(qds => qds.AdvertisementType)
            .HasDefaultValue(QueueDisplayAdvertisementType.Image);

        modelBuilder.Entity<QueueDisplaySettings>()
            .HasOne(qds => qds.Tenant)
            .WithMany()
            .HasForeignKey(qds => qds.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<QueueDisplayAdvertisementImage>()
            .HasIndex(ad => new { ad.TenantId, ad.QueueDisplaySettingsId, ad.DisplayOrder });

        modelBuilder.Entity<QueueDisplayAdvertisementImage>()
            .HasOne(ad => ad.QueueDisplaySettings)
            .WithMany(qds => qds.AdvertisementImages)
            .HasForeignKey(ad => ad.QueueDisplaySettingsId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ClientTreatmentPhoto>()
            .HasOne(p => p.Client)
            .WithMany()
            .HasForeignKey(p => p.ClientId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TenantFeatures>()
            .HasOne(tf => tf.Tenant)
            .WithMany()
            .HasForeignKey(tf => tf.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        // Explicit FK configuration for Note
        modelBuilder.Entity<Note>()
            .HasOne(n => n.Tenant)
            .WithMany()
            .HasForeignKey(n => n.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProcessedStripeEvent>(entity =>
        {
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.ProcessedAt).IsRequired();
        });

        modelBuilder.Entity<Appointment>()
         .HasIndex(a => new { a.TenantId, a.Status, a.StartTime })
         .HasDatabaseName("IX_Appointments_Tenant_Status_StartTime");

        modelBuilder.Entity<ImagingOrder>()
            .HasOne(io => io.Tenant)
            .WithMany()
            .HasForeignKey(io => io.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingOrder>()
            .HasOne(io => io.Client)
            .WithMany()
            .HasForeignKey(io => io.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingOrder>()
            .HasOne(io => io.Appointment)
            .WithMany()
            .HasForeignKey(io => io.AppointmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ImagingOrder>()
            .HasOne(io => io.Service)
            .WithMany()
            .HasForeignKey(io => io.ServiceId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ImagingOrder>()
            .HasIndex(io => io.AccessionNumber)
            .IsUnique();

        modelBuilder.Entity<ImagingOrder>()
            .HasIndex(io => io.AppointmentId)
            .IsUnique();

        modelBuilder.Entity<ImagingOrder>()
            .HasIndex(io => new { io.TenantId, io.Status, io.ScheduledStartTime });

        modelBuilder.Entity<ImagingOrder>()
            .HasIndex(io => new { io.TenantId, io.ClientId, io.CreatedAt });

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasOne(document => document.Tenant)
            .WithMany()
            .HasForeignKey(document => document.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasOne(document => document.Client)
            .WithMany()
            .HasForeignKey(document => document.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasOne(document => document.ImagingOrder)
            .WithMany(order => order.Documents)
            .HasForeignKey(document => document.ImagingOrderId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasOne(document => document.UploadedByUser)
            .WithMany()
            .HasForeignKey(document => document.UploadedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasOne(document => document.DeletedByUser)
            .WithMany()
            .HasForeignKey(document => document.DeletedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingOrderDocument>()
            .HasIndex(document => new { document.ImagingOrderId, document.DocumentType })
            .HasFilter("\"DocumentType\" = 'Referral' AND \"IsDeleted\" = FALSE")
            .IsUnique();

        modelBuilder.Entity<ImagingStudy>()
            .HasOne(study => study.Tenant)
            .WithMany()
            .HasForeignKey(study => study.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingStudy>()
            .HasOne(study => study.Client)
            .WithMany()
            .HasForeignKey(study => study.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingStudy>()
            .HasOne(study => study.ImagingOrder)
            .WithMany()
            .HasForeignKey(study => study.ImagingOrderId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.StudyInstanceUID)
            .HasMaxLength(64);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.AccessionNumber)
            .HasMaxLength(32);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.Modality)
            .HasMaxLength(16);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.Status)
            .HasMaxLength(32);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.StorageStatus)
            .HasMaxLength(32);

        modelBuilder.Entity<ImagingStudy>()
            .Property(study => study.LocalStoragePath)
            .HasMaxLength(1024);

        modelBuilder.Entity<ImagingStudy>()
            .HasIndex(study => new { study.TenantId, study.StudyInstanceUID })
            .IsUnique();

        modelBuilder.Entity<ImagingStudy>()
            .HasIndex(study => new { study.TenantId, study.ClientId, study.ReceivedAt });

        modelBuilder.Entity<ImagingStudy>()
            .HasIndex(study => new { study.TenantId, study.AccessionNumber });

        modelBuilder.Entity<InterpretationReport>()
            .HasOne(report => report.Tenant)
            .WithMany()
            .HasForeignKey(report => report.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReport>()
            .HasOne(report => report.InterpretationRequest)
            .WithOne()
            .HasForeignKey<InterpretationReport>(report => report.InterpretationRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReport>()
            .HasIndex(report => report.InterpretationRequestId)
            .IsUnique();

        modelBuilder.Entity<InterpretationReport>()
            .HasIndex(report => new { report.TenantId, report.UpdatedAt });

        modelBuilder.Entity<InterpretationReport>()
            .Property(report => report.ContentFormat)
            .HasConversion<string>()
            .HasMaxLength(16)
            .HasDefaultValue(InterpretationContentFormat.PlainText);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .Property(template => template.Name)
            .HasMaxLength(120);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .Property(template => template.Modality)
            .HasMaxLength(16);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .Property(template => template.ContentFormat)
            .HasConversion<string>()
            .HasMaxLength(16)
            .HasDefaultValue(InterpretationContentFormat.PlainText);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .HasOne(template => template.Tenant)
            .WithMany()
            .HasForeignKey(template => template.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .HasOne(template => template.InterpreterUser)
            .WithMany()
            .HasForeignKey(template => template.InterpreterUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationReportTemplate>()
            .HasIndex(template => new { template.TenantId, template.InterpreterUserId, template.IsActive });

        modelBuilder.Entity<InterpretationReportTemplate>()
            .HasIndex(template => new { template.TenantId, template.InterpreterUserId, template.Modality, template.IsActive });

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne(request => request.Tenant)
            .WithMany()
            .HasForeignKey(request => request.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne(request => request.ImagingOrder)
            .WithMany()
            .HasForeignKey(request => request.ImagingOrderId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne(request => request.ImagingStudy)
            .WithMany()
            .HasForeignKey(request => request.ImagingStudyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne(request => request.AssignedInterpreter)
            .WithMany()
            .HasForeignKey(request => request.AssignedInterpreterId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasOne(request => request.RequestedByUser)
            .WithMany()
            .HasForeignKey(request => request.RequestedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<InterpretationRequest>()
            .HasIndex(request => request.ImagingOrderId)
            .IsUnique();

        modelBuilder.Entity<InterpretationRequest>()
            .HasIndex(request => new { request.TenantId, request.Status, request.RequestedAt });

        modelBuilder.Entity<ImagingSeries>()
            .HasOne(series => series.Tenant)
            .WithMany()
            .HasForeignKey(series => series.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingSeries>()
            .HasOne(series => series.ImagingStudy)
            .WithMany()
            .HasForeignKey(series => series.ImagingStudyId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingSeries>()
            .Property(series => series.SeriesInstanceUID)
            .HasMaxLength(64);

        modelBuilder.Entity<ImagingSeries>()
            .Property(series => series.Modality)
            .HasMaxLength(16);

        modelBuilder.Entity<ImagingSeries>()
            .Property(series => series.SeriesDescription)
            .HasMaxLength(256);

        modelBuilder.Entity<ImagingSeries>()
            .HasIndex(series => new { series.TenantId, series.SeriesInstanceUID })
            .IsUnique();

        modelBuilder.Entity<ImagingSeries>()
            .HasIndex(series => series.ImagingStudyId);

        modelBuilder.Entity<ImagingInstance>()
            .HasOne(instance => instance.Tenant)
            .WithMany()
            .HasForeignKey(instance => instance.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingInstance>()
            .HasOne(instance => instance.ImagingStudy)
            .WithMany()
            .HasForeignKey(instance => instance.ImagingStudyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ImagingInstance>()
            .HasOne(instance => instance.ImagingSeries)
            .WithMany()
            .HasForeignKey(instance => instance.ImagingSeriesId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.SOPInstanceUID)
            .HasMaxLength(64);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.SOPClassUID)
            .HasMaxLength(64);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.LocalFilePath)
            .HasMaxLength(1024);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.StorageStatus)
            .HasMaxLength(32);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.S3Bucket)
            .HasMaxLength(256);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.S3Key)
            .HasMaxLength(2048);

        modelBuilder.Entity<ImagingInstance>()
            .Property(instance => instance.S3ETag)
            .HasMaxLength(256);

        modelBuilder.Entity<ImagingInstance>()
            .HasIndex(instance => new { instance.TenantId, instance.SOPInstanceUID })
            .IsUnique();

        modelBuilder.Entity<ImagingInstance>()
            .HasIndex(instance => instance.ImagingSeriesId);

        modelBuilder.Entity<ImagingInstance>()
            .HasIndex(instance => instance.ImagingStudyId);

        modelBuilder.Entity<ImagingGatewayCredential>()
            .HasOne(c => c.Tenant)
            .WithMany()
            .HasForeignKey(c => c.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ImagingGatewayCredential>()
            .HasIndex(c => c.KeyId)
            .IsUnique();

        modelBuilder.Entity<Appointment>()
            .Property(a => a.AppointmentDate)
            .HasColumnType("date");

        modelBuilder.Entity<Appointment>()
            .HasIndex(a => new { a.TenantId, a.AppointmentDate, a.QueueNumber })
            .HasDatabaseName("IX_Appointments_Tenant_AppointmentDate_Status_QueueNumber")
            .HasFilter("\"QueueNumber\" IS NOT NULL AND \"Status\" IN ('Scheduled','Waiting','InProgress')")
            .IsUnique();

        modelBuilder.Entity<ClientConsent>()
            .HasIndex(c => c.AppointmentId)
            .HasDatabaseName("IX_ClientConsents_AppointmentId");

        modelBuilder.Entity<Invoice>()
            .HasQueryFilter(invoice => _tenantContext.TenantId == Guid.Empty || invoice.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Invoice>()
            .HasIndex(invoice => new { invoice.TenantId, invoice.InvoiceNumber })
            .IsUnique();

        modelBuilder.Entity<Invoice>()
            .HasMany(i => i.LineItems)
            .WithOne()
            .HasForeignKey(li => li.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Quote>()
            .HasQueryFilter(quote => _tenantContext.TenantId == Guid.Empty || quote.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<Quote>()
            .HasIndex(quote => new { quote.TenantId, quote.QuoteNumber })
            .IsUnique();

        modelBuilder.Entity<Quote>()
            .HasMany(q => q.LineItems)
            .WithOne()
            .HasForeignKey(li => li.QuoteId)
            .OnDelete(DeleteBehavior.Cascade);

        var whatsAppAccessTokenConverter = new ValueConverter<string?, string?>(
            value => WhatsAppTokenProtector.Encrypt(value),
            value => WhatsAppTokenProtector.Decrypt(value));

        modelBuilder.Entity<WhatsAppSettings>()
            .Property(s => s.AccessToken)
            .HasConversion(whatsAppAccessTokenConverter);

        modelBuilder.Entity<WhatsAppSettings>()
            .HasIndex(s => s.TenantId)
            .IsUnique();

        modelBuilder.Entity<WhatsAppSettings>()
            .HasIndex(s => new { s.ConnectionStatus, s.TokenExpiresAt });

        modelBuilder.Entity<WhatsAppTemplate>()
            .HasIndex(t => new { t.TenantId, t.MetaTemplateName })
            .IsUnique();

        modelBuilder.Entity<WhatsAppMessage>()
            .HasIndex(m => new { m.TenantId, m.CreatedAt });

        modelBuilder.Entity<WhatsAppOAuthState>()
            .HasIndex(s => new { s.TenantId, s.NonceHash })
            .IsUnique();

        modelBuilder.Entity<WhatsAppOAuthState>()
            .HasIndex(s => new { s.TenantId, s.ExpiresAt });

        modelBuilder.Entity<WhatsAppOAuthState>()
            .HasIndex(s => new { s.TenantId, s.UsedAt });

        modelBuilder.Entity<TenantIntegration>(e =>
        {
            e.Property(i => i.Provider).HasConversion<string>().HasMaxLength(30);
            e.Property(i => i.ConnectionStatus).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(i => new { i.TenantId, i.Provider }).IsUnique();
            e.HasQueryFilter(i => _tenantContext.TenantId == Guid.Empty || i.TenantId == _tenantContext.TenantId);
        });

        modelBuilder.Entity<ExternalAccountingDocument>(e =>
        {
            e.Property(x => x.Provider).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(40);
            e.Property(x => x.DeliveryChannel).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.DeliveryStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ArchiveStatus).HasConversion<string>().HasMaxLength(20);
            e.ToTable(table => table.HasCheckConstraint(
                "CK_ExternalAccountingDocuments_PurposePayment",
                "(\"DocumentType\" = 'Invoice' AND \"PaymentId\" IS NULL) OR (\"DocumentType\" IN ('Receipt', 'CombinedInvoiceReceipt') AND \"PaymentId\" IS NOT NULL)"));
            e.HasOne<Payment>()
                .WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InvoiceId, x.PaymentId })
                .HasPrincipalKey(payment => new { payment.TenantId, payment.InvoiceId, payment.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.TenantId, x.InvoiceId, x.PaymentId })
                .HasDatabaseName("IX_ExternalAccountingDocuments_TenantId_InvoiceId_PaymentId");
            e.HasIndex(x => new { x.TenantId, x.Provider, x.InvoiceId })
                .IsUnique()
                .HasFilter("\"DocumentType\" IN ('Invoice', 'CombinedInvoiceReceipt')")
                .HasDatabaseName("IX_ExternalAccountingDocuments_InvoicePurpose");
            e.HasIndex(x => new { x.TenantId, x.Provider, x.PaymentId, x.DocumentType })
                .IsUnique()
                .HasFilter("\"PaymentId\" IS NOT NULL AND \"DocumentType\" = 'Receipt'")
                .HasDatabaseName("IX_ExternalAccountingDocuments_PaymentPurpose");
            e.HasIndex(x => new { x.TenantId, x.Provider, x.RequestReference }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.Provider, x.ExternalDocumentId })
                .IsUnique()
                .HasFilter("\"ExternalDocumentId\" IS NOT NULL");
            e.HasQueryFilter(x => _tenantContext.TenantId == Guid.Empty || x.TenantId == _tenantContext.TenantId);
        });

        modelBuilder.Entity<ExternalAccountingOperation>(e =>
        {
            e.Property(x => x.Provider).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(40);
            e.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.DeliveryChannel).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ExternalDocumentId).HasMaxLength(100);
            e.HasOne<Payment>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.InvoiceId, x.PaymentId })
                .HasPrincipalKey(payment => new { payment.TenantId, payment.InvoiceId, payment.Id })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.TenantId, x.Provider, x.IdempotencyKey }).IsUnique()
                .HasDatabaseName("IX_ExternalAccountingOperations_Tenant_Provider_IdempotencyKey");
            e.HasIndex(x => new { x.TenantId, x.Provider, x.RequestReference }).IsUnique()
                .HasDatabaseName("IX_ExternalAccountingOperations_Tenant_Provider_RequestReference");
            e.HasIndex(x => new { x.TenantId, x.InvoiceId, x.Status });
            e.HasQueryFilter(x => _tenantContext.TenantId == Guid.Empty || x.TenantId == _tenantContext.TenantId);
        });

        modelBuilder.Entity<WhatsAppSettings>()
            .HasQueryFilter(s => _tenantContext.TenantId == Guid.Empty || s.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<WhatsAppTemplate>()
            .HasQueryFilter(t => _tenantContext.TenantId == Guid.Empty || t.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<WhatsAppMessage>()
            .HasQueryFilter(m => _tenantContext.TenantId == Guid.Empty || m.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<WhatsAppOAuthState>()
            .HasQueryFilter(s => _tenantContext.TenantId == Guid.Empty || s.TenantId == _tenantContext.TenantId);

        modelBuilder.Entity<AuditLog>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Drug>().HasData(
            new Drug
            {
                Id = new Guid("a1000000-0000-0000-0000-000000000001"),
                Name = "BORIC ACID",
                Dosage = "600 MG",
                TenantId = new Guid("40aff269-58db-4d97-b391-ccbb701cd458"), // 🔥 חובה
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new Drug
            {
                Id = new Guid("a1000000-0000-0000-0000-000000000002"),
                Name = "Ibuprofen",
                Dosage = "200mg",
                TenantId = new Guid("40aff269-58db-4d97-b391-ccbb701cd458"),
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new Drug
            {
                Id = new Guid("a1000000-0000-0000-0000-000000000003"),
                Name = "Amoxicillin",
                Dosage = "500mg",
                TenantId = new Guid("40aff269-58db-4d97-b391-ccbb701cd458"),
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new Drug
            {
                Id = new Guid("a1000000-0000-0000-0000-000000000004"),
                Name = "Paracetamol",
                Dosage = "500mg",
                TenantId = new Guid("40aff269-58db-4d97-b391-ccbb701cd458"),
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        );

        modelBuilder.Entity<User>()
            .HasIndex(u => new { u.Email, u.TenantId })
            .IsUnique();

        modelBuilder.Entity<User>()
            .HasIndex(u => u.NormalizedEmail)
            .IsUnique()
            .HasFilter("\"NormalizedEmail\" IS NOT NULL");
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsyncWithPaymentLinkValidationAsync(true, cancellationToken);

    public override int SaveChanges()
    {
        NormalizeUserEmails();
        ValidateExternalAccountingPaymentLinks();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        NormalizeUserEmails();
        ValidateExternalAccountingPaymentLinks();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        return SaveChangesAsyncWithPaymentLinkValidationAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private async Task<int> SaveChangesAsyncWithPaymentLinkValidationAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        await NormalizeUserEmailsAsync(cancellationToken);
        ApplyTenantId();
        SynchronizeDerivedAppointmentDate();
        await ValidateExternalAccountingPaymentLinksAsync(cancellationToken);
        var auditEntries = new List<AuditLog>();

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is AuditLog || entry.State is EntityState.Detached or EntityState.Unchanged)
                continue;

            var audit = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId,
                UserId = _tenantContext.UserId == Guid.Empty ? null : _tenantContext.UserId,
                EntityName = entry.Entity.GetType().Name,
                EntityId = entry.Properties.FirstOrDefault(property => property.Metadata.IsPrimaryKey())?.CurrentValue?.ToString() ?? "",
                ActionType = entry.State.ToString(),
                CreatedAt = DateTime.UtcNow
            };

            if (entry.State == EntityState.Modified)
            {
                var oldValues = new Dictionary<string, object?>();
                var newValues = new Dictionary<string, object?>();
                foreach (var property in entry.Properties.Where(property => property.IsModified))
                {
                    oldValues[property.Metadata.Name] = property.OriginalValue;
                    newValues[property.Metadata.Name] = property.CurrentValue;
                }
                audit.OldValues = JsonSerializer.Serialize(oldValues);
                audit.NewValues = JsonSerializer.Serialize(newValues);
            }
            else if (entry.State == EntityState.Added)
            {
                audit.NewValues = JsonSerializer.Serialize(entry.CurrentValues.ToObject());
            }
            else if (entry.State == EntityState.Deleted)
            {
                audit.OldValues = JsonSerializer.Serialize(entry.OriginalValues.ToObject());
            }
            auditEntries.Add(audit);
        }

        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        return result;
    }

    private void NormalizeUserEmails()
    {
        var emailsBeingSaved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ChangeTracker.Entries<User>())
        {
            if (entry.State != EntityState.Added &&
                (entry.State != EntityState.Modified || !entry.Property(user => user.Email).IsModified))
            {
                continue;
            }

            var email = entry.Entity.Email.Trim();
            var normalizedEmail = email.Length == 0 ? null : email.ToUpperInvariant();
            if (normalizedEmail == null)
            {
                entry.Entity.NormalizedEmail = null;
                continue;
            }

            if (!emailsBeingSaved.Add(normalizedEmail) || UserEmailExists(normalizedEmail, entry.Entity.Id))
                throw new InvalidOperationException("A user with this normalized email already exists.");

            entry.Entity.NormalizedEmail = normalizedEmail;
        }
    }

    private async Task NormalizeUserEmailsAsync(CancellationToken cancellationToken)
    {
        var emailsBeingSaved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ChangeTracker.Entries<User>())
        {
            if (entry.State != EntityState.Added &&
                (entry.State != EntityState.Modified || !entry.Property(user => user.Email).IsModified))
            {
                continue;
            }

            var email = entry.Entity.Email.Trim();
            var normalizedEmail = email.Length == 0 ? null : email.ToUpperInvariant();
            if (normalizedEmail == null)
            {
                entry.Entity.NormalizedEmail = null;
                continue;
            }

            if (!emailsBeingSaved.Add(normalizedEmail) ||
                await UserEmailExistsAsync(normalizedEmail, entry.Entity.Id, cancellationToken))
            {
                throw new InvalidOperationException("A user with this normalized email already exists.");
            }

            entry.Entity.NormalizedEmail = normalizedEmail;
        }
    }

    private bool UserEmailExists(string normalizedEmail, Guid excludedUserId) =>
        Users.IgnoreQueryFilters().Any(user =>
            user.Id != excludedUserId &&
            (user.NormalizedEmail == normalizedEmail ||
             user.Email.Trim().ToUpper() == normalizedEmail));

    private Task<bool> UserEmailExistsAsync(
        string normalizedEmail,
        Guid excludedUserId,
        CancellationToken cancellationToken) =>
        Users.IgnoreQueryFilters().AnyAsync(user =>
            user.Id != excludedUserId &&
            (user.NormalizedEmail == normalizedEmail ||
             user.Email.Trim().ToUpper() == normalizedEmail),
            cancellationToken);

    private void ValidateExternalAccountingPaymentLinks()
    {
        foreach (var entry in ChangeTracker.Entries<ExternalAccountingDocument>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.PaymentId.HasValue))
        {
            var document = entry.Entity;
            var paymentId = document.PaymentId!.Value;
            var trackedPayment = ChangeTracker.Entries<Payment>().FirstOrDefault(payment => payment.Entity.Id == paymentId);
            var isValid = trackedPayment is not null
                ? trackedPayment.State != EntityState.Deleted
                    && trackedPayment.Entity.TenantId == document.TenantId
                    && trackedPayment.Entity.InvoiceId == document.InvoiceId
                : Payments.IgnoreQueryFilters().Any(payment => payment.Id == paymentId
                    && payment.TenantId == document.TenantId
                    && payment.InvoiceId == document.InvoiceId);

            if (!isValid)
                throw new InvalidOperationException("An external accounting document payment must belong to the same tenant and invoice.");
        }
    }

    private async Task ValidateExternalAccountingPaymentLinksAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in ChangeTracker.Entries<ExternalAccountingDocument>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified && entry.Entity.PaymentId.HasValue))
        {
            var document = entry.Entity;
            var paymentId = document.PaymentId!.Value;
            var trackedPayment = ChangeTracker.Entries<Payment>().FirstOrDefault(payment => payment.Entity.Id == paymentId);
            var isValid = trackedPayment is not null
                ? trackedPayment.State != EntityState.Deleted
                    && trackedPayment.Entity.TenantId == document.TenantId
                    && trackedPayment.Entity.InvoiceId == document.InvoiceId
                : await Payments.IgnoreQueryFilters().AnyAsync(payment => payment.Id == paymentId
                    && payment.TenantId == document.TenantId
                    && payment.InvoiceId == document.InvoiceId, cancellationToken);

            if (!isValid)
                throw new InvalidOperationException("An external accounting document payment must belong to the same tenant and invoice.");
        }
    }

    private void ApplyTenantId()
    {
        var tenantId = _tenantContext.TenantId;

        if (tenantId == Guid.Empty)
        {
            return;
        }

        var entries = ChangeTracker
            .Entries<ITenantEntity>()
            .Where(e => e.State == EntityState.Added && e.Entity.TenantId == Guid.Empty);

        foreach (var entry in entries)
        {
            if (entry.Entity.TenantId == Guid.Empty)
            {
                entry.Entity.TenantId = tenantId;
            }
        }
    }

    private void SynchronizeDerivedAppointmentDate()
    {
        // AppointmentDate is a derived persistence field, never a client/business input.
        // Keep it self-healed from StartTime for every added/updated appointment.
        var appointmentEntries = ChangeTracker.Entries<Appointment>()
            .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified);

        foreach (var entry in appointmentEntries)
        {
            var normalizedStartTime = entry.Entity.StartTime.Kind switch
            {
                DateTimeKind.Utc => entry.Entity.StartTime,
                DateTimeKind.Local => entry.Entity.StartTime.ToUniversalTime(),
                _ => DateTime.SpecifyKind(entry.Entity.StartTime, DateTimeKind.Utc)
            };

            if (entry.Entity.StartTime != normalizedStartTime)
            {
                entry.Entity.StartTime = normalizedStartTime;
            }

            var derivedDate = new DateTime(
                normalizedStartTime.Year,
                normalizedStartTime.Month,
                normalizedStartTime.Day,
                0,
                0,
                0,
                DateTimeKind.Utc);

            if (entry.Entity.AppointmentDate != derivedDate)
            {
                entry.Entity.AppointmentDate = derivedDate;
            }
        }
    }
    }


