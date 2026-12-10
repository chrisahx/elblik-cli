using System.Net;
using System.Text;
using Elblik.Core;

namespace Elblik.Tests;

internal sealed class FakeHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send
) : HttpMessageHandler
{
    internal int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        Calls++;
        return send(request, ct);
    }

    internal static HttpResponseMessage Json(
        string body,
        HttpStatusCode status = HttpStatusCode.OK
    ) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

internal sealed class TestToken : IElblikTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult("test-access");
}

internal sealed class FixedClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-10T12:00:00Z");
}

internal sealed class TempDirectory : IDisposable
{
    internal string Path { get; } =
        System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "elblik-tests-" + Guid.NewGuid().ToString("N")
        );

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, true);
    }
}
