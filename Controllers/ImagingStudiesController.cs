using Amazon.S3;
using Amazon.S3.Model;
using Clienta.Api.Authorization;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Middleware;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;

namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/imaging/studies")]
public class ImagingStudiesController : ControllerBase
{
    private const string StudyUidUniqueConstraintName = "IX_ImagingStudies_TenantId_StudyInstanceUID";
    private const string SeriesUidUniqueConstraintName = "IX_ImagingSeries_TenantId_SeriesInstanceUID";
    private const string SopUidUniqueConstraintName = "IX_ImagingInstances_TenantId_SOPInstanceUID";
    private const string TechnicianStudyUniqueConstraintName = "IX_TechnicianWorkItems_TenantId_ImagingStudyId";

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IAmazonS3 _s3Client;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ImagingStudiesController> _logger;
    private readonly IImagingMediaExportService _mediaExportService;
    private readonly ITechnicianWorkSummaryService _technicianWorkSummaryService;
    private readonly IInterpreterViewerContextService? _viewerContextService;

    public ImagingStudiesController(
        AppDbContext db,
        ITenantContext tenantContext,
        IAmazonS3 s3Client,
        IConfiguration configuration,
        ILogger<ImagingStudiesController> logger,
        IImagingMediaExportService mediaExportService,
        ITechnicianWorkSummaryService technicianWorkSummaryService,
        IInterpreterViewerContextService? viewerContextService = null)
    {
        _db = db;
        _tenantContext = tenantContext;
        _s3Client = s3Client;
        _configuration = configuration;
        _logger = logger;
        _mediaExportService = mediaExportService;
        _technicianWorkSummaryService = technicianWorkSummaryService;
        _viewerContextService = viewerContextService;
    }

