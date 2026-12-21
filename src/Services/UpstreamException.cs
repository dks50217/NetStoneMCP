using System.Net;
using System.Text.Json;
using ModelContextProtocol;

namespace NetStoneMCP.Services;

// Only the outer message is safe to show to a tool caller.
public sealed class UpstreamException : McpException
{
    public bool RateLimited { get; }

    public UpstreamException(string source, Exception cause) : base(MessageFor(source, cause), cause)
    {
        RateLimited = IsRateLimit(cause);
    }

    // For logs: the error type plus the HTTP status when there is one, never the message (it can hold URLs or arguments).
    public static string Describe(Exception error) => error switch
    {
        HttpRequestException { StatusCode: { } code } => $"{error.GetType().Name} {(int)code}",
        Octokit.ApiException { StatusCode: var code } => $"{error.GetType().Name} {(int)code}",
        _ => error.GetType().Name
    };

    // Let the MCP pipeline handle caller cancellation and errors already safe for the client.
    internal static bool ShouldWrap(Exception error, CancellationToken ct) =>
        error is not McpException && !ct.IsCancellationRequested;

    private static bool IsRateLimit(Exception cause) => cause is
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } or
        Octokit.RateLimitExceededException or Octokit.ApiException { StatusCode: HttpStatusCode.TooManyRequests };

    private static string MessageFor(string source, Exception cause) => cause switch
    {
        RateLimitException e => $"{source} is rate limited. Retry in {e.Seconds} seconds.",
        _ when IsRateLimit(cause) => $"{source} is rate limited. Wait a minute before retrying.",
        OperationCanceledException or TimeoutException => $"{source} timed out. Please retry later.",
        JsonException or InvalidDataException => $"{source} returned invalid data. Please retry later.",
        _ => $"{source} is temporarily unavailable. Please retry later."
    };
}

internal sealed class RateLimitException(long seconds)
    : HttpRequestException("Upstream rate limit", null, HttpStatusCode.TooManyRequests)
{
    public long Seconds { get; } = seconds;
}
