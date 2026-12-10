using Elblik.Cli.Output;
using Elblik.Core;
using Elblik.Core.Models;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal sealed class Consumption(ElblikClient client, CommandOutput output)
    : AsyncCommand<RangeSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        RangeSettings settings,
        CancellationToken ct
    )
    {
        var csv = settings.ValidateExport(output.Json);
        var (from, to) = settings.Dates();
        if (csv)
            return await output.ExportAsync(
                await client.ExportTimeSeriesAsync(
                    settings.Meters,
                    from,
                    to,
                    settings.Aggregation,
                    ct
                ),
                settings.Output,
                ct
            );
        var range = await client.FetchRangeAsync(
            settings.Meters,
            from,
            to,
            settings.Aggregation,
            ct
        );
        return output.Data(range, range.Complete, human: () =>
        {
            output.Table(
                ["Meter", "Start UTC", "End UTC", "Quantity", "Unit", "Quality", "Direction"],
                range
                    .Windows.SelectMany(w => w.Results)
                    .SelectMany(r => r.Readings)
                    .Select(r =>
                        new[]
                        {
                            r.MeterId,
                            r.Start.ToString("O"),
                            r.End.ToString("O"),
                            r.Quantity?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            r.Unit,
                            r.Quality,
                            r.BusinessType,
                        }
                    )
            );
            output.Console.WriteLine(
                $"Request complete: {range.Complete}; measurement coverage: unknown. See --json for window errors and warnings."
            );
        });
    }
}

internal sealed class Summary(ElblikClient client, CommandOutput output)
    : AsyncCommand<RangeSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        RangeSettings settings,
        CancellationToken ct
    )
    {
        settings.ValidateExport(output.Json);
        if (settings.Format is not null)
            throw new ArgumentException("Summaries support human/JSON output only.");
        var (from, to) = settings.Dates();
        var range = await client.FetchRangeAsync(
            settings.Meters,
            from,
            to,
            settings.Aggregation,
            ct
        );
        return output.Data(ReadingAnalytics.Summarize(range), range.Complete, range);
    }
}

internal sealed class Compare(ElblikClient client, CommandOutput output)
    : AsyncCommand<CompareSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        CompareSettings settings,
        CancellationToken ct
    )
    {
        settings.ValidateExport(output.Json);
        if (settings.Format is not null || settings.Year is not null || settings.Month is not null)
            throw new ArgumentException(
                "Comparisons require two explicit date ranges and human/JSON output."
            );
        var (from, to) = settings.Dates();
        var againstFrom = RangeSettings.Date(settings.AgainstFrom);
        var againstTo = RangeSettings.Date(settings.AgainstTo);
        // Validate both periods before the first network call.
        client.ValidateRange(settings.Meters, from, to, settings.Aggregation);
        client.ValidateRange(settings.Meters, againstFrom, againstTo, settings.Aggregation);
        var current = await client.FetchRangeAsync(
            settings.Meters,
            from,
            to,
            settings.Aggregation,
            ct
        );
        var baseline = await client.FetchRangeAsync(
            settings.Meters,
            againstFrom,
            againstTo,
            settings.Aggregation,
            ct
        );
        return output.Data(
            ReadingAnalytics.Compare(current, baseline),
            current.Complete && baseline.Complete,
            new
            {
                current,
                baseline,
                comparisonCoverage = "unknown_not_proven_like_for_like",
            }
        );
    }
}
