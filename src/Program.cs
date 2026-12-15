using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetStoneMCP.Security;
using NetStoneMCP.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

builder.Logging.AddConsole(consoleLogOptions =>
{
    consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Information;
});

var transportType = builder.Configuration["TransportType"];

var mcpBuilder = builder.Services
    .AddMcpServer();

if (transportType == "SSE")
{
    mcpBuilder.WithHttpTransport();
}
else
{
    mcpBuilder.WithStdioServerTransport();
}

mcpBuilder.WithToolsFromAssembly();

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

var app = builder.Build();

await InitNetStone(app);

if (transportType == "SSE")
{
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
}

await app.RunAsync();

