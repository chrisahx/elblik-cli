using System.ComponentModel;
using System.Globalization;
using Elblik.Core.Models;
using Spectre.Console.Cli;

namespace Elblik.Cli.Commands;

internal class EmptySettings : CommandSettings;

internal sealed class ListSettings : CommandSettings
{
    [CommandOption("--all")]
    public bool All { get; set; }
}

internal class IdSettings : CommandSettings
{
    [CommandArgument(0, "<id>")]
    public string Id { get; set; } = "";
}

internal sealed class LinkSettings : IdSettings
{
    [CommandOption("--yes")]
    public bool Yes { get; set; }
}

internal class ExportSettings : CommandSettings
{
    [CommandOption("--meter <ID>")]
    public string[] Meters { get; set; } = [];

    [CommandOption("--format <FORMAT>")]
    public string? Format { get; set; }

    [CommandOption("--output <PATH>")]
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
    public string? From { get; set; }

    [CommandOption("--to <DATE>")]
    public string? To { get; set; }

    [CommandOption("--year <YEAR>")]
    public int? Year { get; set; }

    [CommandOption("--month <YYYY-MM>")]
    public string? Month { get; set; }

    [CommandOption("--aggregation <LEVEL>"), DefaultValue(Aggregation.Hour)]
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
    public string? AgainstFrom { get; set; }

    [CommandOption("--against-to <DATE>")]
    public string? AgainstTo { get; set; }
}
