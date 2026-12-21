using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

// Check the actual bound addresses after Kestrel starts and before ApplicationStarted.
// This also covers HTTP_PORTS and Kestrel endpoints that override --urls.
internal sealed class ExternalListenerCheck(int port, bool allowPublicInternal, IServer server, ILogger<ExternalListenerCheck> logger) : IHostedLifecycleService
{
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        var bindings = server.Features.Get<IServerAddressesFeature>()?.Addresses.Select(BindingAddress.Parse).ToArray();
        if (bindings == null || !bindings.Any(address => address.Port == port))
            throw new InvalidOperationException($"MCP_EXTERNAL_PORT={port} does not match any HTTP listener. Check the server binding settings.");

        // In a dual-port deployment the configured port could accidentally name
        // the bot listener. Only loopback listeners may remain unauthenticated.
        foreach (var binding in bindings)
        {
            if (binding.Port == port || binding.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) continue;
            if (IPAddress.TryParse(binding.Host, out var ip) && IPAddress.IsLoopback(ip)) continue;
            if (allowPublicInternal)
            {
                logger.LogWarning("HTTP port {Port} is reachable beyond loopback without authentication (MCP_ALLOW_PUBLIC_INTERNAL_PORTS=true).", binding.Port);
                continue;
            }
            throw new InvalidOperationException(
                $"HTTP port {binding.Port} must bind to loopback or match MCP_EXTERNAL_PORT={port}. Set MCP_ALLOW_PUBLIC_INTERNAL_PORTS=true to allow it.");
        }
        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
