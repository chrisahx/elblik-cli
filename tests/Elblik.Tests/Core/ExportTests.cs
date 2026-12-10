using System.Net;
using System.Net.Http.Headers;
using Elblik.Core;

namespace Elblik.Tests.Core;

public sealed class ExportTests
{
    [Theory]
    [InlineData("master", "/customerapi/api/meteringpoints/masterdata/export")]
    [InlineData("charges", "/customerapi/api/meteringpoints/charges/export")]
    [InlineData(
        "series",
        "/customerapi/api/meterdata/timeseries/export/2025-01-01/2025-02-01/Hour"
    )]
    public async Task OfficialExportsPreserveBytesAndEndpointSelection(string kind, string path)
    {
        byte[] expected = [0xef, 0xbb, 0xbf, 65, 59, 66, 13, 10];
        using var handler = new FakeHandler(
            (request, ct) =>
            {
                Assert.Equal(path, request.RequestUri!.AbsolutePath);
                Assert.Equal(HttpMethod.Post, request.Method);
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(expected),
                };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        var client = new ElblikClient(http, new TestToken(), new FixedClock());
        var actual = kind switch
        {
            "master" => await client.ExportMasterDataAsync([ReadingTests.Meter]),
            "charges" => await client.ExportChargesAsync([ReadingTests.Meter]),
            _ => await client.ExportTimeSeriesAsync(
                [ReadingTests.Meter],
                new(2025, 1, 1),
                new(2025, 2, 1)
            ),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task CsvRefusesOversizedRangeWithoutNetworkCalls()
    {
        using var handler = new FakeHandler((r, ct) => throw new Exception("network"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ElblikClient(http, new TestToken(), new FixedClock()).ExportTimeSeriesAsync(
                [ReadingTests.Meter],
                new(2022, 1, 1),
                new(2025, 1, 1)
            )
        );
        Assert.Equal(0, handler.Calls);
    }
}
