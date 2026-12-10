using System.Text.Json;
using Elblik.Core;
using Elblik.Core.Models;

namespace Elblik.Tests.Core;

public sealed class ReadingTests
{
    internal const string Meter = "000000000000000001";

    internal static string Fixture(
        string resolution = "PT1H",
        string start = "2026-03-29T00:00:00Z",
        string end = "2026-03-29T02:00:00Z",
        string points =
            """
                [{"position":"1","out_Quantity.quantity":"1.234","out_Quantity.quality":"A04"},
                 {"position":"2","out_Quantity.quantity":null,"out_Quantity.quality":"A02"}]
                """
    ) =>
        $$$"""
            {"result":[{"id":"{{{Meter}}}","success":true,"errorCode":0,"MyEnergyData_MarketDocument":{
              "mRID":"synthetic-document","period.timeInterval":{"start":"{{{start}}}","end":"{{{end}}}"},
              "TimeSeries":[{"mRID":"{{{Meter}}}","businessType":"A04","measurement_Unit.name":"KWH",
              "Period":[{"resolution":"{{{resolution}}}","timeInterval":{"start":"{{{start}}}","end":"{{{end}}}"},"Point":{{{points}}}}]}]}}]}
            """;

    [Fact]
    public async Task NormalizeMissingValuesAndActualResolution()
    {
        using var handler = new FakeHandler(
            (r, ct) => Task.FromResult(FakeHandler.Json(Fixture("PT15M")))
        );
        using var http = new HttpClient(handler);
        var range = await new ElblikClient(http, new TestToken(), new FixedClock()).FetchRangeAsync(
            [Meter],
            new(2026, 3, 29),
            new(2026, 3, 30),
            Aggregation.Actual
        );
        var result = Assert.Single(Assert.Single(range.Windows).Results);
        Assert.Equal(1.234m, result.Readings[0].Quantity);
        Assert.Null(result.Readings[1].Quantity);
        Assert.Equal(TimeSpan.FromMinutes(15), result.Readings[0].End - result.Readings[0].Start);
        Assert.Equal(TimeSpan.Zero, result.Readings[0].Start.Offset);
        Assert.Contains("missing_value", result.Warnings);
        Assert.True(range.Complete);
        Assert.Null(range.CoverageComplete);
    }

    [Theory]
    [InlineData("2026-03-28T23:00:00Z", "2026-03-29T22:00:00Z", 23)]
    [InlineData("2026-10-24T22:00:00Z", "2026-10-25T23:00:00Z", 25)]
    public async Task DailyBucketsUseReturnedBoundariesAcrossDst(
        string start,
        string end,
        int hours
    )
    {
        using var handler = new FakeHandler(
            (r, ct) =>
                Task.FromResult(
                    FakeHandler.Json(
                        Fixture(
                            "P1D",
                            start,
                            end,
                            """[{"position":"1","out_Quantity.quantity":"12.5","out_Quantity.quality":"A05"}]"""
                        )
                    )
                )
        );
        using var http = new HttpClient(handler);
        var window = await new ElblikClient(
            http,
            new TestToken(),
            new FixedClock()
        ).GetTimeSeriesAsync([Meter], new(2026, 3, 29), new(2026, 3, 30), Aggregation.Day);
        var reading = Assert.Single(Assert.Single(window.Results).Readings);
        Assert.Equal(TimeSpan.FromHours(hours), reading.End - reading.Start);
        Assert.Contains("incomplete_aggregate", window.Results[0].Warnings);
    }

    [Fact]
    public async Task RangeSplitsSequentiallyAtCalendarBoundaries()
    {
        var paths = new List<string>();
        using var handler = new FakeHandler(
            (r, ct) =>
            {
                paths.Add(r.RequestUri!.AbsolutePath);
                return Task.FromResult(
                    FakeHandler.Json(
                        """{"result":[{"id":"000000000000000001","success":false,"errorCode":30015}]}"""
                    )
                );
            }
        );
        using var http = new HttpClient(handler);
        var result = await new ElblikClient(
            http,
            new TestToken(),
            new FixedClock()
        ).FetchRangeAsync([Meter], new(2022, 6, 1), new(2026, 6, 1), Aggregation.Year);
        Assert.Equal(5, paths.Count);
        Assert.Contains("/2022-06-01/2023-01-01/Year", paths[0]);
        Assert.Contains("/2026-01-01/2026-06-01/Year", paths[^1]);
        Assert.False(result.Complete);
        Assert.All(result.Windows, w => Assert.Equal(30015, w.Results[0].ErrorCode));
    }

