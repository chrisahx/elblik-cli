using Elblik.Core.Models;

namespace Elblik.Core;

internal static class RequestValidation
{
    internal static object Meters(IReadOnlyList<string> meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        if (
            meters.Count == 0
            || meters.Any(id => id is null || id.Length != 18 || id.Any(c => c < '0' || c > '9'))
        )
            throw new ArgumentException("Supply at least one 18-digit meter ID (as a string).");
        if (meters.Distinct().Count() != meters.Count)
            throw new ArgumentException("Do not repeat meter IDs.");
        // Neither the current schema nor technical description defines a meter count limit.
        return new { meteringPoints = new { meteringPoint = meters } };
    }

    internal static void Range(
        DateOnly from,
        DateOnly to,
        Aggregation aggregation,
        TimeProvider clock,
        bool single
    )
    {
        var today = DateOnly.FromDateTime(
            TimeZoneInfo
                .ConvertTime(
                    clock.GetUtcNow(),
                    TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen")
                )
                .DateTime
        );
        if (from >= to)
            throw new ArgumentException("--from must precede --to.");
        if (from < new DateOnly(today.Year - 5, 1, 1))
            throw new ArgumentException(
                "History is limited to the previous five calendar years plus the current year."
            );
        if (from > today || to > today.AddDays(1))
            throw new ArgumentException(
                "The start cannot be after today; the end cannot be after tomorrow."
            );
        if (!Enum.IsDefined(aggregation))
            throw new ArgumentException("Unsupported aggregation.");
        if (single && to.DayNumber - from.DayNumber > 730)
            throw new ArgumentException(
                "Official single requests/CSV exports are limited to 730 days. Use chunked JSON."
            );
    }
}