    [HttpGet("/api/clients/{clientId:guid}/imaging/studies")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetClientImagingStudies(Guid clientId, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
        {
            return Unauthorized("Tenant not resolved.");
        }

        var clientExists = await _db.Clients
            .AsNoTracking()
            .AnyAsync(c => c.TenantId == _tenantContext.TenantId && c.Id == clientId, cancellationToken);

        if (!clientExists)
        {
            return NotFound(new { error = "client_not_found", message = "Client not found for the current tenant." });
        }

        var studies = await _db.ImagingStudies
            .AsNoTracking()
            .Where(s => s.TenantId == _tenantContext.TenantId && s.ClientId == clientId)
            .OrderByDescending(s => s.ReceivedAt)
            .Select(s => new ClientImagingStudyDto(
                s.Id,
                s.ImagingOrderId,
                s.AccessionNumber,
                s.StudyInstanceUID,
                s.Modality,
                s.Status,
                s.ReceivedAt,
                s.StorageStatus,
                s.CreatedAt))
            .ToListAsync(cancellationToken);

        return Ok(studies);
    }

    [HttpGet("/api/clients/{clientId:guid}/imaging/cases")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetClientImagingCases(Guid clientId, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
        {
            return Unauthorized("Tenant not resolved.");
        }

        var clientExists = await _db.Clients
            .AsNoTracking()
            .AnyAsync(client => client.TenantId == _tenantContext.TenantId && client.Id == clientId, cancellationToken);

        if (!clientExists)
        {
            return NotFound(new { error = "client_not_found", message = "Client not found for the current tenant." });
        }

        var cases = await _db.ImagingOrders
            .AsNoTracking()
            .Where(order => order.TenantId == _tenantContext.TenantId && order.ClientId == clientId)
            .OrderByDescending(order => order.ScheduledStartTime)
            .Select(order => new ClientImagingCaseDto(
                order.Id,
                order.ClientId,
                order.AppointmentId,
                order.ServiceId,
                order.AccessionNumber,
                order.Modality,
                order.Status,
                order.ReferringDoctorName,
                order.TechnicianNotes,
                order.ScheduledStartTime,
                order.CreatedAt,
                _db.ImagingOrderDocuments
                    .Where(document => document.TenantId == _tenantContext.TenantId &&
                        document.ImagingOrderId == order.Id &&
                        document.DocumentType == ImagingOrderDocumentTypes.Referral &&
                        !document.IsDeleted)
                    .Select(document => new ClientImagingReferralDocumentDto(
                        document.Id,
                        document.OriginalFileName,
                        document.ContentType,
                        document.FileSize,
                        document.CreatedAt))
                    .FirstOrDefault(),
                _db.ImagingStudies
                    .Where(study => study.TenantId == _tenantContext.TenantId && study.ImagingOrderId == order.Id)
                    .OrderByDescending(study => study.ReceivedAt)
                    .Select(study => new ClientImagingStudyDto(
                        study.Id,
                        study.ImagingOrderId,
                        study.AccessionNumber,
                        study.StudyInstanceUID,
                        study.Modality,
                        study.Status,
                        study.ReceivedAt,
                        study.StorageStatus,
                        study.CreatedAt))
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

        return Ok(cases);
    }

    [HttpGet("/api/imaging/studies/{studyId:guid}")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetStudyHierarchy(Guid studyId, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
        {
            return Unauthorized("Tenant not resolved.");
        }

        var study = await _db.ImagingStudies
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.TenantId == _tenantContext.TenantId && s.Id == studyId, cancellationToken);

        if (study == null)
        {
            return NotFound(new { error = "imaging_study_not_found", message = "Imaging study not found for the current tenant." });
        }

        var series = await _db.ImagingSeries
            .AsNoTracking()
            .Where(s => s.TenantId == _tenantContext.TenantId && s.ImagingStudyId == studyId)
            .OrderBy(s => s.SeriesNumber ?? int.MaxValue)
            .ThenBy(s => s.CreatedAt)
            .ToListAsync(cancellationToken);

        var instances = await _db.ImagingInstances
            .AsNoTracking()
            .Where(i => i.TenantId == _tenantContext.TenantId && i.ImagingStudyId == studyId)
            .OrderBy(i => i.InstanceNumber ?? int.MaxValue)
            .ThenBy(i => i.CreatedAt)
            .ToListAsync(cancellationToken);

        ClientViewerContextCreated? viewerContext = null;
        if (_viewerContextService != null &&
            Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
        {
            viewerContext = _viewerContextService.CreateClientViewerContext(
                _tenantContext.TenantId,
                userId,
                study.Id);
        }

        var response = new
        {
            Id = study.Id,
            ImagingOrderId = study.ImagingOrderId,
            AccessionNumber = study.AccessionNumber,
            StudyInstanceUID = study.StudyInstanceUID,
            Modality = study.Modality,
            Status = study.Status,
            ReceivedAt = study.ReceivedAt,
            StorageStatus = study.StorageStatus,
            CreatedAt = study.CreatedAt,
            ViewerSessionToken = viewerContext?.ViewerSessionToken,
            ViewerSessionExpiresAt = viewerContext?.ExpiresAt,
            Series = series.Select(s => new
            {
                Id = s.Id,
                SeriesInstanceUID = s.SeriesInstanceUID,
                Modality = s.Modality,
                SeriesNumber = s.SeriesNumber,
                SeriesDescription = s.SeriesDescription,
                CreatedAt = s.CreatedAt,
                Instances = instances
                    .Where(i => i.ImagingSeriesId == s.Id)
                    .Select(i => new
                    {
                        Id = i.Id,
                        SOPInstanceUID = i.SOPInstanceUID,
                        SOPClassUID = i.SOPClassUID,
                        InstanceNumber = i.InstanceNumber,
                        FileSizeBytes = i.FileSizeBytes,
                        StorageStatus = i.StorageStatus,
                        ReceivedAt = i.ReceivedAt
                    })
                    .ToList()
            }).ToList()
        };

        return Ok(response);
    }

    [HttpGet("{studyId:guid}/download")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> DownloadStudy(Guid studyId, CancellationToken cancellationToken)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId == Guid.Empty)
        {
            return Unauthorized(new { error = "tenant_not_resolved", message = "Tenant not resolved." });
        }

        var study = await _db.ImagingStudies
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == studyId, cancellationToken);
        if (study == null)
        {
            return NotFound(new { error = "imaging_study_not_found", message = "Imaging study not found for the current tenant." });
        }

        var series = await _db.ImagingSeries
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.ImagingStudyId == studyId)
            .ToListAsync(cancellationToken);
        var seriesById = series.ToDictionary(item => item.Id);
        var instances = await _db.ImagingInstances
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.ImagingStudyId == studyId)
            .OrderBy(item => item.ImagingSeriesId)
            .ThenBy(item => item.InstanceNumber ?? int.MaxValue)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);

        if (instances.Count == 0)
        {
            return Conflict(new { error = "imaging_study_incomplete", message = "The complete study cannot currently be downloaded because it has no registered instances." });
        }

        var configuredImagingBucket = _configuration["AWS:ImagingBucketName"]?.Trim();
        var validatedObjects = new List<(ImagingInstance Instance, string Bucket, string Key, string EntryPath)>();
        foreach (var instance in instances)
        {
            if (!string.Equals(instance.StorageStatus, ImagingStudyStorageStatuses.LocalAndS3, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(instance.S3Bucket) ||
                string.IsNullOrWhiteSpace(instance.S3Key) ||
                !seriesById.TryGetValue(instance.ImagingSeriesId, out var instanceSeries))
            {
                return StudyDownloadUnavailable();
            }

            var bucket = instance.S3Bucket.Trim();
            var key = instance.S3Key.Trim();
            if (string.IsNullOrWhiteSpace(configuredImagingBucket) ||
                !string.Equals(bucket, configuredImagingBucket, StringComparison.Ordinal) ||
                key.StartsWith('/') || key.Contains('\\') || key.Split('/').Any(segment => segment is "." or ".."))
            {
                return StudyDownloadUnavailable();
            }

            try
            {
                await _s3Client.GetObjectMetadataAsync(new GetObjectMetadataRequest
                {
                    BucketName = bucket,
                    Key = key,
                }, cancellationToken);
            }
            catch (AmazonS3Exception ex)
            {
                _logger.LogWarning(ex, "Study download preflight failed for tenant {TenantId}, study {StudyId}, instance {InstanceId}.", tenantId, studyId, instance.Id);
                return StudyDownloadUnavailable();
            }

            var duplicateSeriesNumber = instanceSeries.SeriesNumber.HasValue &&
                series.Count(candidate => candidate.SeriesNumber == instanceSeries.SeriesNumber) > 1;
            var seriesFolder = instanceSeries.SeriesNumber.HasValue
                ? duplicateSeriesNumber
                    ? $"Series-{instanceSeries.SeriesNumber.Value}-{instanceSeries.Id:N}"
                    : $"Series-{instanceSeries.SeriesNumber.Value}"
                : $"Series-{instanceSeries.Id:N}";
            var safeSopUid = string.Concat(instance.SOPInstanceUID.Select(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '_'));
            if (string.IsNullOrWhiteSpace(safeSopUid)) safeSopUid = instance.Id.ToString("N");
            var fileName = $"{safeSopUid}-{instance.Id:N}.dcm";
            validatedObjects.Add((instance, bucket, key, $"{seriesFolder}/{fileName}"));
        }

        var archivePath = Path.Combine(Path.GetTempPath(), $"clienta-imaging-study-{Guid.NewGuid():N}.zip");
        FileStream? archiveFile = null;
        try
        {
            archiveFile = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            using (var archive = new ZipArchive(archiveFile, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var item in validatedObjects)
                {
                    using var objectResponse = await _s3Client.GetObjectAsync(new GetObjectRequest
                    {
                        BucketName = item.Bucket,
                        Key = item.Key,
                    }, cancellationToken);
                    var entry = archive.CreateEntry(item.EntryPath, CompressionLevel.NoCompression);
                    await using var entryStream = entry.Open();
                    await objectResponse.ResponseStream.CopyToAsync(entryStream, 81920, cancellationToken);
                }
            }
            archiveFile.Position = 0;
            return File(archiveFile, "application/zip", $"imaging-study-{study.Id:N}.zip");
        }
        catch (Exception ex) when (ex is AmazonS3Exception or IOException)
        {
            _logger.LogError(ex, "Study ZIP streaming failed after preflight for tenant {TenantId}, study {StudyId}.", tenantId, studyId);
            archiveFile?.Dispose();
            return StudyDownloadUnavailable();
        }
    }

    [HttpGet("{studyId:guid}/export-media")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> ExportStudyMedia(Guid studyId, CancellationToken cancellationToken)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId == Guid.Empty)
        {
            return Unauthorized(new { error = "tenant_not_resolved", message = "Tenant not resolved." });
        }

        var study = await _db.ImagingStudies
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == studyId, cancellationToken);
        if (study == null)
        {
            return NotFound(new { error = "imaging_study_not_found", message = "Imaging study not found for the current tenant." });
        }

