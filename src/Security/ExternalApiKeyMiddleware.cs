using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

/// <summary>
/// Requires an API key on requests that arrive on the external (public) port.
/// Requests on any other port (e.g. the internal port used by the Discord bot) pass through unchanged.
/// </summary>
public sealed class ExternalApiKeyMiddleware
{
    private readonly RequestDelegate _next;
    private readonly int _externalPort;
    private readonly byte[]? _apiKey;
    private readonly ILogger<ExternalApiKeyMiddleware> _logger;

    public ExternalApiKeyMiddleware(RequestDelegate next, int externalPort, string? apiKey, ILogger<ExternalApiKeyMiddleware> logger)
    {
        _next = next;
        _externalPort = externalPort;
        _apiKey = string.IsNullOrEmpty(apiKey) ? null : Encoding.UTF8.GetBytes(apiKey);
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Connection.LocalPort != _externalPort)
        {
            await _next(context);
            return;
        }

        // Fail closed: if no key is configured, the external port rejects everything.
        if (_apiKey is null)
        {
            _logger.LogWarning("Request on external port {Port} rejected: MCP_API_KEY is not configured.", _externalPort);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var provided = ReadProvidedKey(context.Request);
        if (provided is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), _apiKey))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        await _next(context);
    }

    private static string? ReadProvidedKey(HttpRequest request)
    {
        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authorization["Bearer ".Length..].Trim();
        }

        var apiKeyHeader = request.Headers["X-API-Key"].ToString();
        return string.IsNullOrEmpty(apiKeyHeader) ? null : apiKeyHeader.Trim();
    }
}
