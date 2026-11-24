using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Services;

public interface IWorkSummaryOverviewService
{
    Task<WorkSummaryOverviewResponse> GetOverviewAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken,
        bool includeStaffAttendance = true,
        bool includeMedicalImaging = true);
}

public sealed class WorkSummaryOverviewService : IWorkSummaryOverviewService
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly ITechnicianWorkSummaryService _technicianWork;

    public WorkSummaryOverviewService(
        AppDbContext context,
        ITenantContext tenant,
        ITechnicianWorkSummaryService technicianWork)
    {
        _context = context;
        _tenant = tenant;
        _technicianWork = technicianWork;
    }

    public async Task<WorkSummaryOverviewResponse> GetOverviewAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken,
        bool includeStaffAttendance = true,
        bool includeMedicalImaging = true)
    {
        var from = fromUtc.UtcDateTime;
        var to = toUtc.UtcDateTime;
        var businessUsers = await _context.BusinessUsers
            .AsNoTracking()
            .Where(member => member.TenantId == _tenant.TenantId)
            .Select(member => new
            {
                member.User.Id,
                member.User.FullName,
                member.User.Email,
                member.User.Role,
                member.User.RoleLabel,
                member.User.IsActive,
            })
            .ToListAsync(cancellationToken);
        var ownerUserId = await _context.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.OwnerUserId)
            .FirstOrDefaultAsync(cancellationToken);
        if (ownerUserId.HasValue && businessUsers.All(user => user.Id != ownerUserId.Value))
        {
            var owner = await _context.Users
                .AsNoTracking()
                .Where(user => user.Id == ownerUserId.Value && user.TenantId == _tenant.TenantId)
                .Select(user => new
                {
                    user.Id,
                    user.FullName,
                    user.Email,
                    user.Role,
                    user.RoleLabel,
                    user.IsActive,
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (owner != null)
                businessUsers.Add(owner);
        }
        var users = businessUsers
            .Select(user => new
            {
                user.Id,
                FullName = user.FullName ?? user.Email,
                user.Email,
                Role = StaffMembershipRules.GetWorkSummaryRole(user.Role),
                user.RoleLabel,
                user.IsActive,
            })
            .Where(user =>
                user.Role == "Staff"
                    ? includeStaffAttendance && user.IsActive
                    : includeMedicalImaging && (user.Role is "Interpreter" or "Technician"))
            .GroupBy(user => user.Id)
            .Select(group => group.First())
            .OrderBy(user => user.FullName)
            .ThenBy(user => user.Email)
            .ToArray();

        var staffIds = users.Where(user => user.Role == "Staff").Select(user => user.Id).ToArray();
        var interpreterIds = users.Where(user => user.Role == "Interpreter").Select(user => user.Id).ToArray();
        var technicianIds = users.Where(user => user.Role == "Technician").Select(user => user.Id).ToArray();
        var attendanceIds = staffIds.Concat(technicianIds).ToArray();

        var sessions = attendanceIds.Length == 0
            ? new List<SessionPeriodData>()
            : await _context.StaffWorkSessions
                .AsNoTracking()
                .Where(session =>
                    session.TenantId == _tenant.TenantId &&
                    attendanceIds.Contains(session.UserId) &&
                    session.ClockOutAt.HasValue &&
                    session.ClockInAt < to &&
                    session.ClockOutAt.Value > from)
                .Select(session => new SessionPeriodData(
                    session.UserId,
                    session.ClockInAt,
                    session.ClockOutAt!.Value))
                .ToListAsync(cancellationToken);

        var openSessions = attendanceIds.Length == 0
            ? new List<OpenSessionData>()
            : await _context.StaffWorkSessions
                .AsNoTracking()
                .Where(session =>
                    session.TenantId == _tenant.TenantId &&
                    attendanceIds.Contains(session.UserId) &&
                    session.ClockOutAt == null)
                .Select(session => new OpenSessionData(session.UserId, session.ClockInAt))
                .ToListAsync(cancellationToken);

        var nowUtc = DateTime.UtcNow;
        var staffConfigurationCutoff = to > nowUtc ? to : nowUtc.AddTicks(1);
        var staffConfigurations = staffIds.Length == 0
            ? new List<StaffPayrollConfiguration>()
            : await _context.StaffPayrollConfigurations
                .AsNoTracking()
                .Where(configuration =>
                    configuration.TenantId == _tenant.TenantId &&
                    staffIds.Contains(configuration.StaffUserId) &&
                    configuration.EffectiveAt < staffConfigurationCutoff)
                .OrderBy(configuration => configuration.EffectiveAt)
                .ToListAsync(cancellationToken);

        var workItems = interpreterIds.Length == 0
            ? new List<WorkItemPeriodData>()
            : await _context.InterpreterWorkItems
                .AsNoTracking()
                .Where(item =>
                    item.TenantId == _tenant.TenantId &&
                    interpreterIds.Contains(item.InterpreterUserId) &&
                    item.CompletedAt >= from &&
                    item.CompletedAt < to)
                .Select(item => new WorkItemPeriodData(
                    item.InterpreterUserId,
                    item.PayrollModality,
                    item.RateAmount,
                    item.Currency))
                .ToListAsync(cancellationToken);

        var technicianSummaries = new Dictionary<Guid, TechnicianWorkSummaryResponse>();
        foreach (var technicianId in technicianIds)
        {
            var summary = await _technicianWork.GetSummaryAsync(
                technicianId,
                fromUtc,
                toUtc,
                cancellationToken);
            if (summary != null)
                technicianSummaries[technicianId] = summary;
        }

        var sessionsByUser = sessions
            .GroupBy(session => session.UserId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var openSessionByUser = openSessions
            .GroupBy(session => session.UserId)
            .ToDictionary(group => group.Key, group => group.First());
        var workItemsByUser = workItems
            .GroupBy(item => item.InterpreterUserId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var staffConfigurationsByUser = staffConfigurations
            .GroupBy(configuration => configuration.StaffUserId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<StaffPayrollConfiguration>)group.ToArray());

        var members = users.Select(user =>
        {
            if (user.Role == "Staff" || user.Role == "Technician")
            {
                var userSessions = sessionsByUser.TryGetValue(user.Id, out var foundSessions)
                    ? foundSessions
                    : Array.Empty<SessionPeriodData>();
                var workDates = userSessions
                    .SelectMany(session => BusinessTimeZoneResolver.GetWorkDates(
                        session.ClockInAt,
                        session.ClockOutAt,
                        from,
                        to))
                    .Distinct()
                    .Count();
                var totalWorkedMinutes = WorkSessionDuration.RoundMinutes(userSessions.Sum(session =>
                    WorkSessionDuration.GetElapsedMinutes(session.ClockInAt, session.ClockOutAt)));
                var openSession = openSessionByUser.TryGetValue(user.Id, out var foundOpenSession)
                    ? foundOpenSession
                    : null;

                if (user.Role == "Staff")
                {
                    var configs = staffConfigurationsByUser.GetValueOrDefault(user.Id)
                        ?? Array.Empty<StaffPayrollConfiguration>();
                    var staffSessions = userSessions
                        .Select(session => new StaffWorkSession
                        {
                            UserId = session.UserId,
                            ClockInAt = session.ClockInAt,
                            ClockOutAt = session.ClockOutAt,
                        })
                        .ToArray();
                    var currentConfiguration = configs
                        .Where(configuration => configuration.EffectiveAt <= nowUtc)
                        .LastOrDefault();
                    var payable = StaffWorkSessionService.CalculateStaffPayable(
                        staffSessions,
                        configs);
                    return new WorkSummaryOverviewMemberResponse(
                        user.Id,
                        user.FullName,
                        user.Role,
                        workDates,
                        userSessions.Length,
                        totalWorkedMinutes,
                        openSession != null,
                        openSession == null ? null : StaffWorkSessionService.ToUtcOffset(openSession.ClockInAt),
                        null,
                        null,
                        null,
                        null,
                        null,
                        payable,
                        RoleLabel: user.RoleLabel,
                        HourlyRate: currentConfiguration?.HourlyRate,
                        HourlyRateCurrency: currentConfiguration?.Currency);
                }

                var technicianSummary = technicianSummaries.GetValueOrDefault(user.Id);
                return new WorkSummaryOverviewMemberResponse(
                    user.Id,
                    user.FullName,
                    user.Role,
                    workDates,
                    userSessions.Length,
                    totalWorkedMinutes,
                    openSession != null,
                    openSession == null ? null : StaffWorkSessionService.ToUtcOffset(openSession.ClockInAt),
                    null,
                    null,
                    null,
                    technicianSummary?.CountsByPayrollModality
                        .FirstOrDefault(item => item.PayrollModality == "XRay")?.Count ?? 0,
                    technicianSummary?.CountsByPayrollModality
                        .FirstOrDefault(item => item.PayrollModality == "US")?.Count ?? 0,
                    technicianSummary?.PayableByCurrency ?? Array.Empty<InterpreterPayableTotalResponse>(),
                    technicianSummary?.TotalExaminations ?? 0,
                    technicianSummary?.ExaminationsWithRate ?? 0,
                    technicianSummary?.ExaminationsWithoutRate ?? 0,
                    user.RoleLabel,
                    technicianSummary?.PaymentMethod,
                    technicianSummary?.HourlyRate,
                    technicianSummary?.HourlyRateCurrency);
            }

            if (user.Role == "Interpreter")
            {
                var userWorkItems = workItemsByUser.TryGetValue(user.Id, out var foundWorkItems)
                    ? foundWorkItems
                    : Array.Empty<WorkItemPeriodData>();
                var withRate = userWorkItems.Where(item => item.RateAmount.HasValue).ToArray();
                return new WorkSummaryOverviewMemberResponse(
                    user.Id,
                    user.FullName,
                    user.Role,
                    null,
                    null,
                    null,
                    null,
                    null,
                    userWorkItems.Length,
                    withRate.Length,
                    userWorkItems.Length - withRate.Length,
                    userWorkItems.Count(item => item.PayrollModality == "XRay"),
                    userWorkItems.Count(item => item.PayrollModality == "US"),
                    GetPayableTotals(withRate.Select(item => (item.RateAmount, item.Currency))),
                    RoleLabel: user.RoleLabel);
            }

            return new WorkSummaryOverviewMemberResponse(
                user.Id,
                user.FullName,
                user.Role,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                Array.Empty<InterpreterPayableTotalResponse>(),
                RoleLabel: user.RoleLabel);
        }).ToArray();

        var interpreterWork = workItems.ToArray();
        var totalWithRate = interpreterWork.Where(item => item.RateAmount.HasValue).ToArray();
        return new WorkSummaryOverviewResponse(
            fromUtc.ToUniversalTime(),
            toUtc.ToUniversalTime(),
            members.Length,
            members.Where(member => member.Role is "Staff" or "Technician").Sum(member => member.WorkingDays ?? 0),
            members.Where(member => member.Role is "Staff" or "Technician").Sum(member => member.CompletedSessions ?? 0),
            WorkSessionDuration.RoundMinutes(sessions.Sum(session =>
                WorkSessionDuration.GetElapsedMinutes(session.ClockInAt, session.ClockOutAt))),
            interpreterWork.Length,
            totalWithRate.Length,
            interpreterWork.Length - totalWithRate.Length,
            GetPayableTotals(totalWithRate.Select(item => (item.RateAmount, item.Currency))),
            members);
    }

    private static IReadOnlyList<InterpreterPayableTotalResponse> GetPayableTotals(
        IEnumerable<(decimal? RateAmount, string? Currency)> items) =>
        items
            .Where(item => item.RateAmount.HasValue)
            .GroupBy(item => item.Currency ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key)
            .Select(group => new InterpreterPayableTotalResponse(
                group.Key,
                group.Sum(item => item.RateAmount!.Value)))
            .ToArray();

    private sealed record SessionPeriodData(Guid UserId, DateTime ClockInAt, DateTime ClockOutAt);
    private sealed record OpenSessionData(Guid UserId, DateTime ClockInAt);
    private sealed record WorkItemPeriodData(Guid InterpreterUserId, string? PayrollModality, decimal? RateAmount, string? Currency);
}
