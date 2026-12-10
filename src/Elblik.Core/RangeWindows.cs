using Elblik.Core.Models;

namespace Elblik.Core;

internal static class RangeWindows
{
    // At most a calendar year per request, and only split at year boundaries.
    // This never divides month/year buckets at a chunk boundary.
    internal static IEnumerable<(DateOnly From, DateOnly To)> Split(DateOnly from, DateOnly to)
    {
        while (from < to)
        {
            var end = new DateOnly(from.Year + 1, 1, 1);
            if (end > to)
                end = to;
            yield return (from, end);
            from = end;
        }
    }

    internal static bool HasOverlap(IEnumerable<ReadingWindow> windows)
    {
        var groups = windows
            .SelectMany(w => w.Results)
            .SelectMany(r => r.Readings)
            .GroupBy(r => (r.MeterId, r.Unit, r.BusinessType));
        foreach (var group in groups)
        {
            DateTimeOffset? end = null;
            foreach (var reading in group.OrderBy(r => r.Start))
            {
                if (end > reading.Start)
                    return true;
                end = reading.End;
            }
        }
        return false;
    }
}
