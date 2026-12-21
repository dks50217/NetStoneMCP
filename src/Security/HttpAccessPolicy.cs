using System.Globalization;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

internal sealed class HttpAccessPolicy
{
    private const string LocalHosts = "localhost;127.0.0.1;[::1]";
    private readonly HashSet<string> _origins = new(StringComparer.OrdinalIgnoreCase);
    public int? ExternalPort { get; }

    public HttpAccessPolicy(IConfiguration config, IServiceCollection services)
    {
        if (config["MCP_EXTERNAL_PORT"] is string raw)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException("MCP_EXTERNAL_PORT must be a port number from 1 to 65535.");
            ExternalPort = port;
            // Opt-in for deployments where an unauthenticated port must be reachable from other containers (e.g. a bot in a separate container).
            var allowPublicInternal = config.GetValue<bool>("MCP_ALLOW_PUBLIC_INTERNAL_PORTS");
            services.AddHostedService(sp => new ExternalListenerCheck(port, allowPublicInternal, sp.GetRequiredService<IServer>(),
                sp.GetRequiredService<ILogger<ExternalListenerCheck>>()));
        }

        // The container can run from a directory without appsettings.json.
        var hosts = (config["AllowedHosts"] ?? LocalHosts).Split(';', StringSplitOptions.TrimEntries);
        if (hosts.Any(h => h is "0.0.0.0" or "[::]" || h.Contains('*') ||
            Uri.CheckHostName(h) == UriHostNameType.Unknown || (h.Contains(':') && !h.StartsWith('['))))
            throw new InvalidOperationException("AllowedHosts must contain exact host names without ports, separated by semicolons.");
        services.PostConfigure<HostFilteringOptions>(options =>
        {
            options.AllowedHosts = hosts;
            options.AllowEmptyHosts = false;
            options.IncludeFailureMessage = false;
        });

        foreach (var entry in (config["MCP_ALLOWED_ORIGINS"] ?? "").Split(';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            _origins.Add(ParseOrigin(entry) ?? throw new InvalidOperationException(
                "MCP_ALLOWED_ORIGINS must contain HTTP(S) origins without paths, separated by semicolons."));
        }
    }

    public Task ValidateOriginAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Headers.TryGetValue("Origin", out var values) ||
            (values.Count == 1 && ParseOrigin(values[0]) is string origin && _origins.Contains(origin)))
            return next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static string? ParseOrigin(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return null;

        // Compare with the serialized origin so URI normalization cannot hide paths,
        // credentials, whitespace or multiple values. Accept explicit default ports.
        var origin = $"{uri.Scheme}://{uri.Authority}";
        return string.Equals(value, origin, StringComparison.OrdinalIgnoreCase) ||
            (uri.IsDefaultPort && string.Equals(value, $"{origin}:{uri.Port}", StringComparison.OrdinalIgnoreCase))
            ? origin : null;
    }
}
