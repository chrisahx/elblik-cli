namespace Elblik.Core.Models;

public enum Aggregation
{
    Actual,
    Quarter,
    Hour,
    Day,
    Month,
    Year,
}

public sealed record Reading(
    string MeterId,
    string AccessPeriodId,
    string SeriesId,
    DateTimeOffset Start,
    DateTimeOffset End,
    decimal? Quantity,
    string? Unit,
    string? Quality,
    string? BusinessType,
    string Resolution
);

public sealed record ReadingResult(
    string MeterId,
    string AccessPeriodId,
    bool Success,
    int ErrorCode,
    DateTimeOffset? ReturnedFrom,
    DateTimeOffset? ReturnedTo,
    IReadOnlyList<Reading> Readings,
    IReadOnlyList<string> Warnings,
    string? SourceDocumentId = null
);

public sealed record ReadingWindow(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<ReadingResult> Results,
    string? ErrorCode = null,
    TimeSpan? RetryAfter = null
)
{
    public bool Complete => ErrorCode is null && Results.All(r => r.Success);
}

public sealed record ReadingRange(
    IReadOnlyList<string> Meters,
    DateOnly From,
    DateOnly To,
    Aggregation Aggregation,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<ReadingWindow> Windows,
    IReadOnlyList<string> Warnings
)
{
    public bool Complete => Windows.All(w => w.Complete);

    // Dates' timezone/boundary semantics are not explicit in the official specification.
    // Even measured aggregates cannot prove coverage of their underlying intervals.
    public bool? CoverageComplete => null;
}
