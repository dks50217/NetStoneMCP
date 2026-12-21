using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

/// <summary>
/// Requires an API key, or a valid Cloudflare Access JWT, on requests that arrive on the external (public) port.
/// Requests on any other port (e.g. the internal port used by the Discord bot) pass through unchanged.
/// On success the key's name is stored in <see cref="HttpContext.Items"/> under <see cref="KeyNameItem"/> (used for per-key rate limiting)
/// and set as <see cref="HttpContext.User"/>, so tool-call logs name the caller and an MCP session can't be reused with another key.
/// </summary>
public sealed class ExternalApiKeyMiddleware
{
    public const string KeyNameItem = "McpApiKeyName";
    public const string AuthenticationType = "NetStoneMCP.External";

    private readonly RequestDelegate _next;
    private readonly int _externalPort;
    private readonly ApiKeyStore _keys;
    private readonly CloudflareAccessValidator _access;
    private readonly ILogger<ExternalApiKeyMiddleware> _logger;

    public ExternalApiKeyMiddleware(RequestDelegate next, int externalPort, ApiKeyStore keys, CloudflareAccessValidator access, ILogger<ExternalApiKeyMiddleware> logger)
    {
        _next = next;
        _externalPort = externalPort;
        _keys = keys;
        _access = access;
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
        if (!_keys.IsConfigured && !_access.IsConfigured)
        {
            _logger.LogWarning("Request on external port {Port} rejected: no API key or Cloudflare Access settings are configured.", _externalPort);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        // Cloudflare Access (OAuth login) first: such requests may also carry Access's own opaque bearer token, which is not one of our keys.
        string? keyName = null;
        var accessJwt = context.Request.Headers[CloudflareAccessValidator.HeaderName].ToString();
        if (!string.IsNullOrEmpty(accessJwt))
        {
            var user = await _access.ValidateAsync(accessJwt, context.RequestAborted);
            keyName = user is null ? null : $"access:{user}";
        }

        if (keyName is null && _keys.IsConfigured)
        {
            var provided = ReadProvidedKey(context.Request);
            keyName = provided is null ? null : _keys.FindName(provided);
        }
        if (keyName is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        context.Items[KeyNameItem] = keyName;
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, keyName), new Claim(ClaimTypes.Name, keyName)], AuthenticationType));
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
