using Elblik.Core.Models;

namespace Elblik.Core;

public sealed record ReadingSummary(
    string MeterId,
    string? Unit,
    string? BusinessType,
    decimal? ObservedTotal,
    decimal? AveragePerCoveredDay,
    double? CoveredDays,
    Reading? HighestInterval,
    bool? CoverageComplete,
    string? UnavailableReason
);

public sealed record ReadingComparison(
    ReadingSummary Current,
    ReadingSummary? Baseline,
    decimal? Delta,
    decimal? PercentageDelta,
    string? PercentageUnavailableReason,
    bool UnequalDurations
);

public static class ReadingAnalytics
{
    public static IReadOnlyList<ReadingSummary> Summarize(ReadingRange range)
    {
        var output = new List<ReadingSummary>();
        var readings = range.Windows.SelectMany(w => w.Results).SelectMany(r => r.Readings);
        foreach (var group in readings.GroupBy(r => (r.MeterId, r.Unit, r.BusinessType)))
        {
            var ordered = group.OrderBy(r => r.Start).ToArray();
            var overlap = ordered
                .Zip(ordered.Skip(1))
                .Any(pair => pair.First.End > pair.Second.Start);
            var observed = ordered.Where(r => r.Quantity is not null).ToArray();
            var peak = overlap ? null : observed.MaxBy(r => r.Quantity);
            output.Add(
                new(
                    group.Key.MeterId,
                    group.Key.Unit,
                    group.Key.BusinessType,
                    overlap || observed.Length == 0 ? null : observed.Sum(r => r.Quantity),
                    null,
                    null,
                    peak,
                    null,
                    overlap ? "unresolved_overlap" : "covered_duration_unknown"
                )
            );
        }
        foreach (var meter in range.Meters)
            if (!output.Any(s => s.MeterId == meter))
                output.Add(new(meter, null, null, null, null, null, null, null, "no_readings"));
        return output;
    }

    public static IReadOnlyList<ReadingComparison> Compare(
        ReadingRange current,
        ReadingRange baseline
    )
    {
        if (current.Aggregation != baseline.Aggregation)
            throw new ArgumentException("Comparisons require the same aggregation.");
        var left = Summarize(current);
        var right = Summarize(baseline);
        var keys = left.Concat(right).Select(s => (s.MeterId, s.Unit, s.BusinessType)).Distinct();
        var unequal =
            current.To.DayNumber - current.From.DayNumber
            != baseline.To.DayNumber - baseline.From.DayNumber;
        return keys.Select(key =>
            {
                var item = left.FirstOrDefault(s => (s.MeterId, s.Unit, s.BusinessType) == key)
                    ?? new ReadingSummary(
                        key.MeterId,
                        key.Unit,
                        key.BusinessType,
                        null,
                        null,
                        null,
                        null,
                        null,
                        "no_readings"
                    );
                var other = right.FirstOrDefault(s => (s.MeterId, s.Unit, s.BusinessType) == key);
                return CompareGroup(item, other, unequal);
            })
            .ToArray();
    }

    private static ReadingComparison CompareGroup(
        ReadingSummary current,
        ReadingSummary? baseline,
        bool unequal
    )
    {
        var delta = current.ObservedTotal - baseline?.ObservedTotal;
        var denominator = baseline?.ObservedTotal;
        var reason =
            denominator is null ? "baseline_missing"
            : denominator == 0 ? "baseline_zero"
            : current.ObservedTotal is null ? "current_missing"
            : null;
        return new(
            current,
            baseline,
            delta,
            reason is null ? delta / denominator * 100 : null,
            reason,
            unequal
        );
    }
}