    [Fact]
    public async Task RepeatedHistoricalPeriodsArePreservedButNotDoubleCounted()
    {
        using var doc = JsonDocument.Parse(Fixture());
        var item = doc.RootElement.GetProperty("result")[0].GetRawText();
        using var handler = new FakeHandler(
            (r, ct) => Task.FromResult(FakeHandler.Json("{\"result\":[" + item + "," + item + "]}"))
        );
        using var http = new HttpClient(handler);
        var range = await new ElblikClient(http, new TestToken(), new FixedClock()).FetchRangeAsync(
            [Meter],
            new(2026, 3, 29),
            new(2026, 3, 30)
        );
        Assert.Equal(2, range.Windows[0].Results.Count);
        Assert.NotEqual(
            range.Windows[0].Results[0].AccessPeriodId,
            range.Windows[0].Results[1].AccessPeriodId
        );
        Assert.Contains("unresolved_overlap_do_not_sum", range.Warnings);
        Assert.Null(Assert.Single(ReadingAnalytics.Summarize(range)).ObservedTotal);
    }

    [Fact]
    public void AnalyticsSeparateUnitsDirectionsAndUseObservedQuantitiesOnly()
    {
        var range = Range([
            new(
                Meter,
                "a",
                "s",
                DateTimeOffset.Parse("2026-01-01Z"),
                DateTimeOffset.Parse("2026-01-02Z"),
                10,
                "KWH",
                "A04",
                "A04",
                "P1D"
            ),
            new(
                Meter,
                "a",
                "t",
                DateTimeOffset.Parse("2026-01-01Z"),
                DateTimeOffset.Parse("2026-01-02Z"),
                7,
                "KWH",
                "A04",
                "A01",
                "P1D"
            ),
        ]);
        var summary = ReadingAnalytics.Summarize(range);
        Assert.Equal(2, summary.Count);
        Assert.All(summary, s =>
        {
            Assert.Null(s.AveragePerCoveredDay);
            Assert.Null(s.CoverageComplete);
        });
        Assert.Equal(10, summary[0].ObservedTotal);
        Assert.Equal("P1D", summary[0].HighestInterval!.Resolution);
    }

    [Fact]
    public void ZeroBaselineHasNoPercentage()
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00Z");
        var reading = new Reading(
            Meter,
            "a",
            "s",
            start,
            start.AddHours(1),
            0,
            "KWH",
            "A04",
            "A04",
            "PT1H"
        );
        var comparison = Assert.Single(
            ReadingAnalytics.Compare(Range([reading with { Quantity = 10 }]), Range([reading]))
        );
        Assert.Equal(10, comparison.Delta);
        Assert.Null(comparison.PercentageDelta);
        Assert.Equal("baseline_zero", comparison.PercentageUnavailableReason);
    }

    [Fact]
    public async Task RateLimitRetainsEveryRequestedWindowWithoutFurtherRequests()
    {
        using var handler = new FakeHandler(
            (r, ct) =>
                Task.FromResult(
                    FakeHandler.Json("untrusted", System.Net.HttpStatusCode.TooManyRequests)
                )
        );
        using var http = new HttpClient(handler);
        var range = await new ElblikClient(http, new TestToken(), new FixedClock()).FetchRangeAsync(
            [Meter],
            new(2022, 1, 1),
            new(2025, 1, 1)
        );
        Assert.Equal(1, handler.Calls);
        Assert.Equal(3, range.Windows.Count);
        Assert.Equal("rate_limited", range.Windows[0].ErrorCode);
        Assert.Equal("not_requested_after_rate_limited", range.Windows[1].ErrorCode);
        Assert.False(range.Complete);
    }

    [Fact]
    public void BaselineOnlyDirectionIsRetainedWithMissingCurrentReason()
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00Z");
        var reading = new Reading(
            Meter,
            "a",
            "s",
            start,
            start.AddHours(1),
            5,
            "KWH",
            "A04",
            "A01",
            "PT1H"
        );
        var comparison = ReadingAnalytics.Compare(Range([]), Range([reading]));
        var production = Assert.Single(comparison, c => c.Current.BusinessType == "A01");
        Assert.Null(production.Delta);
        Assert.Equal("current_missing", production.PercentageUnavailableReason);
        Assert.Equal(5, production.Baseline!.ObservedTotal);
    }

    private static ReadingRange Range(IReadOnlyList<Reading> readings) =>
        new(
            [Meter],
            new(2026, 1, 1),
            new(2026, 1, 2),
            Aggregation.Hour,
            DateTimeOffset.UtcNow,
            [
                new(
                    new(2026, 1, 1),
                    new(2026, 1, 2),
                    [new(Meter, "a", true, 0, null, null, readings, [])]
                ),
            ],
            []
        );
}
