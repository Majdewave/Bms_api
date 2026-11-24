namespace Clienta.Api.Services;

public static class WorkSessionDuration
{
    public static decimal GetElapsedMinutes(DateTime startUtc, DateTime endUtc)
    {
        var elapsedTicks = (endUtc - startUtc).Ticks;
        return elapsedTicks <= 0
            ? 0m
            : elapsedTicks / (decimal)TimeSpan.TicksPerMinute;
    }

    public static long RoundMinutes(decimal totalMinutes) =>
        decimal.ToInt64(decimal.Round(Math.Max(0m, totalMinutes), 0, MidpointRounding.AwayFromZero));

    public static long GetRoundedElapsedMinutes(DateTime startUtc, DateTime endUtc) =>
        RoundMinutes(GetElapsedMinutes(startUtc, endUtc));
}
