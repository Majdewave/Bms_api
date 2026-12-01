using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Filters;
using Clienta.Api.Models;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Clienta.Api.Controllers;

[ApiController]
[Route("api/imaging")]
[TypeFilter(typeof(RequireMedicalImagingEntitlementFilter))]
[Authorize(Policy = "manage_appointments")]
public class ImagingInterpretationsController : ControllerBase
{

    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly IEmailService _emailService;
    public ImagingInterpretationsController(
        AppDbContext context,
        ITenantContext tenant,
        IEmailService emailService)
    {
        _context = context;
        _tenant = tenant;
        _emailService = emailService;
    }

    private IQueryable<User> CurrentTenantInterpreters() =>
        from membership in _context.BusinessUsers.IgnoreQueryFilters().AsNoTracking()
        join user in _context.Users.IgnoreQueryFilters().AsNoTracking()
            on membership.UserId equals user.Id
        where membership.TenantId == _tenant.TenantId &&
              membership.IsActive &&
              membership.Role == "Interpreter"
        select user;

    [HttpGet("interpreters")]
    public async Task<IActionResult> GetInterpreters(CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Unauthorized();

        var interpreters = await CurrentTenantInterpreters()
            .OrderBy(user => user.FullName)
            .Select(user => new
            {
                userId = user.Id,
                fullName = user.FullName ?? string.Empty
            })
            .ToListAsync(cancellationToken);

        return Ok(interpreters);
    }
    [HttpPost("orders/{imagingOrderId:guid}/interpretation-request")]
    public async Task<IActionResult> Create(
        Guid imagingOrderId,
        CreateInterpretationRequestRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty || _tenant.UserId == null)
            return Unauthorized();

        var order = await _context.ImagingOrders
            .FirstOrDefaultAsync(order => order.Id == imagingOrderId && order.TenantId == _tenant.TenantId, cancellationToken);
        if (order == null)
            return NotFound();

        var interpreter = await CurrentTenantInterpreters()
            .FirstOrDefaultAsync(user => user.Id == request.AssignedInterpreterId, cancellationToken);
        if (interpreter == null)
            return NotFound();

        var study = await _context.ImagingStudies
            .FirstOrDefaultAsync(candidate =>
                candidate.Id == request.ImagingStudyId &&
                candidate.TenantId == _tenant.TenantId &&
                candidate.ImagingOrderId == order.Id, cancellationToken);
        if (study == null)
            return NotFound();

        if (await _context.InterpretationRequests.AnyAsync(existing => existing.ImagingOrderId == order.Id, cancellationToken))
            return Conflict(new { error = "An interpretation request already exists for this imaging order." });

