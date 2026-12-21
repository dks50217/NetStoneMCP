using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Integration;

internal sealed class TestLogs : ILoggerProvider, ILogger
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Entries = new();
    public ILogger CreateLogger(string categoryName) => this;
    public void Dispose() { }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        => Entries.Enqueue(format(state, error) + error);
}

internal static class ToolTestClient
{
    public static async Task<JsonElement> CallToolAsync(this HttpClient client, string name, object arguments, string? key = null, CancellationToken ct = default)
    {
        var payload = new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new
            {
                name, arguments,
                _meta = new Dictionary<string, object>
                {
                    ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                    ["io.modelcontextprotocol/clientInfo"] = new { name = "Meta Muse private-client-name", version = "1" },
                    ["io.modelcontextprotocol/clientCapabilities"] = new { }
                }
            }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/") { Content = JsonContent.Create(payload) };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("Mcp-Method", "tools/call");
        request.Headers.Add("Mcp-Name", name);
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        if (key != null) request.Headers.Add("X-API-Key", key);
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, body);
        var data = body.Split('\n').FirstOrDefault(line => line.StartsWith("data: {"))?[6..] ?? body;
        using var doc = JsonDocument.Parse(data);
        Assert.IsTrue(doc.RootElement.TryGetProperty("result", out var result), data);
        return result.Clone();
    }
}
