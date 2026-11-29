using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/imaging/interpretation-overview")]
[Authorize(Policy = "manage_appointments")]
[Authorize(Policy = "view_clients")]
[TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
public sealed class ImagingInterpretationOverviewController : ControllerBase
{
    private const int DefaultPageSize = 25;
    private const int MaximumPageSize = 100;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<ImagingInterpretationOverviewController> _logger;

    public ImagingInterpretationOverviewController(
        AppDbContext db,
        ITenantContext tenantContext,
        ILogger<ImagingInterpretationOverviewController> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] string? period = "today",
        [FromQuery] DateOnly? fromDate = null,
        [FromQuery] DateOnly? toDate = null,
        [FromQuery] string? clientName = null,
        [FromQuery] string? clientIdNumber = null,
        [FromQuery] string? accessionNumber = null,
        [FromQuery] string? status = null,
        [FromQuery] string? modality = null,
        [FromQuery] Guid? interpreterId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.TenantId;
        if (tenantId == Guid.Empty)
            return Unauthorized(new { error = "tenant_not_resolved" });

        if (page < 1 || pageSize < 1 || pageSize > MaximumPageSize ||
            (long)(page - 1) * pageSize > int.MaxValue)
            return BadRequest(new { error = "invalid_pagination" });

        var normalizedPeriod = period?.Trim().ToLowerInvariant() ?? "today";
        if (normalizedPeriod is not ("today" or "yesterday" or "last7days" or "last30days" or "all" or "custom"))
            return BadRequest(new { error = "invalid_period" });

        var normalizedStatus = NormalizeStatus(status);
        if (status is not null && !string.IsNullOrWhiteSpace(status) && normalizedStatus is null)
            return BadRequest(new { error = "invalid_status" });

        if (!TryGetDateRange(normalizedPeriod, fromDate, toDate, out var fromUtc, out var toUtc))
            return BadRequest(new { error = "invalid_date_range" });

        var exams = BuildExamQuery(tenantId);

        if (fromUtc.HasValue)
            exams = exams.Where(item => item.ReceivedAt >= fromUtc.Value);
        if (toUtc.HasValue)
            exams = exams.Where(item => item.ReceivedAt < toUtc.Value);

        var normalizedClientName = clientName?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedClientName))
        {
            var search = normalizedClientName.ToLowerInvariant();
            exams = exams.Where(item => EF.Functions.Like(item.ClientFullName.ToLower(), $"%{search}%"));
        }

        var normalizedClientIdNumber = clientIdNumber?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedClientIdNumber))
        {
            var search = normalizedClientIdNumber.ToLowerInvariant();
            exams = exams.Where(item => item.ClientIdNumber != null &&
                EF.Functions.Like(item.ClientIdNumber.ToLower(), $"%{search}%"));
        }

        var normalizedAccessionNumber = accessionNumber?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedAccessionNumber))
        {
            var search = normalizedAccessionNumber.ToLowerInvariant();
            exams = exams.Where(item => EF.Functions.Like(item.AccessionNumber.ToLower(), $"%{search}%"));
        }

        var normalizedModality = modality?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedModality))
            exams = exams.Where(item => item.Modality == normalizedModality.ToUpperInvariant());

        if (interpreterId.HasValue)
            exams = exams.Where(item => item.InterpreterId == interpreterId.Value);

        var groupedCounts = await exams
            .GroupBy(item => item.OverviewStatus)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        if (groupedCounts.Any(item => item.Status == "Unexpected"))
        {
            _logger.LogError(
                "Unexpected interpretation status found while building the overview for tenant {TenantId}.",
                tenantId);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "unexpected_interpretation_status" });
        }

        var notSentCount = groupedCounts
            .Where(item => item.Status == "NotSent")
            .Select(item => item.Count)
            .FirstOrDefault();
        var pendingCount = groupedCounts
            .Where(item => item.Status == "Pending")
            .Select(item => item.Count)
            .FirstOrDefault();
        var completedCount = groupedCounts
            .Where(item => item.Status == "Completed")
            .Select(item => item.Count)
            .FirstOrDefault();
        var totalExams = notSentCount + pendingCount + completedCount;

        var rows = normalizedStatus is null
            ? exams
            : exams.Where(item => item.OverviewStatus == normalizedStatus);

        var totalCount = await rows.CountAsync(cancellationToken);
        var items = await rows
            .OrderByDescending(item => item.ReceivedAt)
            .ThenBy(item => item.ImagingStudyId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new InterpretationOverviewItemDto(
                item.ImagingOrderId,
                item.ImagingStudyId,
                item.AccessionNumber,
                item.ClientId,
                item.ClientFullName,
                item.ClientIdNumber,
                item.Modality,
                item.ReceivedAt,
                item.OverviewStatus,
                item.InterpretationRequestId,
                item.ActualInterpretationStatus,
                item.RequestedAt,
                item.InterpreterId,
                item.InterpreterName,
                item.CompletedAt,
                item.SentToClientAt,
                item.HasReportPdf))
            .ToListAsync(cancellationToken);

        return Ok(new InterpretationOverviewResponse(
            new InterpretationOverviewSummaryDto(totalExams, notSentCount, pendingCount, completedCount),
            items,
            new InterpretationOverviewPaginationDto(page, pageSize, totalCount)));
    }

    private IQueryable<OverviewExamProjection> BuildExamQuery(Guid tenantId)
    {
        var latestStudyIds = _db.ImagingStudies
            .AsNoTracking()
            .Where(study =>
                study.TenantId == tenantId &&
                study.ImagingOrderId.HasValue &&
                _db.ImagingOrders.Any(order =>
                    order.Id == study.ImagingOrderId &&
                    order.TenantId == tenantId &&
                    order.ClientId == study.ClientId) &&
                _db.Clients.Any(client =>
                    client.Id == study.ClientId &&
                    client.TenantId == tenantId))
            .GroupBy(study => study.ImagingOrderId)
            .Select(group => group
                .OrderByDescending(study => study.ReceivedAt)
                .ThenByDescending(study => study.Id)
                .Select(study => study.Id)
                .First());
        var latestStudies = _db.ImagingStudies
            .AsNoTracking()
            .Where(study => latestStudyIds.Contains(study.Id));

        var tenantOrders = _db.ImagingOrders
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId);
        var tenantClients = _db.Clients
            .AsNoTracking()
            .Where(client => client.TenantId == tenantId);
        var tenantRequests = _db.InterpretationRequests
            .AsNoTracking()
            .Where(request =>
                request.TenantId == tenantId &&
                request.ImagingOrder.TenantId == tenantId &&
                request.ImagingStudy.TenantId == tenantId &&
                request.ImagingStudy.ImagingOrderId == request.ImagingOrderId &&
                request.ImagingStudy.ClientId == request.ImagingOrder.ClientId);

        return
            from study in latestStudies
            join order in tenantOrders on study.ImagingOrderId equals order.Id
            join client in tenantClients on order.ClientId equals client.Id
            join request in tenantRequests on order.Id equals request.ImagingOrderId into requestGroup
            from request in requestGroup.DefaultIfEmpty()
            select new OverviewExamProjection
            {
                ImagingOrderId = order.Id,
                ImagingStudyId = study.Id,
                AccessionNumber = order.AccessionNumber,
                ClientId = client.Id,
                ClientFullName = client.FullName,
                ClientIdNumber = client.IdNumber,
                Modality = order.Modality,
                ReceivedAt = study.ReceivedAt,
                OverviewStatus = request == null
                    ? "NotSent"
                    : request.Status == InterpretationRequestStatuses.Completed
                        ? "Completed"
                        : request.Status == InterpretationRequestStatuses.Pending ||
                          request.Status == InterpretationRequestStatuses.InProgress
                            ? "Pending"
                            : "Unexpected",
                InterpretationRequestId = request == null ? null : request.Id,
                ActualInterpretationStatus = request == null ? null : request.Status,
                RequestedAt = request == null ? null : request.RequestedAt,
                InterpreterId = request == null ? null : request.AssignedInterpreterId,
                InterpreterName = request == null
                    ? null
                    : _db.Users
                        .Where(user => user.Id == request.AssignedInterpreterId)
                        .Select(user => user.FullName)
                        .FirstOrDefault(),
                CompletedAt = request == null ? null : request.CompletedAt,
                SentToClientAt = request == null ? null : request.SentToClientAt,
                HasReportPdf = request != null &&
                    _db.InterpretationReports.Any(report =>
                        report.TenantId == tenantId &&
                        report.InterpretationRequestId == request.Id &&
                        _db.InterpretationReportDocuments.Any(document =>
                            document.TenantId == tenantId &&
                            document.InterpretationRequestId == request.Id &&
                            document.InterpretationReportId == report.Id &&
                            document.Version == 1 &&
                            !document.IsDeleted))
            };
    }

    private static string? NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return null;

        return status.Trim().ToLowerInvariant() switch
        {
            "notsent" => "NotSent",
            "pending" => "Pending",
            "completed" => "Completed",
            _ => null
        };
    }

    private static bool TryGetDateRange(
        string period,
        DateOnly? fromDate,
        DateOnly? toDate,
        out DateTime? fromUtc,
        out DateTime? toUtc)
    {
        fromUtc = null;
        toUtc = null;
        var today = BusinessTimeZoneResolver.ToLocalDate(DateTime.UtcNow);

        DateOnly? firstDate = period switch
        {
            "today" => today,
            "yesterday" => today.AddDays(-1),
            "last7days" => today.AddDays(-6),
            "last30days" => today.AddDays(-29),
            "custom" => fromDate,
            "all" => null,
            _ => null
        };
        DateOnly? lastDate = period switch
        {
            "today" or "last7days" or "last30days" => today,
            "yesterday" => today.AddDays(-1),
            "custom" => toDate,
            "all" => null,
            _ => null
        };

        if (period == "custom" &&
            (!fromDate.HasValue || !toDate.HasValue || fromDate.Value > toDate.Value ||
             toDate.Value == DateOnly.MaxValue))
        {
            return false;
        }

        if (!firstDate.HasValue || !lastDate.HasValue)
            return period == "all";

        var timeZone = BusinessTimeZoneResolver.Resolve();
        fromUtc = TimeZoneInfo.ConvertTimeToUtc(
            firstDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            timeZone);
        toUtc = TimeZoneInfo.ConvertTimeToUtc(
            lastDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            timeZone);
        return true;
    }

    private sealed class OverviewExamProjection
    {
        public Guid ImagingOrderId { get; init; }
        public Guid ImagingStudyId { get; init; }
        public string AccessionNumber { get; init; } = string.Empty;
        public Guid ClientId { get; init; }
        public string ClientFullName { get; init; } = string.Empty;
        public string? ClientIdNumber { get; init; }
        public string Modality { get; init; } = string.Empty;
        public DateTime ReceivedAt { get; init; }
        public string OverviewStatus { get; init; } = string.Empty;
        public Guid? InterpretationRequestId { get; init; }
        public string? ActualInterpretationStatus { get; init; }
        public DateTime? RequestedAt { get; init; }
        public Guid? InterpreterId { get; init; }
        public string? InterpreterName { get; init; }
        public DateTime? CompletedAt { get; init; }
        public DateTime? SentToClientAt { get; init; }
        public bool HasReportPdf { get; init; }
    }
}
