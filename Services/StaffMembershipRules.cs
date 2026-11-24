namespace Clienta.Api.Services;

public static class StaffMembershipRules
{
    public static string GetWorkSummaryRole(string? userRole)
    {
        if (string.Equals(userRole, "Interpreter", StringComparison.OrdinalIgnoreCase))
            return "Interpreter";

        return GetAttendanceRole(userRole) ?? "Staff";
    }

    public static string? GetAttendanceRole(string? userRole)
    {
        if (string.Equals(userRole, "Interpreter", StringComparison.OrdinalIgnoreCase))
            return null;

        return string.Equals(userRole, "Technician", StringComparison.OrdinalIgnoreCase)
            ? "Technician"
            : "Staff";
    }
}
