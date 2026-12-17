using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using NetStoneMCP;
using NetStoneMCP.Security;
using NetStoneMCP.Services;

var transport = TransportSettings.Resolve(args);
IHostApplicationBuilder builder = transport == TransportMode.Stdio
    ? Host.CreateApplicationBuilder(args)
    : WebApplication.CreateBuilder(args);

if (transport == TransportMode.Stdio)
    builder.Logging.ClearProviders();

builder.Logging.AddConsole(consoleLogOptions =>
{
    // stdout is reserved for JSON-RPC, even when trace logging is enabled.
    consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
});

var mcpBuilder = builder.Services.AddMcpServer();

if (transport == TransportMode.Stdio)
{
    mcpBuilder.WithStdioServerTransport();
}
else
{
    mcpBuilder.WithHttpTransport(options =>
    {
        // Keep sessions for initialize clients and serve 2026-07-28 requests statelessly.
        options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients;
#pragma warning disable MCP9004 // Older connectors and the Discord sample still use /sse.
        options.EnableLegacySse = transport == TransportMode.SSE;
#pragma warning restore MCP9004
    });
}

// 工具輸出只給 LLM 讀，不會嵌進 HTML：
// - 中日文不轉成 \uXXXX（一個字從 1 字元變 6 字元，繁中服資料最吃虧）
// - null 欄位不輸出（收藏、角色資料有大量依分類才有值的欄位）
mcpBuilder.WithToolsFromAssembly(serializerOptions: new JsonSerializerOptions(ModelContextProtocol.McpJsonUtilities.DefaultOptions)
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
});

builder.Services.AddMemoryCache();

builder.Services.AddSingleton<INetStoneService, NetStoneService>();
builder.Services.AddHttpClient<ICommonService, CommonService>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120 Safari/537.36");
});
builder.Services.AddHttpClient<IPaissaHouseService, PaissaHouseService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});
builder.Services.AddHttpClient<IStoreService, StoreService>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120 Safari/537.36");
});
builder.Services.AddHttpClient<IXIVAPIService, XIVAPIService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});
builder.Services.AddHttpClient<IUniversalisService, UniversalisService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});
builder.Services.AddHttpClient<ILodeStoneNewsService, LodeStoneNewsService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});
builder.Services.AddHttpClient<IThaliakService, ThaliakService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});
builder.Services.AddScoped<ICustomService, CustomService>();
builder.Services.AddScoped<ICraftProfitService, CraftProfitService>();
builder.Services.AddHttpClient<IFFXIVCollectService, FFXIVCollectService>(client =>
{
    client.DefaultRequestHeaders.Add("User-Agent", "NetStoneMCP/1.0 (https://github.com/dks50217/NetStoneMCP)");
});

static async Task InitNetStone(IHost host)
{
    try
    {
        var netStoneService = host.Services.GetRequiredService<INetStoneService>();
        await netStoneService.InitializeAsync();
    }
    catch (Exception ex)
    {
        var logger = host.Services.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Initial NetStoneService initialization failed. Subsequent requests may retry.");
    }
}

if (builder is HostApplicationBuilder stdioBuilder)
{
    var host = stdioBuilder.Build();
    await InitNetStone(host);
    await host.RunAsync();
    return;
}

// Optional public port for remote connectors (Meta Muse, Claude custom connectors).
// Requests on this port need a key (MCP_API_KEY or one from MCP_API_KEYS_FILE) or a Cloudflare Access login, and are rate limited per key/user;
// all other ports keep the original, unauthenticated and unlimited behavior.
var hasExternalPort = int.TryParse(builder.Configuration["MCP_EXTERNAL_PORT"], out var externalPort);
if (hasExternalPort)
{
    var perMinute = int.TryParse(builder.Configuration["MCP_RATE_LIMIT_PER_MINUTE"], out var limit) && limit > 0 ? limit : 60;
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            context.Items[ExternalApiKeyMiddleware.KeyNameItem] is string keyName
                ? RateLimitPartition.GetFixedWindowLimiter(keyName, _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) })
                : RateLimitPartition.GetNoLimiter(string.Empty));
    });
}

var app = ((WebApplicationBuilder)builder).Build();

await InitNetStone(app);

if (hasExternalPort)
{
    var keys = new ApiKeyStore(
        builder.Configuration["MCP_API_KEY"],
        builder.Configuration["MCP_API_KEYS_FILE"],
        app.Services.GetRequiredService<ILogger<ApiKeyStore>>());
    var access = new CloudflareAccessValidator(
        builder.Configuration["MCP_CF_ACCESS_TEAM_DOMAIN"],
        builder.Configuration["MCP_CF_ACCESS_AUD"],
        app.Services.GetRequiredService<ILogger<CloudflareAccessValidator>>());
    app.UseMiddleware<ExternalApiKeyMiddleware>(externalPort, keys, access);
    app.UseRateLimiter(); // after the key check, so it can partition by key name
}

app.MapMcp();
await app.RunAsync();


// 讓整合測試能用 WebApplicationFactory<Program> 啟動整個 server
public partial class Program;
