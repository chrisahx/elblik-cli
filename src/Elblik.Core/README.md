# Elblik.Core

Independent .NET 10 client for the Eloverblik **Customer API**, MIT licensed.

```csharp
using Elblik.Core;

using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
var client = new ElblikClient(http, new HostTokens());
var meters = await client.ListMetersAsync(cancellationToken: CancellationToken.None);

sealed class HostTokens : IElblikTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult("host-managed-short-lived-access-token");
}
```

Create a refresh token manually in the Eloverblik portal. Exchange it with
`new ElblikAuthClient(http).ExchangeAsync(refreshToken, ct)`.
The host owns storage and renewal. The exchange result's `ReuseUntil` is a
conservative 23-hour deadline derived from the documented 24h lifetime, **not**
a verified JWT expiry. Tokens are not rotated. Never log token values.

The injected HttpClient may supply a custom base address ending in `/`.
Default: https://api.eloverblik.dk/customerapi/api/ .
Use a redirect-disabled handler so bearer credentials cannot follow redirects.
Authorization is set per request. No automatic retries or mutation replay.

Use string meter IDs (18 digits, preserving leading zeros). Read endpoints accept
multiple IDs. `GetTimeSeriesAsync` rejects ranges exceeding 730 days.
`FetchRangeAsync` retrieves sequential calendar-aligned windows without clamping
history (previous five years plus current year). It preserves individual failures
and repeated access-period responses, and flags overlaps rather than deduplicating.
AccessPeriodId is a response-local identity, not a server authorization identifier.

Normalized UTC readings preserve nullable decimal quantities, source resolution,
unit, quality and businessType (A01 production; A04 consumption; A64 profiled
consumption). Missing data is never zero. Summary/comparison totals are observed
quantities, not guaranteed complete household usage. Overlapping totals are
unavailable. Covered-day averages are unavailable until date/coverage semantics
can be established; coarse aggregates do not prove detailed measurement coverage.

**Contract limitation:** official sources do not explicitly define input date
timezone or endpoint inclusivity. Dates are passed unchanged. Adjacent range
windows may overlap; overlap warnings must be respected. Coverage remains
unknown. See the repository's docs/contracts/README.md for verified facts and
open questions. Returned UTC intervals are authoritative for reading timestamps.

CSV methods return official opaque export bytes (single request, <=730 days),
not normalized JSON columns. Charges are tariffs/fees, not a calculated bill.
Inspect per-meter success even after HTTP 200. ElblikApiException exposes safe
code/status/requestId/retryAfter, never response bodies.

Works without CLI, EF Core or Spectre dependencies, including Blazor Server.
For Blazor WebAssembly use a backend: do not embed personal refresh tokens in
browser code. Browser-only CORS support has not been verified.
