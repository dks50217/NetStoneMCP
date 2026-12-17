using Microsoft.Extensions.Configuration;

namespace NetStoneMCP;

internal enum TransportMode { Stdio, Http, SSE }

internal static class TransportSettings
{
    // Choose the host before creating it. Resolve both spellings within each source
    // so an environment alias can override a TransportType set in appsettings.json.
    public static TransportMode Resolve(string[] args)
    {
        using var config = new ConfigurationManager();
        config.SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddCommandLine(args);

        foreach (var source in ((IConfigurationRoot)config).Providers.Reverse())
        {
            if (source.TryGet("TransportType", out var value) || source.TryGet("TRANSPORT_TYPE", out value))
            {
                return value?.Trim().ToLowerInvariant() switch
                {
                    "stdio" => TransportMode.Stdio,
                    "http" => TransportMode.Http,
                    "sse" => TransportMode.SSE,
                    _ => throw new InvalidOperationException("TransportType must be Stdio, Http or SSE.")
                };
            }
        }

        return TransportMode.Stdio;
    }
}
