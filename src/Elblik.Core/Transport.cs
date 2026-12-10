using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Elblik.Core;

internal sealed class Transport(HttpClient http)
{
    internal static readonly Uri BaseAddress = new("https://api.eloverblik.dk/customerapi/api/");
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? token,
        object? body,
        CancellationToken ct
    )
    {
        using var request = CreateRequest(method, path, token, body);
        try
        {
            var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct
            );
            if (response.IsSuccessStatusCode)
                return response;
            var failure = Failure(response);
            response.Dispose();
            throw failure;
        }
        catch (HttpRequestException)
        {
            throw new ElblikApiException(
                "network_error",
                "Could not reach Eloverblik. Check your connection."
            );
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ElblikApiException("timeout", "The Eloverblik request timed out.");
        }
    }

    private HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string? token,
        object? body
    )
    {
        var request = new HttpRequestMessage(
            method,
            new Uri(http.BaseAddress ?? BaseAddress, path)
        );
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("api-version", "1.0");
        if (token is not null)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsControl))
                throw new ArgumentException(
                    "A nonempty bearer token without control characters is required."
                );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        return request;
    }

    private static ElblikApiException Failure(HttpResponseMessage response)
    {
        var status = response.StatusCode;
        var code = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "authentication_required",
            HttpStatusCode.TooManyRequests => "rate_limited",
            HttpStatusCode.ServiceUnavailable => "service_unavailable",
            _ => "http_error",
        };
        var id =
            response.Headers.TryGetValues("X-Correlation-ID", out var values)
            && Guid.TryParse(values.FirstOrDefault(), out var guid)
                ? guid.ToString()
                : null;
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        return new(
            code,
            $"Eloverblik returned HTTP {(int)status}.",
            status,
            id,
            delay is { } d && d < TimeSpan.Zero ? TimeSpan.Zero : delay
        );
    }

    internal static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
        catch (NotSupportedException)
        {
            throw Invalid();
        }
        catch (HttpRequestException)
        {
            throw new ElblikApiException("network_error", "The response was interrupted.");
        }
        catch (IOException)
        {
            throw new ElblikApiException("network_error", "The response was interrupted.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ElblikApiException("timeout", "The response timed out.");
        }
    }

    internal static ElblikApiException Invalid() =>
        new("invalid_response", "Eloverblik returned an invalid response.");
}
