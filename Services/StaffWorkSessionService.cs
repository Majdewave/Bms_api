using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Services;

public sealed record ClockInOutcome(bool IsEligible, StaffWorkSession? ExistingSession, StaffWorkSession? NewSession);
public sealed record StaffSessionCorrectionOutcome(StaffWorkSession? Session, bool HasConflictingOpenSession);

public interface IStaffWorkSessionService
{
    Task<string?> GetAttendanceRoleAsync(
        Guid userId,
        bool requireActive,
        CancellationToken cancellationToken);
    Task<ClockInOutcome> ClockInAsync(CancellationToken cancellationToken);
    Task<StaffWorkSession?> ClockOutAsync(CancellationToken cancellationToken);
    Task<StaffWorkSession?> GetOpenSessionAsync(CancellationToken cancellationToken);
    Task<ClockInOutcome> StartForUserAsync(Guid userId, string role, CancellationToken cancellationToken);
    Task<StaffWorkSession?> EndForUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkAttendanceMemberResponse>> GetRosterAsync(
        string role,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken);
    Task<StaffSessionCorrectionOutcome> CorrectAsync(
        Guid sessionId,
        DateTimeOffset clockInAt,
        DateTimeOffset? clockOutAt,
        string reason,
        CancellationToken cancellationToken);
    Task<StaffHoursSummaryResponse?> GetHoursSummaryAsync(
        Guid staffUserId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken);
    Task<StaffPayrollConfigurationResponse?> GetPayrollConfigurationAsync(
        Guid staffUserId,
        CancellationToken cancellationToken);
    Task<StaffPayrollConfigurationResponse?> SetPayrollConfigurationAsync(
        Guid staffUserId,
        decimal? hourlyRate,
        CancellationToken cancellationToken);
}

