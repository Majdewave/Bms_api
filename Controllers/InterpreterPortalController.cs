using Amazon.S3;
using Amazon.S3.Model;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Text.Json;
using System.Security.Claims;

namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/interpreter/interpretation-requests")]
[Authorize]
public class InterpreterPortalController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly IAmazonS3 _s3Client;
    private readonly ILogger<InterpreterPortalController> _logger;
    private readonly IInterpretationPdfService _interpretationPdfService;
    private readonly IInterpreterWorkSummaryService _interpreterWorkSummaryService;
    private readonly IInterpreterViewerContextService? _interpreterViewerContextService;
    private readonly string _assetBucket;

    public InterpreterPortalController(
        AppDbContext context,
        ITenantContext tenant,
        IAmazonS3 s3Client,
        ILogger<InterpreterPortalController> logger,
        IConfiguration configuration,
        IInterpretationPdfService interpretationPdfService,
        IInterpreterWorkSummaryService interpreterWorkSummaryService,
        IInterpreterViewerContextService? interpreterViewerContextService = null)
    {
        _context = context;
        _tenant = tenant;
        _s3Client = s3Client;
        _logger = logger;
        _interpretationPdfService = interpretationPdfService;
        _interpreterWorkSummaryService = interpreterWorkSummaryService;
        _interpreterViewerContextService = interpreterViewerContextService;
        _assetBucket = configuration["AWS:BucketName"] ?? string.Empty;
    }

    [HttpGet("/api/interpreter/profile")]
    public async Task<IActionResult> GetProfile(CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var user = await FindCurrentInterpreterUserAsync(userId, track: false, cancellationToken);

        return user == null ? NotFound() : Ok(ToProfileDto(user));
    }

    [HttpPut("/api/interpreter/profile")]
    public async Task<IActionResult> UpdateProfile(
        UpdateInterpreterProfileRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var user = await FindCurrentInterpreterUserAsync(userId, track: true, cancellationToken);
        if (user == null)
            return NotFound();

        if (string.IsNullOrWhiteSpace(request.FullName))
            return BadRequest("Full name is required.");

        user.FullName = request.FullName.Trim();
        user.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        user.LicenseNumber = string.IsNullOrWhiteSpace(request.LicenseNumber) ? null : request.LicenseNumber.Trim();
        await _context.SaveChangesAsync(cancellationToken);

        return Ok(ToProfileDto(user));
    }

    [HttpPost("/api/interpreter/profile/stamp")]
    public async Task<IActionResult> UploadProfileStamp(
        IFormFile file,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var user = await FindCurrentInterpreterUserAsync(userId, track: true, cancellationToken);
        if (user == null)
            return NotFound();

        const long maxFileSize = 2 * 1024 * 1024;
        if (file == null || file.Length == 0)
            return BadRequest("No stamp file was provided.");
        if (file.Length > maxFileSize)
            return BadRequest("Stamp file must not exceed 2 MB.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var allowed = new[] { ".png", ".jpg", ".jpeg" };
        if (!allowed.Contains(extension) || file.ContentType is not ("image/png" or "image/jpeg"))
            return BadRequest("Stamp must be a PNG or JPEG image.");

        await using var stream = file.OpenReadStream();
        if (!await HasValidImageSignatureAsync(stream, extension, cancellationToken))
            return BadRequest("Stamp file content does not match its image type.");
        stream.Position = 0;

        var oldStampUrl = user.StampUrl;
        var oldUseStamp = user.UseStamp;
        var oldKey = TryGetStorageKey(oldStampUrl);
        var key = $"tenants/{_tenant.TenantId}/interpreters/{userId}/stamp-{Guid.NewGuid():N}{extension}";
        await UploadAssetAsync(stream, key, file.ContentType, cancellationToken);

        try
        {
            user.StampUrl = BuildAssetUrl(key);
            user.UseStamp = true;
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            user.StampUrl = oldStampUrl;
            user.UseStamp = oldUseStamp;
            await TryDeleteObjectAsync(key, userId, "new stamp cleanup after database failure");
            _logger.LogWarning(exception, "Interpreter stamp database update failed for tenant {TenantId}, user {UserId}.", _tenant.TenantId, userId);
            return StatusCode(StatusCodes.Status500InternalServerError, "Unable to save the interpreter stamp.");
        }

        if (oldKey != null)
            await TryDeleteObjectAsync(oldKey, userId, "old stamp replacement cleanup");

        return Ok(ToProfileDto(user));
    }

    [HttpGet("/api/interpreter/profile/stamp")]
    public async Task<IActionResult> GetProfileStamp(CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var user = await FindCurrentInterpreterUserAsync(userId, track: false, cancellationToken);
        if (user == null || string.IsNullOrWhiteSpace(user.StampUrl) || !Uri.TryCreate(user.StampUrl, UriKind.Absolute, out var uri))
            return NotFound();

        var response = await _s3Client.GetObjectAsync(_assetBucket, uri.AbsolutePath.TrimStart('/'), cancellationToken);
        return File(response.ResponseStream, response.Headers.ContentType ?? "application/octet-stream");
    }

    [HttpDelete("/api/interpreter/profile/stamp")]
    public async Task<IActionResult> DeleteProfileStamp(CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var user = await FindCurrentInterpreterUserAsync(userId, track: true, cancellationToken);
        if (user == null)
            return NotFound();

        var oldKey = TryGetStorageKey(user.StampUrl);
        user.StampUrl = null;
        user.UseStamp = false;
        await _context.SaveChangesAsync(cancellationToken);
        if (oldKey != null)
            await TryDeleteObjectAsync(oldKey, userId, "stamp removal cleanup");
        return NoContent();
    }

    private async Task<string> UploadAssetAsync(Stream stream, string key, string contentType, CancellationToken cancellationToken)
    {
        await _s3Client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _assetBucket,
            Key = key,
            InputStream = stream,
            ContentType = contentType
        }, cancellationToken);

        return BuildAssetUrl(key);
    }

    private string BuildAssetUrl(string key) => $"https://{_assetBucket}.s3.amazonaws.com/{key}";

    private static string? TryGetStorageKey(string? stampUrl)
    {
        return Uri.TryCreate(stampUrl, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath.TrimStart('/')
            : null;
    }

    private async Task TryDeleteObjectAsync(string key, Guid userId, string operation)
    {
        try
        {
            await _s3Client.DeleteObjectAsync(_assetBucket, key);
        }
        catch (Exception)
        {
            _logger.LogWarning("Interpreter stamp storage cleanup failed during {Operation} for tenant {TenantId}, user {UserId}.", operation, _tenant.TenantId, userId);
        }
    }

    private static async Task<bool> HasValidImageSignatureAsync(Stream stream, string extension, CancellationToken cancellationToken)
    {
        var header = new byte[8];
        var bytesRead = 0;
        while (bytesRead < header.Length)
        {
            var read = await stream.ReadAsync(header.AsMemory(bytesRead), cancellationToken);
            if (read == 0) break;
            bytesRead += read;
        }

        if (extension == ".png")
            return bytesRead == 8 && header.SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        return bytesRead >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
    }

    private static InterpreterProfileDto ToProfileDto(User user) => new(
        user.Id,
        user.Email,
        user.FullName ?? string.Empty,
        user.Phone,
        user.LicenseNumber,
        user.UseStamp && !string.IsNullOrWhiteSpace(user.StampUrl));

    [HttpGet("/api/interpreter/report-templates")]
    public async Task<IActionResult> ListReportTemplates(
        [FromQuery] string? modality,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var normalizedModality = NormalizeTemplateModality(modality);
        var templateFamilyModality = NormalizeTemplateFamily(normalizedModality);
        var isXrayTemplateFamily = templateFamilyModality == "DX";
        var templates = await _context.InterpretationReportTemplates
            .AsNoTracking()
            .Where(template =>
                template.TenantId == _tenant.TenantId &&
                template.InterpreterUserId == userId &&
                template.IsActive &&
                (normalizedModality == null || template.Modality == null ||
                 (isXrayTemplateFamily
                     ? template.Modality == "DX" || template.Modality == "DR" || template.Modality == "CR"
                     : template.Modality == templateFamilyModality)))
            .OrderBy(template => template.Name)
            .Select(template => new InterpretationReportTemplateDto(
                template.Id,
                template.Name,
                template.Modality,
                template.Content,
                template.CreatedAt,
                template.UpdatedAt,
                template.ContentFormat))
            .ToListAsync(cancellationToken);

        return Ok(templates);
    }

    [HttpGet("/api/interpreter/report-templates/{templateId:guid}")]
    public async Task<IActionResult> GetReportTemplate(
        Guid templateId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var template = await _context.InterpretationReportTemplates
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate =>
                candidate.Id == templateId &&
                candidate.TenantId == _tenant.TenantId &&
                candidate.InterpreterUserId == userId &&
                candidate.IsActive,
                cancellationToken);

        return template == null ? NotFound() : Ok(ToTemplateDto(template));
    }

    [HttpPost("/api/interpreter/report-templates")]
    public async Task<IActionResult> CreateReportTemplate(
        [FromBody] SaveInterpretationReportTemplateRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        if (!TryNormalizeTemplate(request, out var name, out var modality, out var content))
            return BadRequest("Template name and content are required; name must be at most 120 characters and content at most 100000 characters.");

        var now = DateTime.UtcNow;
        var template = new InterpretationReportTemplate
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            InterpreterUserId = userId,
            Name = name,
            Modality = modality,
            Content = content,
            ContentFormat = request.ContentFormat,
            IsActive = true,
            CreatedAt = now,
        };

        _context.InterpretationReportTemplates.Add(template);
        await _context.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(GetReportTemplate), new { templateId = template.Id }, ToTemplateDto(template));
    }

    [HttpPut("/api/interpreter/report-templates/{templateId:guid}")]
    public async Task<IActionResult> UpdateReportTemplate(
        Guid templateId,
        [FromBody] SaveInterpretationReportTemplateRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        if (!TryNormalizeTemplate(request, out var name, out var modality, out var content))
            return BadRequest("Template name and content are required; name must be at most 120 characters and content at most 100000 characters.");

        var template = await _context.InterpretationReportTemplates.FirstOrDefaultAsync(candidate =>
            candidate.Id == templateId &&
            candidate.TenantId == _tenant.TenantId &&
            candidate.InterpreterUserId == userId &&
            candidate.IsActive,
            cancellationToken);
        if (template == null)
            return NotFound();

        template.Name = name;
        template.Modality = modality;
        template.Content = content;
        template.ContentFormat = request.ContentFormat;
        template.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);
        return Ok(ToTemplateDto(template));
    }

    [HttpDelete("/api/interpreter/report-templates/{templateId:guid}")]
    public async Task<IActionResult> DeactivateReportTemplate(
        Guid templateId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var template = await _context.InterpretationReportTemplates.FirstOrDefaultAsync(candidate =>
            candidate.Id == templateId &&
            candidate.TenantId == _tenant.TenantId &&
            candidate.InterpreterUserId == userId &&
            candidate.IsActive,
            cancellationToken);
        if (template == null)
            return NotFound();

        template.IsActive = false;
        template.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static InterpretationReportTemplateDto ToTemplateDto(InterpretationReportTemplate template) => new(
        template.Id,
        template.Name,
        template.Modality,
        template.Content,
        template.CreatedAt,
        template.UpdatedAt,
        template.ContentFormat);

    private static string? NormalizeTemplateModality(string? modality)
    {
        if (string.IsNullOrWhiteSpace(modality))
            return null;

        return modality.Trim().ToUpperInvariant();
    }

    private static string? NormalizeTemplateFamily(string? modality) =>
        modality is "DR" or "CR" ? "DX" : modality;

    private static bool TryNormalizeTemplate(
        SaveInterpretationReportTemplateRequest request,
        out string name,
        out string? modality,
        out string content)
    {
        name = request.Name?.Trim() ?? string.Empty;
        modality = NormalizeTemplateModality(request.Modality);
        content = request.Content ?? string.Empty;
        if (name.Length is not (> 0 and <= 120) ||
            content.Trim().Length == 0 ||
            content.Length > 100000 ||
            (modality != null && modality.Length > 16) ||
            !Enum.IsDefined(typeof(InterpretationContentFormat), request.ContentFormat))
        {
            return false;
        }

        if (request.ContentFormat == InterpretationContentFormat.Html)
        {
            content = InterpretationHtmlSanitizer.Sanitize(content);
            return content.Trim().Length > 0 && content.Length <= 100000;
        }

        return true;
    }

    [HttpGet]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var requests = await AssignedRequests(userId)
            .OrderByDescending(r => r.RequestedAt)
            .Select(r => new InterpreterRequestListItemDto(
                r.Id,
                r.ImagingOrderId,
                r.ImagingStudyId,
                r.ImagingOrder.AccessionNumber,
                r.ImagingOrder.Modality,
                r.ImagingOrder.ClientId,
                r.ImagingOrder.Client.FullName,
                r.Status,
                r.RequestedAt,
                r.StartedAt,
                r.CompletedAt))
            .ToListAsync(cancellationToken);

        return Ok(requests);
    }

    [HttpGet("{requestId:guid}/case")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetCase(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        // Important:
        // Project every value required by the portal directly in SQL.
        // Do not materialize InterpretationRequest and later depend on
        // navigation properties being loaded.
        var request = await AssignedRequests(userId)
            .Where(r => r.Id == requestId)
            .Select(r => new
            {
                RequestId = r.Id,
                r.Status,
                r.RequestedAt,
                r.StartedAt,
                r.CompletedAt,

                ClientId = r.ImagingOrder.ClientId,
                ClientDisplayName = r.ImagingOrder.Client.FullName,

                ImagingOrderId = r.ImagingOrderId,
                AccessionNumber = r.ImagingOrder.AccessionNumber,
                Modality = r.ImagingOrder.Modality,
                ScheduledStartTime = r.ImagingOrder.ScheduledStartTime,
                ReferringDoctorName = r.ImagingOrder.ReferringDoctorName,
                TechnicianNotes = r.ImagingOrder.TechnicianNotes,

                ImagingStudyId = r.ImagingStudyId,
                StudyInstanceUID = r.ImagingStudy.StudyInstanceUID,
                StudyStatus = r.ImagingStudy.Status,
                ReceivedAt = r.ImagingStudy.ReceivedAt,

                Referral = r.ImagingOrder.Documents
                    .Where(d =>
                        d.DocumentType == ImagingOrderDocumentTypes.Referral &&
                        !d.IsDeleted)
                    .Select(d => new InterpreterReferralMetadataDto(
                        d.Id,
                        d.OriginalFileName,
                        d.ContentType,
                        d.FileSize))
                    .FirstOrDefault(),

                Report = _context.InterpretationReports
                    .AsNoTracking()
                    .Where(report =>
                        report.TenantId == _tenant.TenantId &&
                        report.InterpretationRequestId == r.Id)
                    .Select(report => new InterpreterReportDto(
                        report.Id,
                        report.Content,
                        report.CreatedAt,
                        report.UpdatedAt,
                        report.ContentFormat))
                    .FirstOrDefault(),

                HasFinalPdf = _context.InterpretationReportDocuments
                    .Any(document =>
                        document.TenantId == _tenant.TenantId &&
                        document.InterpretationRequestId == r.Id &&
                        document.Version == 1 &&
                        !document.IsDeleted)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (request == null)
            return NotFound();

        // Load only series/instances belonging to the exact study
        // assigned in this InterpretationRequest.
        var series = await _context.ImagingSeries
            .AsNoTracking()
            .Where(s =>
                s.TenantId == _tenant.TenantId &&
                s.ImagingStudyId == request.ImagingStudyId)
            .OrderBy(s => s.SeriesNumber)
            .Select(s => new InterpreterSeriesDto(
                s.Id,
                s.SeriesInstanceUID,
                s.Modality,
                s.SeriesNumber,
                s.SeriesDescription,

                _context.ImagingInstances
                    .AsNoTracking()
                    .Where(i =>
                        i.TenantId == _tenant.TenantId &&
                        i.ImagingStudyId == request.ImagingStudyId &&
                        i.ImagingSeriesId == s.Id)
                    .OrderBy(i => i.InstanceNumber)
                    .Select(i => new InterpreterInstanceDto(
                        i.Id,
                        i.SOPInstanceUID,
                        i.SOPClassUID,
                        i.InstanceNumber,
                        i.FileSizeBytes))
                    .ToList()))
            .ToListAsync(cancellationToken);

        InterpreterViewerContextCreated? viewerContext = null;
        if (_interpreterViewerContextService != null)
        {
            var instanceMetadata = await _context.ImagingInstances
                .AsNoTracking()
                .Where(instance =>
                    instance.TenantId == _tenant.TenantId &&
                    instance.ImagingStudyId == request.ImagingStudyId)
                .Select(instance => new
                {
                    instance.Id,
                    instance.StorageStatus,
                    instance.S3Bucket,
                    instance.S3Key
                })
                .ToListAsync(cancellationToken);

            viewerContext = _interpreterViewerContextService.Create(
                _tenant.TenantId,
                userId,
                requestId,
                request.ImagingStudyId,
                instanceMetadata.Select(instance => new InterpreterViewerInstanceMetadata(
                    instance.Id,
                    instance.StorageStatus,
                    instance.S3Bucket,
                    instance.S3Key)));
        }

        return Ok(new InterpreterCaseDto(
            request.RequestId,
            request.Status,
            request.RequestedAt,
            request.StartedAt,
            request.CompletedAt,

            request.ClientId,
            request.ClientDisplayName,

            request.ImagingOrderId,
            request.AccessionNumber,
            request.Modality,
            request.ScheduledStartTime,
            request.ReferringDoctorName,
            request.TechnicianNotes,

            request.ImagingStudyId,
            request.StudyInstanceUID,
            request.StudyStatus,
            request.ReceivedAt,

            request.Referral,
            series,
            request.Report,
            request.HasFinalPdf,
            viewerContext?.ViewerSessionToken,
            viewerContext?.ExpiresAt));
    }

    [HttpGet("{requestId:guid}/report/pdf")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetReportPdf(
        Guid requestId,
        [FromQuery] bool download,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var document = await AssignedRequests(userId)
            .Where(request => request.Id == requestId)
            .SelectMany(request => _context.InterpretationReportDocuments
                .Where(candidate =>
                    candidate.TenantId == _tenant.TenantId &&
                    candidate.InterpretationRequestId == request.Id &&
                    candidate.Version == 1 &&
                    !candidate.IsDeleted))
            .Select(candidate => new
            {
                candidate.Content,
                candidate.ContentType,
                candidate.FileName
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (document == null)
            return NotFound();

        if (!download)
            Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";

        return download
            ? File(document.Content, document.ContentType, document.FileName, enableRangeProcessing: true)
            : File(document.Content, document.ContentType, enableRangeProcessing: true);
    }

    [HttpPut("{requestId:guid}/report")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> SaveReport(
        Guid requestId,
        [FromBody] SaveInterpreterReportRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        if (!Enum.IsDefined(typeof(InterpretationContentFormat), request.ContentFormat))
            return BadRequest("Unsupported content format.");

        var interpretationRequest = await _context.InterpretationRequests
            .Include(request => request.ImagingOrder)
                .ThenInclude(order => order.Client)
            .Include(request => request.ImagingOrder)
                .ThenInclude(order => order.Service)
            .Include(request => request.ImagingStudy)
            .FirstOrDefaultAsync(r =>
                r.TenantId == _tenant.TenantId &&
                r.AssignedInterpreterId == userId &&
                r.Id == requestId,
                cancellationToken);

        if (interpretationRequest == null)
            return NotFound();

        var existingDocument = await _context.InterpretationReportDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(document =>
                document.TenantId == _tenant.TenantId &&
                document.InterpretationRequestId == interpretationRequest.Id &&
                document.Version == 1 &&
                !document.IsDeleted,
                cancellationToken);

        if (string.Equals(interpretationRequest.Status, InterpretationRequestStatuses.Completed, StringComparison.OrdinalIgnoreCase))
        {
            if (existingDocument == null)
            {
                _logger.LogError("Completed interpretation request {RequestId} has no active version 1 PDF document.", requestId);
                return Conflict(new { error = "interpretation_document_missing" });
            }

            return Ok(new
            {
                requestId = interpretationRequest.Id,
                status = interpretationRequest.Status,
                startedAt = interpretationRequest.StartedAt,
                completedAt = interpretationRequest.CompletedAt,
                documentId = existingDocument.Id,
                documentVersion = existingDocument.Version
            });
        }

        var report = await _context.InterpretationReports
            .FirstOrDefaultAsync(r =>
                r.TenantId == _tenant.TenantId &&
                r.InterpretationRequestId == interpretationRequest.Id,
                cancellationToken);

        var now = DateTime.UtcNow;
        var contentValue = request.Content ?? string.Empty;
        if (request.ContentFormat == InterpretationContentFormat.Html)
            contentValue = InterpretationHtmlSanitizer.Sanitize(contentValue);

        if (report == null)
        {
            report = new InterpretationReport
            {
                Id = Guid.NewGuid(),
                TenantId = _tenant.TenantId,
                InterpretationRequestId = interpretationRequest.Id,
                Content = contentValue,
                ContentFormat = request.ContentFormat,
                CreatedAt = now
            };

            _context.InterpretationReports.Add(report);
        }
        else
        {
            report.Content = contentValue;
            report.ContentFormat = request.ContentFormat;
            report.UpdatedAt = now;
        }

        if (string.Equals(
                interpretationRequest.Status,
                InterpretationRequestStatuses.Pending,
                StringComparison.OrdinalIgnoreCase))
        {
            interpretationRequest.Status = InterpretationRequestStatuses.InProgress;
            interpretationRequest.StartedAt ??= now;
        }

        interpretationRequest.UpdatedAt = now;

        await _context.SaveChangesAsync(cancellationToken);

        return Ok(new InterpreterReportDto(
            report.Id,
            report.Content,
            report.CreatedAt,
            report.UpdatedAt,
            report.ContentFormat));
    }
    [HttpPost("{requestId:guid}/complete")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> CompleteInterpretation(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var interpretationRequest = await _context.InterpretationRequests
            .Include(request => request.ImagingOrder)
                .ThenInclude(order => order.Client)
            .Include(request => request.ImagingOrder)
                .ThenInclude(order => order.Service)
            .Include(request => request.ImagingStudy)
            .FirstOrDefaultAsync(r =>
                r.TenantId == _tenant.TenantId &&
                r.AssignedInterpreterId == userId &&
                r.Id == requestId,
                cancellationToken);

        if (interpretationRequest == null)
            return NotFound();

        var existingDocument = await _context.InterpretationReportDocuments
            .AsNoTracking()
            .FirstOrDefaultAsync(document =>
                document.TenantId == _tenant.TenantId &&
                document.InterpretationRequestId == interpretationRequest.Id &&
                document.Version == 1 &&
                !document.IsDeleted,
                cancellationToken);

        var wasAlreadyCompleted = string.Equals(
            interpretationRequest.Status,
            InterpretationRequestStatuses.Completed,
            StringComparison.OrdinalIgnoreCase);
        if (wasAlreadyCompleted && existingDocument != null)
        {
            return Ok(new
            {
                requestId = interpretationRequest.Id,
                status = interpretationRequest.Status,
                startedAt = interpretationRequest.StartedAt,
                completedAt = interpretationRequest.CompletedAt,
                documentId = existingDocument?.Id,
                documentVersion = existingDocument?.Version
            });
        }

        var report = await _context.InterpretationReports
            .FirstOrDefaultAsync(r =>
                r.TenantId == _tenant.TenantId &&
                r.InterpretationRequestId == interpretationRequest.Id,
                cancellationToken);

        if (report == null)
        {
            if (wasAlreadyCompleted)
            {
                _logger.LogError("Completed interpretation request {RequestId} has no report or active version 1 PDF document.", requestId);
                return Conflict(new { error = "interpretation_document_missing" });
            }

            return BadRequest(new
            {
                error = "interpretation_content_required",
                message = "Interpretation content is required before completion."
            });
        }

        if (report.ContentFormat == InterpretationContentFormat.Html)
        {
            report.Content = InterpretationHtmlSanitizer.Sanitize(report.Content);
            if (!InterpretationHtmlSanitizer.HasMeaningfulText(report.Content))
            {
                return BadRequest(new
                {
                    error = "interpretation_content_required",
                    message = "Interpretation content is required before completion."
                });
            }
        }
        else if (string.IsNullOrWhiteSpace(report.Content))
        {
            return BadRequest(new
            {
                error = "interpretation_content_required",
                message = "Interpretation content is required before completion."
            });
        }

        var now = DateTime.UtcNow;
        var previousCompletedAt = interpretationRequest.CompletedAt;

        var interpreter = await FindCurrentInterpreterUserAsync(userId, track: false, cancellationToken);
        var tenant = await _context.Tenants
            .Include(currentTenant => currentTenant.OwnerUser)
            .FirstOrDefaultAsync(currentTenant => currentTenant.Id == _tenant.TenantId, cancellationToken);

        if (interpreter == null || tenant == null)
            return NotFound();

        if (!wasAlreadyCompleted)
            interpretationRequest.CompletedAt ??= now;

        InterpretationPdfResult generatedPdf;
        try
        {
            generatedPdf = await _interpretationPdfService.GenerateAsync(
                interpretationRequest,
                report,
                tenant,
                interpretationRequest.ImagingOrder.Client,
                interpreter,
                "he",
                cancellationToken);
        }
        catch (Exception exception)
        {
            if (!wasAlreadyCompleted)
                interpretationRequest.CompletedAt = previousCompletedAt;

            _logger.LogError(exception, "Failed generating interpretation PDF for request {RequestId}.", requestId);
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "interpretation_pdf_generation_failed" });
        }

        var document = new InterpretationReportDocument
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            InterpretationRequestId = interpretationRequest.Id,
            InterpretationReportId = report.Id,
            Version = 1,
            Content = generatedPdf.Bytes,
            ContentType = "application/pdf",
            FileName = $"interpretation-{ToSafeFileNamePart(interpretationRequest.ImagingOrder.AccessionNumber)}.pdf",
            FileSize = generatedPdf.Bytes.LongLength,
            Sha256 = generatedPdf.Sha256,
            CreatedAt = now,
            CreatedByUserId = userId
        };
        _context.InterpretationReportDocuments.Add(document);

        if (!wasAlreadyCompleted)
        {
            interpretationRequest.Status = InterpretationRequestStatuses.Completed;
            interpretationRequest.StartedAt ??= now;
            interpretationRequest.UpdatedAt = now;

            await _interpreterWorkSummaryService.AddCompletedWorkItemAsync(
                interpretationRequest,
                interpretationRequest.CompletedAt!.Value,
                cancellationToken);
        }

        await _context.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            requestId = interpretationRequest.Id,
            status = interpretationRequest.Status,
            startedAt = interpretationRequest.StartedAt,
            completedAt = interpretationRequest.CompletedAt,
            documentId = document?.Id,
            documentVersion = document?.Version
        });
    }

    private static string ToSafeFileNamePart(string? value)
    {
        var safeValue = new string((value ?? string.Empty)
            .Where(character => char.IsLetterOrDigit(character) || character == '-' || character == '_')
            .ToArray());

        return string.IsNullOrWhiteSpace(safeValue) ? "report" : safeValue;
    }

    [HttpGet("{requestId:guid}/referral")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetReferral(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var referral = await AssignedRequests(userId)
            .Where(r => r.Id == requestId)
            .SelectMany(r => r.ImagingOrder.Documents
                .Where(d =>
                    d.DocumentType == ImagingOrderDocumentTypes.Referral &&
                    !d.IsDeleted))
            .Select(d => new
            {
                d.OriginalFileName,
                d.ContentType,
                d.FileData
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (referral == null)
            return NotFound();

        return File(
            referral.FileData,
            referral.ContentType,
            referral.OriginalFileName);
    }
    [HttpGet("{requestId:guid}/instances/{instanceId:guid}/file")]
    [TypeFilter(typeof(RequireInterpreterViewerContextOrMedicalImagingFilter))]
    public async Task<IActionResult> GetInstanceFile(
        Guid requestId,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        var controllerStopwatch = Stopwatch.StartNew();
        long? requestLookupMs = null;
        long? instanceLookupMs = null;
        long? validationPreparationMs = null;
        long? s3GetObjectMs = null;
        Stopwatch? preparationStopwatch = null;
        var outcome = "failed";
        var viewerLookup = InterpreterViewerContextHttpContext.GetLookup(HttpContext);
        var viewerContextHit = InterpreterViewerContextHttpContext.TryGetValidatedContext(
            HttpContext,
            out var viewerContext);
        var viewerContextLookupMs = viewerLookup?.LookupMs ?? 0;

        try
        {
            if (!TryGetInterpreter(out var userId))
            {
                outcome = "forbidden";
                return Forbid();
            }

            string? storageStatus;
            string? s3Bucket;
            string? s3Key;
            if (viewerContextHit)
            {
                requestLookupMs = 0;
                instanceLookupMs = 0;
                if (viewerContext.TenantId != _tenant.TenantId ||
                    viewerContext.UserId != userId ||
                    viewerContext.InterpretationRequestId != requestId ||
                    !viewerContext.Instances.TryGetValue(instanceId, out var cachedInstance))
                {
                    outcome = "viewer-context-instance-not-found";
                    return NotFound();
                }

                storageStatus = cachedInstance.StorageStatus;
                s3Bucket = cachedInstance.S3Bucket;
                s3Key = cachedInstance.S3Key;
            }
            else
            {
                var requestLookupStopwatch = Stopwatch.StartNew();
                Guid? assignedStudyId;
                try
                {
                    assignedStudyId = await AssignedRequests(userId)
                        .Where(r => r.Id == requestId)
                        .Select(r => (Guid?)r.ImagingStudyId)
                        .FirstOrDefaultAsync(cancellationToken);
                }
                finally
                {
                    requestLookupMs = requestLookupStopwatch.ElapsedMilliseconds;
                }

                if (!assignedStudyId.HasValue)
                {
                    outcome = "request-not-found";
                    return NotFound();
                }

                var instanceLookupStopwatch = Stopwatch.StartNew();
                ImagingInstance? instance;
                try
                {
                    instance = await _context.ImagingInstances
                        .AsNoTracking()
                        .FirstOrDefaultAsync(i =>
                            i.TenantId == _tenant.TenantId &&
                            i.Id == instanceId &&
                            i.ImagingStudyId == assignedStudyId.Value,
                            cancellationToken);
                }
                finally
                {
                    instanceLookupMs = instanceLookupStopwatch.ElapsedMilliseconds;
                }

                if (instance == null)
                {
                    outcome = "instance-not-found";
                    return NotFound();
                }

                storageStatus = instance.StorageStatus;
                s3Bucket = instance.S3Bucket;
                s3Key = instance.S3Key;
            }

            preparationStopwatch = Stopwatch.StartNew();
            if (!string.Equals(
                    storageStatus,
                    ImagingStudyStorageStatuses.LocalAndS3,
                    StringComparison.Ordinal))
            {
                outcome = "storage-unavailable";
                return Conflict(new
                {
                    error = "imaging_instance_not_available",
                    message = "Imaging instance is not yet available for secure retrieval."
                });
            }

            if (string.IsNullOrWhiteSpace(s3Bucket) ||
                string.IsNullOrWhiteSpace(s3Key))
            {
                outcome = "s3-metadata-missing";
                return Conflict(new
                {
                    error = "imaging_instance_s3_metadata_missing",
                    message = "Imaging instance does not have S3 metadata yet."
                });
            }

            var bucket = s3Bucket.Trim();
            var key = s3Key.Trim();
            var getObjectRequest = new GetObjectRequest
            {
                BucketName = bucket,
                Key = key
            };
            validationPreparationMs = preparationStopwatch.ElapsedMilliseconds;

            var s3Stopwatch = Stopwatch.StartNew();
            GetObjectResponse response;
            try
            {
                response = await _s3Client.GetObjectAsync(
                    getObjectRequest,
                    cancellationToken);
            }
            catch (AmazonS3Exception ex)
            {
                outcome = "s3-error";
                _logger.LogError(
                    ex,
                    "Interpreter S3 read failed for request {RequestId}, instance {InstanceId}.",
                    requestId,
                    instanceId);

                return StatusCode(
                    StatusCodes.Status502BadGateway,
                    new
                    {
                        error = "s3_read_failed",
                        message = "Unable to retrieve the imaging file from storage."
                    });
            }
            finally
            {
                s3GetObjectMs = s3Stopwatch.ElapsedMilliseconds;
            }

            var contentType =
                response.Headers.ContentType ??
                "application/dicom";

            var fileName =
                Path.GetFileName(key) ??
                $"instance-{instanceId}.dcm";

            outcome = "success";
            return File(
                response.ResponseStream,
                contentType,
                fileName);
        }
        finally
        {
            validationPreparationMs ??= preparationStopwatch?.ElapsedMilliseconds;
            _logger.LogInformation(
                "[DICOM-PERF] RequestId={RequestId} InstanceId={InstanceId} ViewerContextHit={ViewerContextHit} ViewerContextLookupMs={ViewerContextLookupMs} RequestLookupMs={RequestLookupMs} InstanceLookupMs={InstanceLookupMs} ValidationPreparationMs={ValidationPreparationMs} S3GetObjectMs={S3GetObjectMs} ControllerBeforeStreamMs={ControllerBeforeStreamMs} Outcome={Outcome}",
                requestId,
                instanceId,
                viewerContextHit,
                viewerContextLookupMs,
                requestLookupMs,
                instanceLookupMs,
                validationPreparationMs,
                s3GetObjectMs,
                controllerStopwatch.ElapsedMilliseconds,
                outcome);
        }
    }

    [HttpGet("{requestId:guid}/instances/{instanceId:guid}/annotations")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetInstanceAnnotations(
        Guid requestId,
        Guid instanceId,
        [FromQuery] int? frameNumber,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var assignedStudyId = await AssignedRequests(userId)
            .Where(request => request.Id == requestId)
            .Select(request => (Guid?)request.ImagingStudyId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!assignedStudyId.HasValue)
            return NotFound();

        var instanceExists = await _context.ImagingInstances
            .AsNoTracking()
            .AnyAsync(instance =>
                instance.TenantId == _tenant.TenantId &&
                instance.Id == instanceId &&
                instance.ImagingStudyId == assignedStudyId.Value,
                cancellationToken);

        if (!instanceExists)
            return NotFound();

        var annotations = _context.ImagingAnnotations
            .AsNoTracking()
            .Where(annotation =>
                annotation.TenantId == _tenant.TenantId &&
                annotation.ImagingInstanceId == instanceId);

        if (frameNumber.HasValue)
            annotations = annotations.Where(annotation => annotation.FrameNumber == frameNumber.Value);

        var storedAnnotations = await annotations
            .OrderBy(annotation => annotation.FrameNumber)
            .ThenBy(annotation => annotation.CreatedAt)
            .ToListAsync(cancellationToken);

        return Ok(storedAnnotations.Select(annotation => new ImagingAnnotationDto(
            annotation.Id,
            annotation.ImagingInstanceId,
            annotation.FrameNumber,
            annotation.AnnotationUid,
            annotation.ToolName,
            JsonDocument.Parse(annotation.Geometry).RootElement,
            annotation.Label,
            annotation.CreatedAt,
            annotation.UpdatedAt,
            null,
            null)));
    }

    [HttpPost("{requestId:guid}/instances/{instanceId:guid}/annotations")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> CreateInstanceMarker(
        Guid requestId,
        Guid instanceId,
        CreateImagingAnnotationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        if (request.ImagingInstanceId != instanceId ||
            request.FrameNumber < 1 ||
            request.Geometry.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            !TryGetSideMarkerLabel(request.ToolName, out var markerLabel) ||
            !string.Equals(request.Label, markerLabel, StringComparison.Ordinal))
            return BadRequest(new { error = "invalid_side_marker", message = "A valid L, R, AP, PA or LAT marker is required." });

        var assignedStudyId = await AssignedRequests(userId)
            .Where(assigned => assigned.Id == requestId)
            .Select(assigned => (Guid?)assigned.ImagingStudyId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!assignedStudyId.HasValue)
            return NotFound();

        var instanceExists = await _context.ImagingInstances
            .AsNoTracking()
            .AnyAsync(instance =>
                instance.TenantId == _tenant.TenantId &&
                instance.Id == instanceId &&
                instance.ImagingStudyId == assignedStudyId.Value,
                cancellationToken);

        if (!instanceExists)
            return NotFound();

        if (string.IsNullOrWhiteSpace(request.AnnotationUid))
            return BadRequest(new { error = "validation_failed", message = "AnnotationUid is required." });

        var uidExists = await _context.ImagingAnnotations.AnyAsync(annotation =>
            annotation.TenantId == _tenant.TenantId && annotation.AnnotationUid == request.AnnotationUid,
            cancellationToken);
        if (uidExists)
            return Conflict(new { error = "annotation_uid_exists" });

        var marker = new ImagingAnnotation
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            ImagingInstanceId = instanceId,
            FrameNumber = request.FrameNumber,
            AnnotationUid = request.AnnotationUid,
            ToolName = request.ToolName,
            Geometry = request.Geometry.GetRawText(),
            Label = markerLabel,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = userId,
        };

        _context.ImagingAnnotations.Add(marker);
        await _context.SaveChangesAsync(cancellationToken);
        return Ok(ToImagingAnnotationDto(marker));
    }

    [HttpPut("{requestId:guid}/annotations/{annotationId:guid}")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> UpdateInstanceMarker(
        Guid requestId,
        Guid annotationId,
        UpdateImagingAnnotationRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        if (request.Geometry.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return BadRequest(new { error = "validation_failed", message = "Geometry is required." });

        var assignedStudyId = await AssignedRequests(userId)
            .Where(assigned => assigned.Id == requestId)
            .Select(assigned => (Guid?)assigned.ImagingStudyId)
            .FirstOrDefaultAsync(cancellationToken);
        if (!assignedStudyId.HasValue)
            return NotFound();

        var marker = await _context.ImagingAnnotations.FirstOrDefaultAsync(annotation =>
            annotation.TenantId == _tenant.TenantId && annotation.Id == annotationId,
            cancellationToken);
        if (marker == null || !TryGetSideMarkerLabel(marker.ToolName, out var markerLabel) ||
            !string.Equals(marker.Label, markerLabel, StringComparison.Ordinal))
            return NotFound();

        var inAssignedStudy = await _context.ImagingInstances.AnyAsync(instance =>
            instance.TenantId == _tenant.TenantId &&
            instance.Id == marker.ImagingInstanceId &&
            instance.ImagingStudyId == assignedStudyId.Value,
            cancellationToken);
        if (!inAssignedStudy)
            return NotFound();

        if (request.Label != null && !string.Equals(request.Label, markerLabel, StringComparison.Ordinal))
            return BadRequest(new { error = "invalid_side_marker" });

        marker.Geometry = request.Geometry.GetRawText();
        marker.Label = markerLabel;
        marker.UpdatedAt = DateTime.UtcNow;
        marker.UpdatedByUserId = userId;
        await _context.SaveChangesAsync(cancellationToken);
        return Ok(ToImagingAnnotationDto(marker));
    }

    [HttpDelete("{requestId:guid}/annotations/{annotationId:guid}")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> DeleteInstanceMarker(
        Guid requestId,
        Guid annotationId,
        CancellationToken cancellationToken)
    {
        if (!TryGetInterpreter(out var userId))
            return Forbid();

        var assignedStudyId = await AssignedRequests(userId)
            .Where(assigned => assigned.Id == requestId)
            .Select(assigned => (Guid?)assigned.ImagingStudyId)
            .FirstOrDefaultAsync(cancellationToken);
        if (!assignedStudyId.HasValue)
            return NotFound();

        var marker = await _context.ImagingAnnotations.FirstOrDefaultAsync(annotation =>
            annotation.TenantId == _tenant.TenantId && annotation.Id == annotationId,
            cancellationToken);
        if (marker == null || !TryGetSideMarkerLabel(marker.ToolName, out var markerLabel) ||
            !string.Equals(marker.Label, markerLabel, StringComparison.Ordinal))
            return NotFound();

        var inAssignedStudy = await _context.ImagingInstances.AnyAsync(instance =>
            instance.TenantId == _tenant.TenantId &&
            instance.Id == marker.ImagingInstanceId &&
            instance.ImagingStudyId == assignedStudyId.Value,
            cancellationToken);
        if (!inAssignedStudy)
            return NotFound();

        _context.ImagingAnnotations.Remove(marker);
        await _context.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static bool TryGetSideMarkerLabel(string toolName, out string label)
    {
        label = toolName switch
        {
            "LMarker" => "L",
            "RMarker" => "R",
            "APMarker" => "AP",
            "PAMarker" => "PA",
            "LATMarker" => "LAT",
            _ => string.Empty,
        };
        return label.Length > 0;
    }

    private static ImagingAnnotationDto ToImagingAnnotationDto(ImagingAnnotation annotation)
    {
        using var geometry = JsonDocument.Parse(annotation.Geometry);
        return new ImagingAnnotationDto(
            annotation.Id,
            annotation.ImagingInstanceId,
            annotation.FrameNumber,
            annotation.AnnotationUid,
            annotation.ToolName,
            geometry.RootElement.Clone(),
            annotation.Label,
            annotation.CreatedAt,
            annotation.UpdatedAt,
            annotation.CreatedByUserId,
            annotation.UpdatedByUserId);
    }

    private IQueryable<InterpretationRequest> AssignedRequests(Guid userId)
    {
        return _context.InterpretationRequests
            .AsNoTracking()
            .Where(r =>
                r.TenantId == _tenant.TenantId &&
                r.AssignedInterpreterId == userId);
    }

    private bool TryGetInterpreter(out Guid userId)
    {
        userId = Guid.Empty;

        if (_tenant.TenantId == Guid.Empty ||
            !_tenant.UserId.HasValue)
            return false;

        if (!string.Equals(
                User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value,
                "Interpreter",
                StringComparison.OrdinalIgnoreCase))
            return false;

        userId = _tenant.UserId.Value;
        return true;
    }

    private async Task<User?> FindCurrentInterpreterUserAsync(
        Guid userId,
        bool track,
        CancellationToken cancellationToken)
    {
        var hasActiveInterpreterMembership = await _context.BusinessUsers
            .IgnoreQueryFilters()
            .AnyAsync(membership =>
                membership.UserId == userId &&
                membership.TenantId == _tenant.TenantId &&
                membership.IsActive &&
                membership.Role == "Interpreter",
                cancellationToken);
        if (!hasActiveInterpreterMembership)
            return null;

        var users = _context.Users.IgnoreQueryFilters();
        if (!track)
            users = users.AsNoTracking();

        return await users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
    }
}