        var interpretationRequest = new InterpretationRequest
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            ImagingOrderId = order.Id,
            ImagingStudyId = study.Id,
            AssignedInterpreterId = interpreter.Id,
            RequestedByUserId = _tenant.UserId.Value,
            Status = InterpretationRequestStatuses.Pending,
            RequestedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };

        _context.InterpretationRequests.Add(interpretationRequest);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { error = "An interpretation request already exists for this imaging order." });
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(interpreter.Email))
            {
                const string portalUrl = "https://clienta.digitalpenpro.com/interpreter/requests";

                var modalityLabel = GetImagingModalityLabel(order.Modality);
                var subject = $"בדיקת {modalityLabel} חדשה ממתינה לפענוח";

                var body = $@"
            <div dir='rtl' style='font-family:Arial,sans-serif;line-height:1.6'>
                <h2>בדיקה חדשה הוקצתה לך לפענוח</h2>

                <p>שלום {System.Net.WebUtility.HtmlEncode(interpreter.FullName)},</p>

                <p>
                    בדיקת {modalityLabel} חדשה הוקצתה לך לפענוח במערכת Clienta.
                </p>

                <p>
                    לצפייה בבדיקה ולשליחת הפענוח יש להיכנס לפורטל המפענחים.
                </p>

                <p style='margin-top:24px'>
                    <a href='{portalUrl}'
                       style='background:#2563eb;color:#ffffff;padding:10px 18px;
                              text-decoration:none;border-radius:6px;display:inline-block'>
                        כניסה לפורטל הפענוח
                    </a>
                </p>

                <p style='margin-top:24px;font-size:12px;color:#64748b'>
                    מטעמי פרטיות, פרטי המטופל והבדיקה אינם מוצגים בהודעת הדוא״ל.
                </p>
            </div>";

                await _emailService.SendEmailAsync(
                    interpreter.Email,
                    subject,
                    body);
            }

        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"Failed to send interpretation assignment email. " +
                $"RequestId={interpretationRequest.Id}. Error={exception.Message}");
        }


        return CreatedAtAction(nameof(Get), new { imagingOrderId }, ToDto(interpretationRequest, interpreter.FullName));
    }

    [HttpGet("orders/{imagingOrderId:guid}/interpretation-request")]
    public async Task<IActionResult> Get(Guid imagingOrderId, CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Unauthorized();

        var interpretationRequest = await QueryRequests()
            .Where(request => request.ImagingOrderId == imagingOrderId)
            .Select(request => new InterpretationRequestDto(
                request.Id,
                request.ImagingOrderId,
                request.ImagingStudyId,
                request.AssignedInterpreterId,
                _context.Users.IgnoreQueryFilters()
                    .Where(user => user.Id == request.AssignedInterpreterId)
                    .Select(user => user.FullName)
                    .FirstOrDefault() ?? string.Empty,
                _context.InterpretationReports
                    .Where(report =>
                        report.TenantId == _tenant.TenantId &&
                        report.InterpretationRequestId == request.Id)
                    .Select(report => new InterpretationReportDto(
                        report.Id,
                        report.Content,
                        report.CreatedAt,
                        report.UpdatedAt,
                        report.ContentFormat))
                    .FirstOrDefault(),
                request.Status,
                request.RequestedAt,
                request.RequestedByUserId,
                request.StartedAt,
                request.CompletedAt,
                request.CreatedAt,
                request.UpdatedAt,
                _context.InterpretationReportDocuments.Any(document =>
                    document.TenantId == _tenant.TenantId &&
                    document.InterpretationRequestId == request.Id &&
                    document.Version == 1 &&
                    !document.IsDeleted),
                request.SentToClientAt,
                request.SentToClientByUserId))
            .FirstOrDefaultAsync(cancellationToken);

        return interpretationRequest == null ? NotFound() : Ok(interpretationRequest);
    }

    [HttpPatch("interpretation-requests/{requestId:guid}/delivery-status")]
    [Authorize(Roles = "Admin,Manager,Staff")]
    public async Task<IActionResult> UpdateDeliveryStatus(
        Guid requestId,
        UpdateInterpretationDeliveryStatusRequest request,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole("Admin") &&
            !User.IsInRole("Manager") &&
            !User.IsInRole("Staff"))
        {
            return Forbid();
        }
        if (_tenant.TenantId == Guid.Empty || _tenant.UserId == null)
            return Unauthorized();

        var interpretationRequest = await _context.InterpretationRequests
            .FirstOrDefaultAsync(item =>
                item.Id == requestId &&
                item.TenantId == _tenant.TenantId &&
                item.ImagingOrder.TenantId == _tenant.TenantId,
                cancellationToken);
        if (interpretationRequest == null)
            return NotFound();
        if (!string.Equals(
                interpretationRequest.Status,
                InterpretationRequestStatuses.Completed,
                StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { error = "interpretation_not_completed" });
        }

        if (request.IsSent)
        {
            interpretationRequest.SentToClientAt ??= DateTime.UtcNow;
            interpretationRequest.SentToClientByUserId ??= _tenant.UserId.Value;
        }
        else
        {
            interpretationRequest.SentToClientAt = null;
            interpretationRequest.SentToClientByUserId = null;
        }

        await _context.SaveChangesAsync(cancellationToken);

        var updated = await QueryRequests()
            .Where(item => item.Id == requestId)
            .Select(item => new InterpretationRequestDto(
                item.Id,
                item.ImagingOrderId,
                item.ImagingStudyId,
                item.AssignedInterpreterId,
                _context.Users.IgnoreQueryFilters()
                    .Where(user => user.Id == item.AssignedInterpreterId)
                    .Select(user => user.FullName)
                    .FirstOrDefault() ?? string.Empty,
                _context.InterpretationReports
                    .Where(report =>
                        report.TenantId == _tenant.TenantId &&
                        report.InterpretationRequestId == item.Id)
                    .Select(report => new InterpretationReportDto(
                        report.Id,
                        report.Content,
                        report.CreatedAt,
                        report.UpdatedAt,
                        report.ContentFormat))
                    .FirstOrDefault(),
                item.Status,
                item.RequestedAt,
                item.RequestedByUserId,
                item.StartedAt,
                item.CompletedAt,
                item.CreatedAt,
                item.UpdatedAt,
                _context.InterpretationReportDocuments.Any(document =>
                    document.TenantId == _tenant.TenantId &&
                    document.InterpretationRequestId == item.Id &&
                    document.Version == 1 &&
                    !document.IsDeleted),
                item.SentToClientAt,
                item.SentToClientByUserId))
            .FirstAsync(cancellationToken);

        return Ok(updated);
    }

    [HttpDelete("orders/{imagingOrderId:guid}/interpretation-request")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteInterpretationRequest(
    Guid imagingOrderId,
    CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Unauthorized();

        var interpretationRequest = await _context.InterpretationRequests
            .FirstOrDefaultAsync(
                request =>
                    request.ImagingOrderId == imagingOrderId &&
                    request.TenantId == _tenant.TenantId,
                cancellationToken);

        if (interpretationRequest == null)
            return NotFound();

        var reportDocuments = await _context.InterpretationReportDocuments
            .Where(document =>
                document.InterpretationRequestId == interpretationRequest.Id &&
                document.TenantId == _tenant.TenantId)
            .ToListAsync(cancellationToken);

        if (reportDocuments.Count > 0)
            _context.InterpretationReportDocuments.RemoveRange(reportDocuments);

        var reports = await _context.InterpretationReports
            .Where(report =>
                report.InterpretationRequestId == interpretationRequest.Id &&
                report.TenantId == _tenant.TenantId)
            .ToListAsync(cancellationToken);

        if (reports.Count > 0)
            _context.InterpretationReports.RemoveRange(reports);

        _context.InterpretationRequests.Remove(interpretationRequest);

        await _context.SaveChangesAsync(cancellationToken);

        return NoContent();
    }


    [HttpGet("interpretation-requests/{requestId:guid}/report/pdf")]
    public async Task<IActionResult> GetReportPdf(
        Guid requestId,
        [FromQuery] bool download,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Unauthorized();

        var document = await _context.InterpretationRequests
            .AsNoTracking()
            .Where(request =>
                request.Id == requestId &&
                request.TenantId == _tenant.TenantId &&
                request.ImagingOrder.TenantId == _tenant.TenantId)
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

    [HttpGet("interpretation-requests")]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return Unauthorized();

        var requests = await QueryRequests()
            .OrderByDescending(request => request.RequestedAt)
            .Select(request => new InterpretationRequestListItemDto(
                request.Id,
                request.ImagingOrderId,
                request.ImagingStudyId,
                request.ImagingOrder.AccessionNumber,
                request.ImagingOrder.Modality,
                request.ImagingOrder.ClientId,
                request.ImagingOrder.Client.FullName,
                request.AssignedInterpreterId,
                _context.Users.IgnoreQueryFilters()
                    .Where(user => user.Id == request.AssignedInterpreterId)
                    .Select(user => user.FullName)
                    .FirstOrDefault() ?? string.Empty,
                request.Status,
                request.RequestedAt,
                request.StartedAt,
                request.CompletedAt,
                request.SentToClientAt,
                request.SentToClientByUserId))
            .ToListAsync(cancellationToken);

        return Ok(requests);
    }

    private IQueryable<InterpretationRequest> QueryRequests() => _context.InterpretationRequests
        .AsNoTracking()
        .Where(request => request.TenantId == _tenant.TenantId);

    private static string GetImagingModalityLabel(string? modality)
    {
        return modality?.Trim().ToUpperInvariant() switch
        {
            "US" => "אולטרסאונד",
            "DX" or "CR" => "רנטגן",
            _ => "דימות"
        };
    }

    private static InterpretationRequestDto ToDto(InterpretationRequest request, string? assignedInterpreterName) => new(
        request.Id,
        request.ImagingOrderId,
        request.ImagingStudyId,
        request.AssignedInterpreterId,
        assignedInterpreterName ?? string.Empty,
        null,
        request.Status,
        request.RequestedAt,
        request.RequestedByUserId,
        request.StartedAt,
        request.CompletedAt,
        request.CreatedAt,
        request.UpdatedAt,
        false,
        request.SentToClientAt,
        request.SentToClientByUserId);
}
