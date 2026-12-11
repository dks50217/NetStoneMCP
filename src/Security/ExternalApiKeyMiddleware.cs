using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

/// <summary>
/// Requires an API key on requests that arrive on the external (public) port.
/// Requests on any other port (e.g. the internal port used by the Discord bot) pass through unchanged.
/// On success the key's name is stored in <see cref="HttpContext.Items"/> under <see cref="KeyNameItem"/> (used for per-key rate limiting).
/// </summary>
public sealed class ExternalApiKeyMiddleware
{
    public const string KeyNameItem = "McpApiKeyName";

    private readonly RequestDelegate _next;
    private readonly int _externalPort;
    private readonly ApiKeyStore _keys;
    private readonly ILogger<ExternalApiKeyMiddleware> _logger;

    public ExternalApiKeyMiddleware(RequestDelegate next, int externalPort, ApiKeyStore keys, ILogger<ExternalApiKeyMiddleware> logger)
    {
        _next = next;
        _externalPort = externalPort;
        _keys = keys;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Connection.LocalPort != _externalPort)
        {
            await _next(context);
            return;
        }

        // Fail closed: if no key source is configured, the external port rejects everything.
        if (!_keys.IsConfigured)
        {
            _logger.LogWarning("Request on external port {Port} rejected: neither MCP_API_KEY nor MCP_API_KEYS_FILE is configured.", _externalPort);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var provided = ReadProvidedKey(context.Request);
        var keyName = provided is null ? null : _keys.FindName(provided);
        if (keyName is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        context.Items[KeyNameItem] = keyName;
        _logger.LogInformation("External MCP request by key {KeyName}: {Method} {Path}", keyName, context.Request.Method, context.Request.Path);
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
