using System.Net;
using Elblik.Core;
using Elblik.Core.Models;

namespace Elblik.Tests.Core;

public sealed class HttpTests
{
    [Fact]
    public async Task TokenUsesRefreshBearerAndConservativeReuseDeadline()
    {
        using var handler = new FakeHandler(
            (request, ct) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/customerapi/api/token", request.RequestUri!.AbsolutePath);
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                Assert.Equal("refresh-fixture", request.Headers.Authorization.Parameter);
                return Task.FromResult(FakeHandler.Json("""{"result":"access-fixture"}"""));
            }
        );
        using var http = new HttpClient(handler);
        var token = await new ElblikAuthClient(http, new FixedClock()).ExchangeAsync(
            "refresh-fixture"
        );
        Assert.Equal("access-fixture", token.Value);
        Assert.Equal(new FixedClock().GetUtcNow().AddHours(23), token.ReuseUntil);
        Assert.DoesNotContain("access-fixture", token.ToString());
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Theory]
    [InlineData(401, "authentication_required")]
    [InlineData(403, "authentication_required")]
    [InlineData(429, "rate_limited")]
    [InlineData(503, "service_unavailable")]
    public async Task FailuresNeverContainSensitiveBodies(int status, string code)
    {
        using var handler = new FakeHandler(
            (r, ct) =>
            {
                var response = FakeHandler.Json("SECRET BODY", (HttpStatusCode)status);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                    TimeSpan.FromSeconds(42)
                );
                response.Headers.Add("X-Correlation-ID", "429cd452-e88f-4eb6-84ef-2a2773fbdbd9");
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<ElblikApiException>(() =>
            new ElblikAuthClient(http).ExchangeAsync("refresh")
        );
        Assert.Equal(code, ex.Code);
        Assert.Equal(TimeSpan.FromSeconds(42), ex.RetryAfter);
        Assert.NotNull(ex.RequestId);
        Assert.DoesNotContain("SECRET", ex.ToString());
        Assert.Null(ex.InnerException);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"result":null}""")]
    public async Task MalformedTokenResponsesAreSafe(string body)
    {
        using var handler = new FakeHandler((r, ct) => Task.FromResult(FakeHandler.Json(body)));
        using var http = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<ElblikApiException>(() =>
            new ElblikAuthClient(http).ExchangeAsync("refresh")
        );
        Assert.Equal("invalid_response", ex.Code);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public async Task DetailsPreserveMultiMeterResultsAndExactRequestEnvelope()
    {
        using var handler = new FakeHandler(
            async (request, ct) =>
            {
                Assert.EndsWith(
                    "/meteringpoints/meteringpoint/getdetails",
                    request.RequestUri!.AbsolutePath
                );
                Assert.Equal("test-access", request.Headers.Authorization!.Parameter);
                Assert.Equal(
                    """{"meteringPoints":{"meteringPoint":["000000000000000001","000000000000000002"]}}""",
                    await request.Content!.ReadAsStringAsync(ct)
                );
                return FakeHandler.Json(
                    """{"result":[{"id":"000000000000000001","success":true,"errorCode":0,"result":{"meteringPointId":"000000000000000001","typeOfMP":"E17"}},{"id":"000000000000000002","success":false,"errorCode":20010,"errorText":"untrusted secret","stackTrace":"unsafe"}]}"""
                );
            }
        );
        using var http = new HttpClient(handler);
        var results = await new ElblikClient(http, new TestToken()).GetDetailsAsync([
            "000000000000000001",
            "000000000000000002",
        ]);
        Assert.True(results[0].Success);
        Assert.Equal("000000000000000001", results[0].Result!.MeteringPointId);
        Assert.False(results[1].Success);
        Assert.Equal(20010, results[1].ErrorCode);
        Assert.DoesNotContain("untrusted", System.Text.Json.JsonSerializer.Serialize(results));
    }

    [Fact]
    public async Task HealthDoesNotRequestToken()
    {
        using var handler = new FakeHandler(
            (r, ct) =>
            {
                Assert.Null(r.Headers.Authorization);
                return Task.FromResult(FakeHandler.Json("true"));
            }
        );
        using var http = new HttpClient(handler);
        Assert.True(await new ElblikClient(http, new FailingToken()).IsAliveAsync());
    }

    private sealed class FailingToken : IElblikTokenProvider
    {
        public ValueTask<string> GetAccessTokenAsync(
            CancellationToken cancellationToken = default
        ) => throw new Exception("Do not authenticate health.");
    }

    [Fact]
    public async Task CancellationIsNotWrapped()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var handler = new FakeHandler(
            (r, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(FakeHandler.Json("true"));
            }
        );
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ElblikClient(http, new TestToken()).IsAliveAsync(cancellation.Token)
        );
    }

    [Fact]
    public async Task InvalidRequestsNeverReachTheNetwork()
    {
        using var handler = new FakeHandler((r, ct) => throw new Exception("Network called"));
        using var http = new HttpClient(handler);
        var client = new ElblikClient(http, new TestToken(), new FixedClock());
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetDetailsAsync([]));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetDetailsAsync(["123"]));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GetTimeSeriesAsync(["000000000000000001"], new(2022, 1, 1), new(2025, 1, 1))
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.FetchRangeAsync(["000000000000000001"], new(2020, 1, 1), new(2025, 1, 1))
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.FetchRangeAsync(["000000000000000001"], new(2026, 1, 1), new(2026, 12, 12))
        );
        Assert.Equal(0, handler.Calls);
    }
}
