using System.ComponentModel;
using System.Globalization;
using Elblik.Core.Models;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal class EmptySettings : CommandSettings;

internal sealed class ListSettings : CommandSettings
{
    [CommandOption("--all")]
    [Description("Include eligible unlinked meters as well as linked meters; does not link them.")]
    public bool All { get; set; }
}

internal class IdSettings : CommandSettings
{
    [CommandArgument(0, "<id>")]
    [Description("Required 18-digit meter ID; preserve leading zeroes. Find IDs with meters list.")]
    public string Id { get; set; } = "";
}

internal sealed class LinkSettings : IdSettings
{
    [CommandOption("--yes")]
    [Description("Skip account-link confirmation; required in noninteractive and JSON modes.")]
    public bool Yes { get; set; }
}

internal class ExportSettings : CommandSettings
{
    [CommandOption("--meter <ID>")]
    [Description(
        "Required 18-digit meter ID; repeat for multiple meters. No implicit selection or summing."
    )]
    public string[] Meters { get; set; } = [];

    [CommandOption("--format <FORMAT>")]
    [Description(
        "Official CSV export: csv only; incompatible with --json. Required for meters export."
    )]
    public string? Format { get; set; }

    [CommandOption("--output <PATH>")]
    [Description("CSV destination: a new file only; requires --format csv. Default: stdout.")]
    public string? Output { get; set; }

    internal bool ValidateExport(bool json, bool required = false)
    {
        if (Meters.Length == 0)
            throw new ArgumentException("Supply explicit --meter IDs.");
        if (Format is not null && Format != "csv")
            throw new ArgumentException("--format must be csv.");
        if (required && Format != "csv")
            throw new ArgumentException("This command requires --format csv.");
        if (Format == "csv" && json)
            throw new ArgumentException("--json cannot be combined with --format csv.");
        if (Output is not null && Format != "csv")
            throw new ArgumentException("--output requires --format csv.");
        if (Output is not null && Path.Exists(Output))
            throw new ArgumentException("The output path already exists; choose a new path.");
        return Format == "csv";
    }
}

internal class RangeSettings : ExportSettings
{
    [CommandOption("--from <DATE>")]
    [Description(
        "Range start in YYYY-MM-DD; requires --to. Do not combine with --year or --month."
    )]
    public string? From { get; set; }

    [CommandOption("--to <DATE>")]
    [Description(
        "Range end in YYYY-MM-DD; requires --from. Request boundary inclusivity is unverified."
    )]
    public string? To { get; set; }

    [CommandOption("--year <YEAR>")]
    [Description("Calendar year YYYY; alternative to --month or explicit --from/--to dates.")]
    public int? Year { get; set; }

    [CommandOption("--month <YYYY-MM>")]
    [Description("Calendar month YYYY-MM; alternative to --year or explicit --from/--to dates.")]
    public string? Month { get; set; }

    [CommandOption("--aggregation <LEVEL>"), DefaultValue(Aggregation.Hour)]
    [Description("Reading resolution: Actual, Quarter, Hour, Day, Month, Year. Default: Hour.")]
    public Aggregation Aggregation { get; set; } = Aggregation.Hour;

    internal (DateOnly From, DateOnly To) Dates()
    {
        if (Year is not null || Month is not null)
        {
            if (From is not null || To is not null || (Year is not null && Month is not null))
                throw new ArgumentException(
                    "Use explicit dates, --year, or --month, not a combination."
                );
            if (Year is { } y && y is >= 1 and <= 9998)
                return (new(y, 1, 1), new(y + 1, 1, 1));
            if (
                Month is { } m
                && DateOnly.TryParseExact(
                    m + "-01",
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var first
                )
                && first.Year < 9999
            )
                return (first, first.AddMonths(1));
            throw new ArgumentException("Use --year YYYY or --month YYYY-MM.");
        }
        return (Date(From), Date(To));
    }

    internal static DateOnly Date(string? text) =>
        DateOnly.TryParseExact(
            text,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var value
        )
            ? value
            : throw new ArgumentException("Dates are required in YYYY-MM-DD format.");
}

internal sealed class CompareSettings : RangeSettings
{
    [CommandOption("--against-from <DATE>")]
    [Description("Required baseline start in YYYY-MM-DD; use with --against-to and --from/--to.")]
    public string? AgainstFrom { get; set; }

    [CommandOption("--against-to <DATE>")]
    [Description(
        "Required baseline end in YYYY-MM-DD; request boundary inclusivity is unverified."
    )]
    public string? AgainstTo { get; set; }
}
