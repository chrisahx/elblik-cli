using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Elblik.Core.Models;

namespace Elblik.Core;

internal static partial class ReadingMapper
{
    private sealed record Source(
        string Meter,
        string Access,
        string Series,
        string? Unit,
        string? BusinessType
    );

    private sealed record PeriodShape(
        DateTimeOffset Start,
        DateTimeOffset End,
        string Resolution,
        int Count
    );

    internal static IReadOnlyList<ReadingResult> Map(JsonElement root)
    {
        if (
            !root.TryGetProperty("result", out var results)
            || results.ValueKind != JsonValueKind.Array
        )
            throw Transport.Invalid();
        return results.EnumerateArray().Select(MapResult).ToArray();
    }

    private static ReadingResult MapResult(JsonElement item, int index)
    {
        var id = Text(item, "id") ?? throw Transport.Invalid();
        var success =
            item.TryGetProperty("success", out var flag) && flag.ValueKind == JsonValueKind.True;
        var error =
            item.TryGetProperty("errorCode", out var code) && code.TryGetInt32(out var number)
                ? number
                : 0;
        var access = $"result-{index}";
        if (!success)
            return new(id, access, false, error, null, null, [], []);
        var doc = item.GetProperty("MyEnergyData_MarketDocument");
        var interval = doc.GetProperty("period.timeInterval");
        var from = Timestamp(interval, "start");
        var to = Timestamp(interval, "end");
        if (to <= from)
            throw Transport.Invalid();
        var readings = MapSeries(doc, id, access);
        var warnings = QualityWarnings(readings).ToList();
        foreach (var group in readings.GroupBy(r => r.SeriesId))
            if (HasGap(group.ToArray(), from, to))
                warnings.Add("detectable_gap");
        return new(
            id,
            access,
            true,
            error,
            from,
            to,
            readings,
            warnings.Distinct().ToArray(),
            Text(doc, "mRID")
        );
    }

    private static List<Reading> MapSeries(JsonElement doc, string id, string access)
    {
        var readings = new List<Reading>();
        var index = 0;
        foreach (var series in doc.GetProperty("TimeSeries").EnumerateArray())
        {
            var source = new Source(
                id,
                access,
                $"{access}/series-{index++}",
                Text(series, "measurement_Unit.name"),
                Text(series, "businessType")
            );
            foreach (var period in series.GetProperty("Period").EnumerateArray())
                readings.AddRange(MapPeriod(period, source));
        }
        return readings;
    }

    private static IEnumerable<Reading> MapPeriod(JsonElement period, Source source)
    {
        var resolution = Text(period, "resolution") ?? throw Transport.Invalid();
        var interval = period.GetProperty("timeInterval");
        var points = period.GetProperty("Point").EnumerateArray().ToArray();
        var shape = new PeriodShape(
            Timestamp(interval, "start"),
            Timestamp(interval, "end"),
            resolution,
            points.Length
        );
        if (shape.End <= shape.Start)
            throw Transport.Invalid();
        return points.Select(point => MapPoint(point, shape, source));
    }

    private static Reading MapPoint(JsonElement point, PeriodShape shape, Source source)
    {
        if (!int.TryParse(Text(point, "position"), out var position) || position < 1)
            throw Transport.Invalid();
        var (start, end) = Bounds(shape, position);
        var quality = Text(point, "out_Quantity.quality");
        var quantity = quality == "A02" ? null : Quantity(point);
        return new(
            source.Meter,
            source.Access,
            source.Series,
            start,
            end,
            quantity,
            source.Unit,
            quality,
            source.BusinessType,
            shape.Resolution
        );
    }

    private static IEnumerable<string> QualityWarnings(IReadOnlyList<Reading> readings)
    {
        if (readings.Count == 0)
            yield return "no_readings";
        if (readings.Any(r => r.Quantity is null))
            yield return "missing_value";
        if (readings.Any(r => r.Quality == "A03"))
            yield return "estimated";
        if (readings.Any(r => r.Quality == "A05"))
            yield return "incomplete_aggregate";
        if (readings.Any(r => r.Quality is not ("A01" or "A02" or "A03" or "A04" or "A05")))
            yield return "unknown_quality";
    }

    private static bool HasGap(
        IReadOnlyList<Reading> readings,
        DateTimeOffset from,
        DateTimeOffset to
    )
    {
        var ordered = readings.OrderBy(r => r.Start).ToArray();
        return ordered.Length == 0
            || ordered[0].Start > from
            || ordered[^1].End < to
            || ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.End < pair.Second.Start);
    }

    private static (DateTimeOffset Start, DateTimeOffset End) Bounds(
        PeriodShape shape,
        int position
    )
    {
        // Calendar periods use the returned boundaries, not fixed 24-hour days.
        if (shape.Resolution is "P1D" or "P1M" or "P1Y" && shape.Count == 1 && position == 1)
            return (shape.Start, shape.End);
        var step = Step(shape.Resolution);
        var a = shape.Start + step * (position - 1);
        var b = a + step;
        if (a < shape.Start || b > shape.End)
            throw Transport.Invalid();
        return (a, b);
    }

    private static TimeSpan Step(string resolution)
    {
        if (resolution == "PT15M")
            return TimeSpan.FromMinutes(15);
        if (resolution == "PT1H")
            return TimeSpan.FromHours(1);
        var match = Duration().Match(resolution);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var days))
            return TimeSpan.FromDays(days);
        throw Transport.Invalid();
    }

    private static decimal? Quantity(JsonElement point)
    {
        var text = Text(point, "out_Quantity.quantity");
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var result
        )
            ? result
            : throw Transport.Invalid();
    }

    private static DateTimeOffset Timestamp(JsonElement element, string name)
    {
        var text = Text(element, name);
        if (
            text is null
            || !(text.EndsWith('Z') || Offset().IsMatch(text))
            || !DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var timestamp
            )
        )
            throw Transport.Invalid();
        return timestamp.ToUniversalTime();
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex(@"^P([1-9][0-9]*)D$")]
    private static partial Regex Duration();

    [GeneratedRegex(@"[+-][0-9]{2}:[0-9]{2}$")]
    private static partial Regex Offset();
}
