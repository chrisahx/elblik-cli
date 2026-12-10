using System.Net;

namespace Elblik.Core;

/// <summary>A sanitized failure; response bodies and underlying exception details are never attached.</summary>
public sealed class ElblikApiException(
    string code,
    string message,
    HttpStatusCode? status = null,
    string? requestId = null,
    TimeSpan? retryAfter = null
) : Exception(message)
{
    public string Code { get; } = code;
    public HttpStatusCode? Status { get; } = status;
    public string? RequestId { get; } = requestId;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
