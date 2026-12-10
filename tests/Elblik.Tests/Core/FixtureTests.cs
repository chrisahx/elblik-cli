using Elblik.Core;

namespace Elblik.Tests.Core;

public sealed class FixtureTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json"));

    [Fact]
    public async Task SchemaDerivedFixturesExerciseSupportedReadShapes()
    {
        using var handler = new FakeHandler(
            (request, ct) =>
            {
                var name = request.RequestUri!.AbsolutePath.Split('/')[^1] switch
                {
                    "meteringpoints" => "meters",
                    "getdetails" => "details",
                    "getcharges" => "charges",
                    "add" => "link",
                    "token" => "token",
                    "isalive" => "health",
                    _ => "timeseries-mixed",
                };
                return Task.FromResult(FakeHandler.Json(Fixture(name)));
            }
        );
        using var http = new HttpClient(handler);
        var client = new ElblikClient(http, new TestToken(), new FixedClock());
        Assert.Equal(2, (await client.ListMetersAsync(true)).Count);
        Assert.Equal(
            "KWH",
            (await client.GetDetailsAsync([ReadingTests.Meter]))[0]
                .Result!
                .EnergyTimeSeriesMeasureUnit
        );
        Assert.Equal(
            0.123m,
            (await client.GetChargesAsync([ReadingTests.Meter]))[0]
                .Result!
                .Tariffs![0]
                .Prices![0]
                .Price
        );
        Assert.True((await client.LinkMetersAsync(["000000000000000002"]))[0].Success);
        Assert.True(await client.IsAliveAsync());
        var window = await client.GetTimeSeriesAsync(
            [ReadingTests.Meter, "000000000000000002"],
            new(2026, 3, 29),
            new(2026, 3, 30)
        );
        Assert.False(window.Complete);
        Assert.Equal("synthetic-doc", window.Results[0].SourceDocumentId);
        Assert.Equal("NEW_CODE", window.Results[0].Readings[^1].Quality);
        Assert.Contains("unknown_quality", window.Results[0].Warnings);
        Assert.Equal(20010, window.Results[1].ErrorCode);
    }
}
