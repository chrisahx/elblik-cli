using System.Text.Json.Serialization;

namespace Elblik.Core;

public sealed class ElblikAuthClient(HttpClient http, TimeProvider? timeProvider = null)
{
    private readonly Transport _transport = new(http);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public async Task<AccessToken> ExchangeAsync(
        string refreshToken,
        CancellationToken cancellationToken = default
    )
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Get,
            "token",
            refreshToken,
            null,
            cancellationToken
        );
        var result = await Transport.ReadAsync<TokenResponse>(response, cancellationToken);
        if (string.IsNullOrWhiteSpace(result.Result) || result.Result.Any(char.IsControl))
            throw Transport.Invalid();
        // Official documentation promises 24h but exposes no expiry field.
        // Renew conservatively after 23h; this is a reuse deadline, not a claimed JWT expiry.
        return new AccessToken(result.Result, _clock.GetUtcNow().AddHours(23));
    }

    private sealed record TokenResponse(string? Result);
}

/// <summary>ReuseUntil is conservatively derived from the documented 24h lifetime; not a token claim.</summary>
public sealed class AccessToken(string value, DateTimeOffset reuseUntil)
{
    [JsonIgnore]
    public string Value { get; } = value;
    public DateTimeOffset ReuseUntil { get; } = reuseUntil;

    public override string ToString() => "[redacted access token]";
}