        var clientBelongsToTenant = await _db.Clients
            .AsNoTracking()
            .AnyAsync(client => client.TenantId == tenantId && client.Id == study.ClientId, cancellationToken);
        if (!clientBelongsToTenant)
        {
            return NotFound(new { error = "imaging_study_not_found", message = "Imaging study not found for the current tenant." });
        }

        var series = await _db.ImagingSeries
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.ImagingStudyId == studyId)
            .ToListAsync(cancellationToken);
        var instances = await _db.ImagingInstances
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.ImagingStudyId == studyId)
            .OrderBy(item => item.ImagingSeriesId)
            .ThenBy(item => item.InstanceNumber ?? int.MaxValue)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);

        if (instances.Count == 0 || series.Count == 0)
        {
            return StudyMediaExportIncomplete();
        }

        var seriesIds = series.Select(item => item.Id).ToHashSet();
        var seriesWithInstances = instances.Select(item => item.ImagingSeriesId).ToHashSet();
        if (instances.Any(item => !seriesIds.Contains(item.ImagingSeriesId)) ||
            series.Any(item => !seriesWithInstances.Contains(item.Id)))
        {
            return StudyMediaExportIncomplete();
        }

        var configuredImagingBucket = _configuration["AWS:ImagingBucketName"]?.Trim();
        foreach (var instance in instances)
        {
            if (!string.Equals(instance.StorageStatus, ImagingStudyStorageStatuses.LocalAndS3, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(instance.S3Bucket) ||
                string.IsNullOrWhiteSpace(instance.S3Key))
            {
                return StudyMediaExportIncomplete();
            }

            var bucket = instance.S3Bucket.Trim();
            var key = instance.S3Key.Trim();
            if (string.IsNullOrWhiteSpace(configuredImagingBucket) ||
                !string.Equals(bucket, configuredImagingBucket, StringComparison.Ordinal) ||
                key.StartsWith('/') || key.Contains('\\') || key.Split('/').Any(segment => segment is "." or ".."))
            {
                return StudyMediaExportIncomplete();
            }

            try
            {
                await _s3Client.GetObjectMetadataAsync(new GetObjectMetadataRequest
                {
                    BucketName = bucket,
                    Key = key,
                }, cancellationToken);
            }
            catch (AmazonS3Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Media export preflight failed for tenant {TenantId}, study {StudyId}, instance {InstanceId}.",
                    tenantId,
                    studyId,
                    instance.Id);
                return StudyMediaExportIncomplete();
            }
        }

        _logger.LogInformation(
            "Imaging media export started for tenant {TenantId}, study {StudyId}, accession {AccessionNumber}, and {InstanceCount} instances.",
            tenantId,
            studyId,
            study.AccessionNumber,
            instances.Count);
        try
        {
            var exportStream = await _mediaExportService.CreateArchiveAsync(instances, cancellationToken);
            _logger.LogInformation(
                "Imaging media export completed for tenant {TenantId}, study {StudyId}, accession {AccessionNumber}, and {InstanceCount} instances.",
                tenantId,
                studyId,
                study.AccessionNumber,
                instances.Count);
            return File(
                exportStream,
                "application/zip",
                ImagingMediaExportService.CreateDownloadFileName(study.AccessionNumber, studyId));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Imaging media export cancelled for tenant {TenantId}, study {StudyId}, and {InstanceCount} instances.",
                tenantId,
                studyId,
                instances.Count);
            throw;
        }
        catch (ImagingMediaExportException ex)
        {
            _logger.LogWarning(
                ex,
                "Imaging media export failed for tenant {TenantId}, study {StudyId}, accession {AccessionNumber}, and {InstanceCount} instances with reason {Failure}.",
                tenantId,
                studyId,
                study.AccessionNumber,
                instances.Count,
                ex.Failure);

            return ex.Failure switch
            {
                ImagingMediaExportFailure.IncompleteStudy => StudyMediaExportIncomplete(),
                ImagingMediaExportFailure.ViewerUnavailable => StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new { error = "media_viewer_unavailable", message = "The portable viewer is temporarily unavailable." }),
                ImagingMediaExportFailure.DicomDirectoryFailed => StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new { error = "media_directory_failed", message = "The DICOM media directory could not be generated." }),
                ImagingMediaExportFailure.TemporaryStorageUnavailable => StatusCode(
                    StatusCodes.Status507InsufficientStorage,
                    new { error = "media_storage_unavailable", message = "The media export could not be prepared." }),
                ImagingMediaExportFailure.CapacityExceeded => StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new { error = "media_export_busy", message = "The media export service is busy. Please try again later." }),
                _ => StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new { error = "media_export_failed", message = "The media export could not be completed." }),
            };
        }
    }

    private ConflictObjectResult StudyMediaExportIncomplete() => Conflict(new
    {
        error = "imaging_study_incomplete",
        message = "The complete study cannot currently be exported because one or more DICOM instances are unavailable.",
    });

    private ConflictObjectResult StudyDownloadUnavailable() => Conflict(new
    {
        error = "imaging_study_incomplete",
        message = "The complete study cannot currently be downloaded because one or more DICOM instances are unavailable.",
    });

    [HttpGet("/api/imaging/instances/{instanceId:guid}/file")]
    [Authorize(Policy = "view_clients")]
    [TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
    public async Task<IActionResult> GetInstanceFile(Guid instanceId, CancellationToken cancellationToken)
    {
        var performanceTiming = DicomFilePerformanceMiddleware.GetTiming(HttpContext);
        performanceTiming?.ControllerStarted();

        if (_tenantContext.TenantId == Guid.Empty)
        {
            return Unauthorized("Tenant not resolved.");
        }

        var instanceQueryStopwatch = Stopwatch.StartNew();
        ClientViewerAuthorizationContext? viewerContext = null;
        if (ClientViewerAuthorizationContextHttpContext.TryGetValidatedContext(
                HttpContext,
                out var validatedViewerContext))
        {
            viewerContext = validatedViewerContext;
        }
        ImagingInstance? instance;
        try
        {
            instance = await _db.ImagingInstances
                .AsNoTracking()
                .FirstOrDefaultAsync(i =>
                    i.TenantId == _tenantContext.TenantId &&
                    i.Id == instanceId &&
                    (viewerContext == null || i.ImagingStudyId == viewerContext.ImagingStudyId),
                    cancellationToken);
        }
        finally
        {
            performanceTiming?.RecordInstanceQuery(instanceQueryStopwatch.Elapsed);
        }

        if (instance == null)
        {
            return NotFound(new { error = "imaging_instance_not_found", message = "Imaging instance not found for the current tenant." });
        }

        if (!string.Equals(instance.StorageStatus, ImagingStudyStorageStatuses.LocalAndS3, StringComparison.Ordinal))
        {
            return Conflict(new { error = "imaging_instance_not_available", message = "Imaging instance is not yet available for secure retrieval." });
        }

        if (string.IsNullOrWhiteSpace(instance.S3Bucket) || string.IsNullOrWhiteSpace(instance.S3Key))
        {
            return Conflict(new { error = "imaging_instance_s3_metadata_missing", message = "Imaging instance does not have S3 metadata yet." });
        }

        var bucket = instance.S3Bucket.Trim();
        var key = instance.S3Key.Trim();
        var request = new GetObjectRequest
        {
            BucketName = bucket,
            Key = key
        };

        try
        {
            var s3GetObjectStopwatch = Stopwatch.StartNew();
            GetObjectResponse response;
            try
            {
                response = await _s3Client.GetObjectAsync(request, cancellationToken);
            }
            finally
            {
                performanceTiming?.RecordS3GetObject(s3GetObjectStopwatch.Elapsed);
            }

            var contentType = response.Headers.ContentType ?? "application/octet-stream";
            var fileName = Path.GetFileName(key) ?? $"study-{instanceId}.dcm";

            var fileResult = File(response.ResponseStream, contentType, fileName);
            performanceTiming?.ControllerReturned();
            return fileResult;
        }
        catch (AmazonS3Exception ex)
        {
            _logger.LogError(ex, "S3 read failed for imaging instance {ImagingInstanceId} in bucket {Bucket} key {Key}.", instanceId, bucket, key);
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "s3_read_failed", message = "Unable to retrieve the imaging file from storage." });
        }
    }

    [HttpPost("register")]
    [Authorize(AuthenticationSchemes = PlatformAuthConstants.ImagingGatewayScheme, Policy = PlatformAuthConstants.PolicyImagingGateway)]
    public async Task<IActionResult> Register([FromBody] RegisterImagingStudyRequest request, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId == Guid.Empty)
            return Unauthorized("Tenant not resolved.");

        if (request == null)
            return BadRequest(new { error = "invalid_request", message = "Request body is required." });

        var normalizedAccession = request.AccessionNumber?.Trim().ToUpperInvariant();
        var normalizedStudyUid = request.StudyInstanceUID?.Trim();
        var normalizedModality = request.Modality?.Trim().ToUpperInvariant();
        var normalizedLocalStoragePath = request.LocalStoragePath?.Trim();
        var normalizedSeriesUid = request.SeriesInstanceUID?.Trim();
        var normalizedSopInstanceUid = request.SOPInstanceUID?.Trim();
        var normalizedSopClassUid = request.SOPClassUID?.Trim();
        var normalizedSeriesDescription = string.IsNullOrWhiteSpace(request.SeriesDescription) ? null : request.SeriesDescription.Trim();
        var normalizedLocalFilePath = request.LocalFilePath?.Trim();

        if (string.IsNullOrWhiteSpace(normalizedAccession))
            return BadRequest(new { error = "accession_required", message = "AccessionNumber is required." });

        if (normalizedAccession.Length > 32)
            return BadRequest(new { error = "accession_too_long", message = "AccessionNumber must be at most 32 characters." });

        if (string.IsNullOrWhiteSpace(normalizedStudyUid))
            return BadRequest(new { error = "study_uid_required", message = "StudyInstanceUID is required." });

        if (normalizedStudyUid.Length > 64)
            return BadRequest(new { error = "study_uid_too_long", message = "StudyInstanceUID must be at most 64 characters." });

        if (string.IsNullOrWhiteSpace(normalizedModality))
            return BadRequest(new { error = "modality_required", message = "Modality is required." });

        if (normalizedModality.Length > 16)
            return BadRequest(new { error = "modality_too_long", message = "Modality must be at most 16 characters." });

        if (string.IsNullOrWhiteSpace(normalizedLocalStoragePath))
            return BadRequest(new { error = "local_storage_path_required", message = "LocalStoragePath is required." });

        if (normalizedLocalStoragePath.Length > 1024)
            return BadRequest(new { error = "local_storage_path_too_long", message = "LocalStoragePath must be at most 1024 characters." });

        if (string.IsNullOrWhiteSpace(normalizedSeriesUid))
            return BadRequest(new { error = "series_uid_required", message = "SeriesInstanceUID is required." });

        if (normalizedSeriesUid.Length > 64)
            return BadRequest(new { error = "series_uid_too_long", message = "SeriesInstanceUID must be at most 64 characters." });

        if (string.IsNullOrWhiteSpace(normalizedSopInstanceUid))
            return BadRequest(new { error = "sop_instance_uid_required", message = "SOPInstanceUID is required." });

        if (normalizedSopInstanceUid.Length > 64)
            return BadRequest(new { error = "sop_instance_uid_too_long", message = "SOPInstanceUID must be at most 64 characters." });

        if (string.IsNullOrWhiteSpace(normalizedSopClassUid))
            return BadRequest(new { error = "sop_class_uid_required", message = "SOPClassUID is required." });

        if (normalizedSopClassUid.Length > 64)
            return BadRequest(new { error = "sop_class_uid_too_long", message = "SOPClassUID must be at most 64 characters." });

        if (!string.IsNullOrEmpty(normalizedSeriesDescription) && normalizedSeriesDescription.Length > 256)
            return BadRequest(new { error = "series_description_too_long", message = "SeriesDescription must be at most 256 characters." });

        if (string.IsNullOrWhiteSpace(normalizedLocalFilePath))
            return BadRequest(new { error = "local_file_path_required", message = "LocalFilePath is required." });

        if (normalizedLocalFilePath.Length > 1024)
            return BadRequest(new { error = "local_file_path_too_long", message = "LocalFilePath must be at most 1024 characters." });

        var tenantId = _tenantContext.TenantId;
        var executionStrategy = _db.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync<IActionResult>(async () =>
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

                var imagingOrder = await _db.ImagingOrders
                    .AsNoTracking()
                    .Where(io => io.TenantId == tenantId)
                    .Where(io => io.AccessionNumber == normalizedAccession)
                    .Select(io => new { io.Id, io.ClientId })
                    .FirstOrDefaultAsync(cancellationToken);

                if (imagingOrder == null)
                {
                    return NotFound(new { error = "imaging_order_not_found", message = "No imaging order found for accession number." });
                }

                var studyCreated = false;
                var seriesCreated = false;
                var instanceCreated = false;

                var study = await _db.ImagingStudies
                    .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.StudyInstanceUID == normalizedStudyUid, cancellationToken);

                if (study == null)
                {
                    study = new ImagingStudy
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        ClientId = imagingOrder.ClientId,
                        ImagingOrderId = imagingOrder.Id,
                        AccessionNumber = normalizedAccession,
                        StudyInstanceUID = normalizedStudyUid,
                        Modality = normalizedModality,
                        Status = ImagingStudyStatuses.Received,
                        ReceivedAt = DateTime.UtcNow,
                        LocalStoragePath = normalizedLocalStoragePath,
                        StorageStatus = ImagingStudyStorageStatuses.Local,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = null
                    };

                    _db.ImagingStudies.Add(study);
                    studyCreated = true;
                }
                else if (study.ClientId != imagingOrder.ClientId)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    _logger.LogWarning("ImagingStudy client mismatch for TenantId {TenantId}, StudyInstanceUID {StudyInstanceUID}. Existing ClientId {ExistingClientId}, MatchedOrderClientId {MatchedOrderClientId}.", tenantId, normalizedStudyUid, study.ClientId, imagingOrder.ClientId);
                    return Conflict(new { error = "study_client_mismatch", message = "Existing study belongs to a different client." });
                }

                var series = await _db.ImagingSeries
                    .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.SeriesInstanceUID == normalizedSeriesUid, cancellationToken);

                if (series == null)
                {
                    series = new ImagingSeries
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        ImagingStudyId = study.Id,
                        SeriesInstanceUID = normalizedSeriesUid,
                        Modality = normalizedModality,
                        SeriesNumber = request.SeriesNumber,
                        SeriesDescription = normalizedSeriesDescription,
                        CreatedAt = DateTime.UtcNow
                    };

                    _db.ImagingSeries.Add(series);
                    seriesCreated = true;
                }
                else if (series.ImagingStudyId != study.Id)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    _logger.LogWarning("ImagingSeries study mismatch for TenantId {TenantId}, SeriesInstanceUID {SeriesInstanceUID}. Existing ImagingStudyId {ExistingImagingStudyId}, Resolved ImagingStudyId {ResolvedImagingStudyId}.", tenantId, normalizedSeriesUid, series.ImagingStudyId, study.Id);
                    return Conflict(new { error = "series_study_mismatch", message = "Existing series belongs to a different study." });
                }

                var instance = await _db.ImagingInstances
                    .FirstOrDefaultAsync(i => i.TenantId == tenantId && i.SOPInstanceUID == normalizedSopInstanceUid, cancellationToken);

                if (instance == null)
                {
                    instance = new ImagingInstance
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        ImagingStudyId = study.Id,
                        ImagingSeriesId = series.Id,
                        SOPInstanceUID = normalizedSopInstanceUid,
                        SOPClassUID = normalizedSopClassUid,
                        InstanceNumber = request.InstanceNumber,
                        LocalFilePath = normalizedLocalFilePath,
                        StorageStatus = ImagingStudyStorageStatuses.Local,
                        FileSizeBytes = request.FileSizeBytes,
                        ReceivedAt = DateTime.UtcNow,
                        CreatedAt = DateTime.UtcNow
                    };

                    _db.ImagingInstances.Add(instance);
                    instanceCreated = true;
                }
                else
                {
                    if (instance.ImagingStudyId != study.Id)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        _logger.LogWarning("ImagingInstance study mismatch for TenantId {TenantId}, SOPInstanceUID {SOPInstanceUID}. Existing ImagingStudyId {ExistingImagingStudyId}, Resolved ImagingStudyId {ResolvedImagingStudyId}.", tenantId, normalizedSopInstanceUid, instance.ImagingStudyId, study.Id);
                        return Conflict(new { error = "instance_study_mismatch", message = "Existing instance belongs to a different study." });
                    }

                    if (instance.ImagingSeriesId != series.Id)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        _logger.LogWarning("ImagingInstance series mismatch for TenantId {TenantId}, SOPInstanceUID {SOPInstanceUID}. Existing ImagingSeriesId {ExistingImagingSeriesId}, Resolved ImagingSeriesId {ResolvedImagingSeriesId}.", tenantId, normalizedSopInstanceUid, instance.ImagingSeriesId, series.Id);
                        return Conflict(new { error = "instance_series_mismatch", message = "Existing instance belongs to a different series." });
                    }

                    if (string.Equals(instance.StorageStatus, ImagingStudyStorageStatuses.LocalAndS3, StringComparison.Ordinal))
                    {
                        _logger.LogInformation(
                            "IMAGING_REGISTER_IDEMPOTENT_DUPLICATE TenantId {TenantId} SOPInstanceUID {SOPInstanceUID}",
                            tenantId,
                            normalizedSopInstanceUid);

                        instance.LocalFilePath = normalizedLocalFilePath;
                        instance.FileSizeBytes = request.FileSizeBytes;
                        instance.ReceivedAt = DateTime.UtcNow;
                    }
                    else
                    {
                        instance.LocalFilePath = normalizedLocalFilePath;
                        instance.FileSizeBytes = request.FileSizeBytes;
                        instance.StorageStatus = ImagingStudyStorageStatuses.Local;
                        instance.ReceivedAt = DateTime.UtcNow;
                    }
                }

                try
                {
                    await _db.SaveChangesAsync(cancellationToken);
                    await _technicianWorkSummaryService.AddReceivedStudyWorkItemAsync(
                        imagingOrder.Id,
                        study.Id,
                        cancellationToken);
                    await _db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);

                    return Ok(ToResponse(
                        study,
                        series,
                        instance,
                        studyCreated,
                        seriesCreated,
                        instanceCreated));
                }
                catch (DbUpdateException ex) when (IsExpectedUniqueRace(ex) && attempt == 1)
                {
                    LogPersistenceException(
                        ex,
                        tenantId,
                        normalizedAccession,
                        normalizedStudyUid,
                        normalizedSeriesUid,
                        normalizedSopInstanceUid,
                        attempt,
                        "expected_unique_race_retry");
                    await transaction.RollbackAsync(cancellationToken);
                    _db.ChangeTracker.Clear();
                    continue;
                }
                catch (DbUpdateException ex)
                {
                    LogPersistenceException(
                        ex,
                        tenantId,
                        normalizedAccession,
                        normalizedStudyUid,
                        normalizedSeriesUid,
                        normalizedSopInstanceUid,
                        attempt,
                        "db_update_failure");
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Imaging register failed with non-DB exception. tenantId={TenantId}, accession={AccessionNumber}, studyUid={StudyInstanceUID}, seriesUid={SeriesInstanceUID}, sopUid={SOPInstanceUID}, attempt={Attempt}, exceptionType={ExceptionType}, innerType={InnerType}, message={Message}",
                        tenantId,
                        normalizedAccession,
                        normalizedStudyUid,
                        normalizedSeriesUid,
                        normalizedSopInstanceUid,
                        attempt,
                        ex.GetType().FullName,
                        ex.InnerException?.GetType().FullName,
                        ex.Message);
                    throw;
                }
            }

            // If a concurrent insert happened twice in a row, allow normal error behavior.
            throw new DbUpdateException("Unable to register imaging hierarchy due to concurrent writes.");
        });
    }

    private static RegisterImagingStudyResponse ToResponse(
        ImagingStudy study,
        ImagingSeries series,
        ImagingInstance instance,
        bool studyCreated,
        bool seriesCreated,
        bool instanceCreated)
    {
        return new RegisterImagingStudyResponse(
            study.Id,
            series.Id,
            instance.Id,
            study.TenantId,
            study.ClientId,
            study.ImagingOrderId,
            study.AccessionNumber,
            study.StudyInstanceUID,
            series.SeriesInstanceUID,
            instance.SOPInstanceUID,
            study.Modality,
            studyCreated,
            seriesCreated,
            instanceCreated,
            study.Status,
            instance.StorageStatus,
            studyCreated || seriesCreated || instanceCreated
        );
    }

    private static bool IsExpectedUniqueRace(DbUpdateException ex)
    {
        if (ex.InnerException is PostgresException pg)
        {
            return pg.SqlState == PostgresErrorCodes.UniqueViolation &&
                   (string.Equals(pg.ConstraintName, StudyUidUniqueConstraintName, StringComparison.Ordinal) ||
                    string.Equals(pg.ConstraintName, SeriesUidUniqueConstraintName, StringComparison.Ordinal) ||
                    string.Equals(pg.ConstraintName, SopUidUniqueConstraintName, StringComparison.Ordinal) ||
                    string.Equals(pg.ConstraintName, TechnicianStudyUniqueConstraintName, StringComparison.Ordinal));
        }

        return false;
    }

    private void LogPersistenceException(
        DbUpdateException ex,
        Guid tenantId,
        string accessionNumber,
        string studyInstanceUid,
        string seriesInstanceUid,
        string sopInstanceUid,
        int attempt,
        string stage)
    {
        var postgres = ex.InnerException as PostgresException;
        _logger.LogError(
            ex,
            "Imaging register DB failure. stage={Stage}, tenantId={TenantId}, accession={AccessionNumber}, studyUid={StudyInstanceUID}, seriesUid={SeriesInstanceUID}, sopUid={SOPInstanceUID}, attempt={Attempt}, exceptionType={ExceptionType}, innerType={InnerType}, sqlState={SqlState}, constraint={ConstraintName}, table={TableName}, detail={Detail}, message={Message}, trackedEntities={TrackedEntities}",
            stage,
            tenantId,
            accessionNumber,
            studyInstanceUid,
            seriesInstanceUid,
            sopInstanceUid,
            attempt,
            ex.GetType().FullName,
            ex.InnerException?.GetType().FullName,
            postgres?.SqlState,
            postgres?.ConstraintName,
            postgres?.TableName,
            postgres?.Detail,
            postgres?.MessageText ?? ex.Message,
            DescribeTrackedEntities());
    }

    private string DescribeTrackedEntities()
    {
        var tracked = _db.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => new
            {
                Entity = e.Entity.GetType().Name,
                e.State,
                TenantId = TryReadProperty(e, "TenantId"),
                ImagingStudyId = TryReadProperty(e, "ImagingStudyId"),
                ImagingSeriesId = TryReadProperty(e, "ImagingSeriesId"),
                StudyInstanceUID = TryReadProperty(e, "StudyInstanceUID"),
                SeriesInstanceUID = TryReadProperty(e, "SeriesInstanceUID"),
                SOPInstanceUID = TryReadProperty(e, "SOPInstanceUID")
            })
            .ToList();

        return JsonSerializer.Serialize(tracked);
    }

    private static object? TryReadProperty(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string propertyName)
    {
        try
        {
            return entry.Properties.FirstOrDefault(p => p.Metadata.Name == propertyName)?.CurrentValue;
        }
        catch
        {
            return null;
        }
    }
}