public sealed class StaffWorkSessionService : IStaffWorkSessionService
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;

    public StaffWorkSessionService(AppDbContext context, ITenantContext tenant)
    {
        _context = context;
        _tenant = tenant;
    }

    public async Task<string?> GetAttendanceRoleAsync(
        Guid userId,
        bool requireActive,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return null;

        var member = await _context.BusinessUsers
            .AsNoTracking()
            .Where(member =>
                member.TenantId == _tenant.TenantId &&
                member.UserId == userId &&
                (!requireActive || member.User.IsActive))
            .Select(member => new { member.User.Role })
            .FirstOrDefaultAsync(cancellationToken);

        if (member != null)
            return StaffMembershipRules.GetAttendanceRole(member.Role);

        var ownerUserId = await _context.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.OwnerUserId)
            .FirstOrDefaultAsync(cancellationToken);
        if (ownerUserId != userId)
            return null;

        var ownerRole = await _context.Users
            .AsNoTracking()
            .Where(user =>
                user.Id == userId &&
                user.TenantId == _tenant.TenantId &&
                (!requireActive || user.IsActive))
            .Select(user => user.Role)
            .FirstOrDefaultAsync(cancellationToken);
        return ownerRole == null ? null : StaffMembershipRules.GetAttendanceRole(ownerRole);
    }

    public async Task<ClockInOutcome> ClockInAsync(CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty || !_tenant.UserId.HasValue)
            return new ClockInOutcome(false, null, null);

        var userId = _tenant.UserId.Value;
        var isEligible = await GetAttendanceRoleAsync(userId, true, cancellationToken) == "Staff";

        if (!isEligible)
            return new ClockInOutcome(false, null, null);

        var existing = await _context.StaffWorkSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(session =>
                session.TenantId == _tenant.TenantId &&
                session.UserId == userId &&
                session.ClockOutAt == null,
                cancellationToken);

        if (existing != null)
            return new ClockInOutcome(true, existing, null);

        var now = DateTime.UtcNow;
        var session = new StaffWorkSession
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            UserId = userId,
            ClockInAt = now,
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _context.StaffWorkSessions.Add(session);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            return new ClockInOutcome(true, null, session);
        }
        catch (DbUpdateException)
        {
            _context.Entry(session).State = EntityState.Detached;
            var concurrentOpenSession = await _context.StaffWorkSessions
                .AsNoTracking()
                .FirstOrDefaultAsync(existingSession =>
                    existingSession.TenantId == _tenant.TenantId &&
                    existingSession.UserId == userId &&
                    existingSession.ClockOutAt == null,
                    cancellationToken);
            if (concurrentOpenSession != null)
                return new ClockInOutcome(true, concurrentOpenSession, null);

            throw;
        }
    }

        public async Task<ClockInOutcome> StartForUserAsync(
            Guid userId,
            string role,
            CancellationToken cancellationToken)
        {
            if (_tenant.TenantId == Guid.Empty || !_tenant.UserId.HasValue ||
                (role != "Staff" && role != "Technician"))
            {
                return new ClockInOutcome(false, null, null);
            }

            var isEligible = await GetAttendanceRoleAsync(userId, true, cancellationToken) == role;
            if (!isEligible)
                return new ClockInOutcome(false, null, null);

            var existing = await _context.StaffWorkSessions
                .AsNoTracking()
                .FirstOrDefaultAsync(session =>
                    session.TenantId == _tenant.TenantId &&
                    session.UserId == userId &&
                    session.ClockOutAt == null,
                    cancellationToken);
            if (existing != null)
                return new ClockInOutcome(true, existing, null);

            var now = DateTime.UtcNow;
            var session = new StaffWorkSession
            {
                Id = Guid.NewGuid(),
                TenantId = _tenant.TenantId,
                UserId = userId,
                ClockInAt = now,
                CreatedByUserId = _tenant.UserId.Value,
                CreatedAt = now,
                UpdatedAt = now,
            };
            _context.StaffWorkSessions.Add(session);

            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return new ClockInOutcome(true, null, session);
            }
            catch (DbUpdateException)
            {
                _context.Entry(session).State = EntityState.Detached;
                var concurrentOpenSession = await _context.StaffWorkSessions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(existingSession =>
                        existingSession.TenantId == _tenant.TenantId &&
                        existingSession.UserId == userId &&
                        existingSession.ClockOutAt == null,
                        cancellationToken);
                if (concurrentOpenSession != null)
                    return new ClockInOutcome(true, concurrentOpenSession, null);

                throw;
            }
        }

        public async Task<StaffWorkSession?> EndForUserAsync(
            Guid userId,
            CancellationToken cancellationToken)
        {
            if (_tenant.TenantId == Guid.Empty || !_tenant.UserId.HasValue)
                return null;

            var sessionId = await _context.StaffWorkSessions
                .Where(session =>
                    session.TenantId == _tenant.TenantId &&
                    session.UserId == userId &&
                    session.ClockOutAt == null)
                .Select(session => (Guid?)session.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (!sessionId.HasValue)
                return null;

            var now = DateTime.UtcNow;
            var updatedCount = await _context.StaffWorkSessions
                .Where(session =>
                    session.Id == sessionId.Value &&
                    session.TenantId == _tenant.TenantId &&
                    session.UserId == userId &&
                    session.ClockOutAt == null)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(session => session.ClockOutAt, now)
                    .SetProperty(session => session.ClockOutByUserId, _tenant.UserId.Value)
                    .SetProperty(session => session.UpdatedAt, now),
                    cancellationToken);
            if (updatedCount == 0)
                return null;

            return await _context.StaffWorkSessions
                .AsNoTracking()
                .FirstOrDefaultAsync(session =>
                    session.Id == sessionId.Value &&
                    session.TenantId == _tenant.TenantId &&
                    session.UserId == userId,
                    cancellationToken);
        }

        public async Task<IReadOnlyList<WorkAttendanceMemberResponse>> GetRosterAsync(
            string role,
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            CancellationToken cancellationToken)
        {
            if (_tenant.TenantId == Guid.Empty || fromUtc >= toUtc ||
                (role != "Staff" && role != "Technician"))
            {
                return Array.Empty<WorkAttendanceMemberResponse>();
            }

            var (from, to) = BusinessTimeZoneResolver.GetBusinessDayUtcRange(DateTime.UtcNow);
            var businessUsers = await _context.BusinessUsers
                .AsNoTracking()
                .Where(member =>
                    member.TenantId == _tenant.TenantId &&
                    member.User.IsActive)
                .Select(member => new
                {
                    member.User.Id,
                    FullName = member.User.FullName ?? member.User.Email,
                    member.User.Role,
                    member.User.RoleLabel,
                })
                .ToListAsync(cancellationToken);
            var members = businessUsers
                .Select(member => new RosterMember(
                    member.Id,
                    member.FullName,
                    member.Role,
                    member.RoleLabel))
                .ToList();
            var ownerUserId = await _context.Tenants
                .AsNoTracking()
                .Where(tenant => tenant.Id == _tenant.TenantId)
                .Select(tenant => tenant.OwnerUserId)
                .FirstOrDefaultAsync(cancellationToken);
            if (ownerUserId.HasValue && members.All(member => member.Id != ownerUserId.Value))
            {
                var owner = await _context.Users
                    .AsNoTracking()
                    .Where(user =>
                        user.Id == ownerUserId.Value &&
                        user.TenantId == _tenant.TenantId &&
                        user.IsActive)
                    .Select(user => new
                    {
                        user.Id,
                        FullName = user.FullName ?? user.Email,
                        user.Role,
                        user.RoleLabel,
                    })
                    .FirstOrDefaultAsync(cancellationToken);
                if (owner != null)
                {
                    members.Add(new RosterMember(
                        owner.Id,
                        owner.FullName,
                        owner.Role,
                        owner.RoleLabel));
                }
            }
            var eligibleMembers = members
                .Where(member => StaffMembershipRules.GetAttendanceRole(member.Role) == role)
                .GroupBy(member => member.Id)
                .Select(group => group.First())
                .OrderBy(member => member.FullName)
                .ThenBy(member => member.Id)
                .ToArray();
            if (eligibleMembers.Length == 0)
                return Array.Empty<WorkAttendanceMemberResponse>();

            var memberIds = eligibleMembers.Select(member => member.Id).ToArray();
            var sessions = await _context.StaffWorkSessions
                .AsNoTracking()
                .Where(session =>
                    session.TenantId == _tenant.TenantId &&
                    memberIds.Contains(session.UserId) &&
                    session.ClockOutAt.HasValue &&
                    session.ClockInAt < to &&
                    session.ClockOutAt.Value > from)
                .Select(session => new
                {
                    session.UserId,
                    session.ClockInAt,
                    ClockOutAt = session.ClockOutAt!.Value,
                })
                .ToListAsync(cancellationToken);
            var openSessions = await _context.StaffWorkSessions
                .AsNoTracking()
                .Where(session =>
                    session.TenantId == _tenant.TenantId &&
                    memberIds.Contains(session.UserId) &&
                    session.ClockOutAt == null)
                .Select(session => new { session.UserId, session.Id, session.ClockInAt })
                .ToListAsync(cancellationToken);
            var completedMinutes = sessions
                .GroupBy(session => session.UserId)
                .ToDictionary(
                    group => group.Key,
                    group => WorkSessionDuration.RoundMinutes(group.Sum(session =>
                        WorkSessionDuration.GetElapsedMinutes(session.ClockInAt, session.ClockOutAt))));
            var openByUser = openSessions.ToDictionary(session => session.UserId);

            return eligibleMembers.Select(member =>
            {
                var open = openByUser.GetValueOrDefault(member.Id);
                return new WorkAttendanceMemberResponse(
                    member.Id,
                    member.FullName,
                    role,
                    open != null,
                    open == null ? null : ToUtcOffset(open.ClockInAt),
                    open?.Id,
                    completedMinutes.GetValueOrDefault(member.Id),
                    member.RoleLabel);
            }).ToArray();
        }

    public async Task<StaffWorkSession?> ClockOutAsync(CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty || !_tenant.UserId.HasValue)
            return null;

        var userId = _tenant.UserId.Value;
        var sessionId = await _context.StaffWorkSessions
            .Where(session =>
                session.TenantId == _tenant.TenantId &&
                session.UserId == userId &&
                session.ClockOutAt == null)
            .Select(session => (Guid?)session.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (!sessionId.HasValue)
            return null;

        var now = DateTime.UtcNow;
        var updatedCount = await _context.StaffWorkSessions
            .Where(session =>
                session.Id == sessionId.Value &&
                session.TenantId == _tenant.TenantId &&
                session.UserId == userId &&
                session.ClockOutAt == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(session => session.ClockOutAt, now)
                .SetProperty(session => session.ClockOutByUserId, userId)
                .SetProperty(session => session.UpdatedAt, now),
                cancellationToken);

        if (updatedCount == 0)
            return null;

        return await _context.StaffWorkSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(session =>
                session.Id == sessionId.Value &&
                session.TenantId == _tenant.TenantId &&
                session.UserId == userId,
                cancellationToken);
    }

    public Task<StaffWorkSession?> GetOpenSessionAsync(CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty || !_tenant.UserId.HasValue)
            return Task.FromResult<StaffWorkSession?>(null);

        var userId = _tenant.UserId.Value;
        return _context.StaffWorkSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(session =>
                session.TenantId == _tenant.TenantId &&
                session.UserId == userId &&
                session.ClockOutAt == null,
                cancellationToken);
    }

    public async Task<StaffSessionCorrectionOutcome> CorrectAsync(
        Guid sessionId,
        DateTimeOffset clockInAt,
        DateTimeOffset? clockOutAt,
        string reason,
        CancellationToken cancellationToken)
    {
        var session = await _context.StaffWorkSessions.FirstOrDefaultAsync(
            item => item.Id == sessionId && item.TenantId == _tenant.TenantId,
            cancellationToken);
        if (session == null)
            return new StaffSessionCorrectionOutcome(null, false);

        if (!clockOutAt.HasValue)
        {
            var otherOpenSessionExists = await _context.StaffWorkSessions.AnyAsync(item =>
                item.TenantId == _tenant.TenantId &&
                item.UserId == session.UserId &&
                item.Id != session.Id &&
                item.ClockOutAt == null,
                cancellationToken);
            if (otherOpenSessionExists)
                return new StaffSessionCorrectionOutcome(null, true);
        }

        var now = DateTime.UtcNow;
        session.ClockInAt = clockInAt.UtcDateTime;
        session.ClockOutAt = clockOutAt?.UtcDateTime;
        session.ClockOutByUserId = clockOutAt.HasValue ? _tenant.UserId : null;
        session.LastCorrectedByUserId = _tenant.UserId;
        session.LastCorrectedAt = now;
        session.CorrectionReason = reason.Trim();
        session.UpdatedAt = now;
        await _context.SaveChangesAsync(cancellationToken);
        return new StaffSessionCorrectionOutcome(session, false);
    }

    public async Task<StaffHoursSummaryResponse?> GetHoursSummaryAsync(
        Guid staffUserId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty ||
            fromUtc >= toUtc ||
            await GetAttendanceRoleAsync(staffUserId, false, cancellationToken) == null)
        {
            return null;
        }

        var from = fromUtc.UtcDateTime;
        var to = toUtc.UtcDateTime;
        var sessions = await _context.StaffWorkSessions
            .AsNoTracking()
            .Where(session =>
                session.TenantId == _tenant.TenantId &&
                session.UserId == staffUserId &&
                session.ClockOutAt.HasValue &&
                session.ClockInAt < to &&
                session.ClockOutAt.Value > from)
            .OrderBy(session => session.ClockInAt)
            .ToListAsync(cancellationToken);

        var nowUtc = DateTime.UtcNow;
        var configurationCutoff = to > nowUtc ? to : nowUtc.AddTicks(1);
        var allConfigurations = await _context.StaffPayrollConfigurations
            .AsNoTracking()
            .Where(configuration =>
                configuration.TenantId == _tenant.TenantId &&
                configuration.StaffUserId == staffUserId &&
                configuration.EffectiveAt < configurationCutoff)
            .OrderBy(configuration => configuration.EffectiveAt)
            .ToListAsync(cancellationToken);
        var currentConfiguration = allConfigurations
            .Where(configuration => configuration.EffectiveAt <= nowUtc)
            .LastOrDefault();
        var currency = await _context.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.Currency)
            .FirstOrDefaultAsync(cancellationToken) ?? "ILS";
        var workDates = new HashSet<DateOnly>();
        var items = sessions.Select(session =>
        {
            var clockOut = session.ClockOutAt!.Value;
            var workedMinutes = WorkSessionDuration.GetRoundedElapsedMinutes(session.ClockInAt, clockOut);
            foreach (var date in BusinessTimeZoneResolver.GetWorkDates(
                session.ClockInAt,
                clockOut,
                from,
                to))
            {
                workDates.Add(date);
            }
            return new StaffWorkSessionSummaryItemResponse(
                session.Id,
                BusinessTimeZoneResolver.ToLocalDate(session.ClockInAt),
                ToUtcOffset(session.ClockInAt),
                ToUtcOffset(clockOut),
                workedMinutes);
        }).ToArray();

        var payable = CalculateStaffPayable(sessions, allConfigurations);

        return new StaffHoursSummaryResponse(
            staffUserId,
            fromUtc.ToUniversalTime(),
            toUtc.ToUniversalTime(),
            items,
            items.Length,
            workDates.Count,
            WorkSessionDuration.RoundMinutes(sessions.Sum(session =>
                WorkSessionDuration.GetElapsedMinutes(session.ClockInAt, session.ClockOutAt!.Value))),
            currentConfiguration?.HourlyRate,
            currentConfiguration?.Currency ?? currency,
            payable);
    }

    public async Task<StaffPayrollConfigurationResponse?> GetPayrollConfigurationAsync(
        Guid staffUserId,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty)
            return null;

        var isStaff = await GetAttendanceRoleAsync(staffUserId, true, cancellationToken) == "Staff";
        if (!isStaff)
            return null;

        var configuration = await _context.StaffPayrollConfigurations
            .AsNoTracking()
            .Where(item =>
                item.TenantId == _tenant.TenantId &&
                item.StaffUserId == staffUserId &&
                item.EffectiveAt <= DateTime.UtcNow)
            .OrderBy(item => item.EffectiveAt)
            .LastOrDefaultAsync(cancellationToken);
        var currency = configuration?.Currency ?? await _context.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.Currency)
            .FirstOrDefaultAsync(cancellationToken) ?? "ILS";
        return new StaffPayrollConfigurationResponse(
            staffUserId,
            configuration?.HourlyRate,
            currency,
            configuration == null ? null : ToUtcOffset(configuration.EffectiveAt));
    }

    public async Task<StaffPayrollConfigurationResponse?> SetPayrollConfigurationAsync(
        Guid staffUserId,
        decimal? hourlyRate,
        CancellationToken cancellationToken)
    {
        if (_tenant.TenantId == Guid.Empty ||
            !_tenant.UserId.HasValue ||
            hourlyRate < 0 ||
            await GetAttendanceRoleAsync(staffUserId, true, cancellationToken) != "Staff")
        {
            return null;
        }

        var currency = await _context.Tenants
            .Where(tenant => tenant.Id == _tenant.TenantId)
            .Select(tenant => tenant.Currency)
            .FirstOrDefaultAsync(cancellationToken) ?? "ILS";
        var now = DateTime.UtcNow;
        var latestEffectiveAt = await _context.StaffPayrollConfigurations
            .Where(item =>
                item.TenantId == _tenant.TenantId &&
                item.StaffUserId == staffUserId)
            .Select(item => (DateTime?)item.EffectiveAt)
            .MaxAsync(cancellationToken);
        if (latestEffectiveAt.HasValue && latestEffectiveAt.Value >= now)
            now = latestEffectiveAt.Value.AddTicks(1);

        var configuration = new StaffPayrollConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = _tenant.TenantId,
            StaffUserId = staffUserId,
            HourlyRate = hourlyRate,
            Currency = currency,
            EffectiveAt = now,
            CreatedByUserId = _tenant.UserId.Value,
            CreatedAt = DateTime.UtcNow,
        };
        _context.StaffPayrollConfigurations.Add(configuration);
        await _context.SaveChangesAsync(cancellationToken);

        return new StaffPayrollConfigurationResponse(
            staffUserId,
            hourlyRate,
            currency,
            ToUtcOffset(now));
    }

    internal static IReadOnlyList<InterpreterPayableTotalResponse> CalculateStaffPayable(
        IReadOnlyList<StaffWorkSession> sessions,
        IReadOnlyList<StaffPayrollConfiguration> configurations)
    {
        var amounts = new List<(string Currency, decimal Amount)>();
        foreach (var session in sessions)
        {
            var start = session.ClockInAt;
            var end = session.ClockOutAt!.Value;
            if (start >= end)
                continue;

            var boundaries = configurations
                .Where(configuration => configuration.EffectiveAt > start && configuration.EffectiveAt < end)
                .Select(configuration => configuration.EffectiveAt)
                .Prepend(start)
                .Append(end)
                .Distinct()
                .OrderBy(value => value)
                .ToArray();
            for (var index = 0; index < boundaries.Length - 1; index++)
            {
                var segmentStart = boundaries[index];
                var configuration = configurations.LastOrDefault(item => item.EffectiveAt <= segmentStart);
                if (configuration?.HourlyRate is not decimal hourlyRate)
                    continue;

                var minutes = WorkSessionDuration.GetElapsedMinutes(segmentStart, boundaries[index + 1]);
                amounts.Add((configuration.Currency, hourlyRate * minutes / 60m));
            }
        }

        return amounts
            .GroupBy(item => item.Currency, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key)
            .Select(group => new InterpreterPayableTotalResponse(
                group.Key,
                decimal.Round(group.Sum(item => item.Amount), 2, MidpointRounding.AwayFromZero)))
            .ToArray();
    }

    internal static DateTimeOffset ToUtcOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed record RosterMember(Guid Id, string FullName, string Role, string? RoleLabel);
}
