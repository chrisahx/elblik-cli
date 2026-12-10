using System.Text.Json;
using Elblik.Core.Models;

namespace Elblik.Core;

public sealed class ElblikClient(
    HttpClient http,
    IElblikTokenProvider tokenProvider,
    TimeProvider? timeProvider = null
)
{
    private readonly Transport _transport = new(http);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public async Task<IReadOnlyList<Meter>> ListMetersAsync(
        bool includeAll = false,
        CancellationToken cancellationToken = default
    )
    {
        using var response = await SendAsync(
            HttpMethod.Get,
            $"meteringpoints/meteringpoints?includeAll={includeAll.ToString().ToLowerInvariant()}",
            null,
            cancellationToken
        );
        var envelope = await Transport.ReadAsync<Envelope<List<Meter>>>(
            response,
            cancellationToken
        );
        return envelope.Result ?? throw Transport.Invalid();
    }

    public Task<IReadOnlyList<MeterResult<MeterDetails>>> GetDetailsAsync(
        IReadOnlyList<string> meters,
        CancellationToken cancellationToken = default
    ) =>
        MeterRequestAsync<MeterDetails>(
            "meteringpoints/meteringpoint/getdetails",
            meters,
            cancellationToken
        );

    public Task<IReadOnlyList<MeterResult<Charges>>> GetChargesAsync(
        IReadOnlyList<string> meters,
        CancellationToken cancellationToken = default
    ) =>
        MeterRequestAsync<Charges>(
            "meteringpoints/meteringpoint/getcharges",
            meters,
            cancellationToken
        );

    public Task<IReadOnlyList<MeterResult<string>>> LinkMetersAsync(
        IReadOnlyList<string> meters,
        CancellationToken cancellationToken = default
    ) =>
        MeterRequestAsync<string>(
            "meteringpoints/meteringpoint/relation/add",
            meters,
            cancellationToken
        );

    private async Task<IReadOnlyList<MeterResult<T>>> MeterRequestAsync<T>(
        string path,
        IReadOnlyList<string> meters,
        CancellationToken ct
    )
    {
        var body = RequestValidation.Meters(meters);
        using var response = await SendAsync(HttpMethod.Post, path, body, ct);
        var envelope = await Transport.ReadAsync<Envelope<List<MeterResult<T>>>>(response, ct);
        var results = envelope.Result ?? throw Transport.Invalid();
        if (results.Any(r => string.IsNullOrEmpty(r.Id) || (r.Success && r.Result is null)))
            throw Transport.Invalid();
        foreach (var id in meters)
            if (!results.Any(r => r.Id == id))
                results.Add(new(id, false, 0, default));
        return results;
    }

    public async Task<ReadingWindow> GetTimeSeriesAsync(
        IReadOnlyList<string> meters,
        DateOnly from,
        DateOnly to,
        Aggregation aggregation = Aggregation.Hour,
        CancellationToken cancellationToken = default
    )
    {
        var body = RequestValidation.Meters(meters);
        RequestValidation.Range(from, to, aggregation, _clock, true);
        using var response = await SendAsync(
            HttpMethod.Post,
            $"meterdata/gettimeseries/{from:yyyy-MM-dd}/{to:yyyy-MM-dd}/{aggregation}",
            body,
            cancellationToken
        );
        var root = await Transport.ReadAsync<JsonElement>(response, cancellationToken);
        IReadOnlyList<ReadingResult> results;
        try
        {
            results = ReadingMapper.Map(root);
        }
        catch (Exception ex)
            when (ex
                    is KeyNotFoundException
                        or InvalidOperationException
                        or FormatException
                        or OverflowException
            )
        {
            throw Transport.Invalid();
        }
        var all = results.ToList();
        foreach (var id in meters)
            if (!all.Any(r => r.MeterId == id))
                all.Add(new(id, "missing", false, 0, null, null, [], ["missing_meter_result"]));
        return new(from, to, all);
    }

    public void ValidateRange(
        IReadOnlyList<string> meters,
        DateOnly from,
        DateOnly to,
        Aggregation aggregation = Aggregation.Hour
    )
    {
        RequestValidation.Meters(meters);
        RequestValidation.Range(from, to, aggregation, _clock, false);
    }

    public async Task<ReadingRange> FetchRangeAsync(
        IReadOnlyList<string> meters,
        DateOnly from,
        DateOnly to,
        Aggregation aggregation = Aggregation.Hour,
        CancellationToken cancellationToken = default
    )
    {
        RequestValidation.Meters(meters);
        RequestValidation.Range(from, to, aggregation, _clock, false);
        var windows = new List<ReadingWindow>();
        string? stopped = null;
        foreach (var (start, end) in RangeWindows.Split(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stopped is not null)
            {
                windows.Add(new(start, end, [], "not_requested_after_" + stopped));
                continue;
            }
            try
            {
                windows.Add(
                    await GetTimeSeriesAsync(meters, start, end, aggregation, cancellationToken)
                );
            }
            catch (ElblikApiException ex)
            {
                windows.Add(new(start, end, [], ex.Code, ex.RetryAfter));
                // No bursts or repeated authentication/rate-limit failures.
                if (ex.Code == "authentication_required" && windows.Count == 1)
                    throw;
                if (ex.Code is "rate_limited" or "authentication_required")
                    stopped = ex.Code;
            }
        }
        var warnings = new List<string>
        {
            "date_boundary_semantics_unverified",
            "coverage_unknown",
        };
        if (RangeWindows.HasOverlap(windows))
            warnings.Add("unresolved_overlap_do_not_sum");
        return new(meters.ToArray(), from, to, aggregation, _clock.GetUtcNow(), windows, warnings);
    }

    public Task<byte[]> ExportMasterDataAsync(
        IReadOnlyList<string> meters,
        CancellationToken cancellationToken = default
    ) => ExportAsync("meteringpoints/masterdata/export", meters, cancellationToken);

    public Task<byte[]> ExportChargesAsync(
        IReadOnlyList<string> meters,
        CancellationToken cancellationToken = default
    ) => ExportAsync("meteringpoints/charges/export", meters, cancellationToken);

    public Task<byte[]> ExportTimeSeriesAsync(
        IReadOnlyList<string> meters,
        DateOnly from,
        DateOnly to,
        Aggregation aggregation = Aggregation.Hour,
        CancellationToken cancellationToken = default
    )
    {
        RequestValidation.Range(from, to, aggregation, _clock, true);
        return ExportAsync(
            $"meterdata/timeseries/export/{from:yyyy-MM-dd}/{to:yyyy-MM-dd}/{aggregation}",
            meters,
            cancellationToken
        );
    }

    private async Task<byte[]> ExportAsync(
        string path,
        IReadOnlyList<string> meters,
        CancellationToken ct
    )
    {
        var body = RequestValidation.Meters(meters);
        using var response = await SendAsync(HttpMethod.Post, path, body, ct);
        if (response.Content.Headers.ContentType?.MediaType != "text/csv")
            throw Transport.Invalid();
        try
        {
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (HttpRequestException)
        {
            throw new ElblikApiException("network_error", "The export was interrupted.");
        }
        catch (IOException)
        {
            throw new ElblikApiException("network_error", "The export was interrupted.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ElblikApiException("timeout", "The export timed out.");
        }
    }

    public async Task<bool> IsAliveAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _transport.SendAsync(
            HttpMethod.Get,
            "isalive",
            null,
            null,
            cancellationToken
        );
        return await Transport.ReadAsync<bool>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct
    ) =>
        await _transport.SendAsync(
            method,
            path,
            await tokenProvider.GetAccessTokenAsync(ct),
            body,
            ct
        );
}
