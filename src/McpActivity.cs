using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace NetStoneMCP;

internal sealed class McpActivity
{
    // Observe requests even for capabilities this server does not advertise.
    public static McpMessageHandler ObserveRequests(McpMessageHandler next) => (context, ct) =>
    {
        if (context.JsonRpcMessage is JsonRpcRequest request &&
            request.Method is "server/discover" or "tools/list" or "resources/list" or "resources/templates/list"
                or "resources/read" or "prompts/list" or "prompts/get")
        {
            context.Services?.GetService<ILogger<McpActivity>>()?.LogInformation(
                "MCP {Method} client={Client}", request.Method, Client(context));
        }
        return next(context, ct);
    };

    public static void ToolCompleted(RequestContext<CallToolRequestParams> context, string outcome, TimeSpan elapsed,
        int requests, int cacheHits, int cacheMisses)
    {
        var name = (context.MatchedPrimitive as McpServerTool)?.ProtocolTool.Name ?? "unknown";
        context.Services?.GetService<ILogger<McpActivity>>()?.LogInformation(
            "MCP {Method} client={Client} tool={Tool} outcome={Outcome} elapsedMs={ElapsedMs} httpRequests={HttpRequests} cacheHits={CacheHits} cacheMisses={CacheMisses} caller={Caller}",
            "tools/call", Client(context), name, outcome, (long)elapsed.TotalMilliseconds, requests, cacheHits, cacheMisses, Caller(context));
    }

    // The key name or access:<email> set by ExternalApiKeyMiddleware after it checked the caller; never the key itself.
    // Calls on the internal port (or over stdio) have no caller.
    private static string Caller(MessageContext context) =>
        context.User?.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : "internal";

    // Client names are self-reported. Use bounded labels, never raw names, arguments, URIs or results.
    private static string Client(MessageContext context)
    {
        var name = context.JsonRpcMessage.Context?.ClientInfo?.Name ?? context.Server.ClientInfo?.Name;
        if (string.IsNullOrWhiteSpace(name)) return "unknown";
        if (name.Contains("muse", StringComparison.OrdinalIgnoreCase)) return "muse";
        if (name.Contains("claude", StringComparison.OrdinalIgnoreCase))
            return name.Contains("duet", StringComparison.OrdinalIgnoreCase) ? "claude-duet" : "claude";
        return "other";
    }
}
