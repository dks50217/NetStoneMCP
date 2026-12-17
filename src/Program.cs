using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    // SDK 1.0 起舊式 SSE (/sse, /message) 預設關閉；公開 connector、docker 與 sample 都還在用 /sse
    // ponytail: 舊式 SSE 沒有背壓，靠外部端口的 key 驗證 + rate limit 擋；client 全改用 Streamable HTTP（根路徑 /）後拿掉
    // 新版預設 stateless，但舊式 SSE 需要 session，維持 0.3 時的有狀態模式（單一實例部署沒差）
#pragma warning disable MCP9004
    mcpBuilder.WithHttpTransport(o => { o.Stateless = false; o.EnableLegacySse = true; });
#pragma warning restore MCP9004
}
else
{
    mcpBuilder.WithStdioServerTransport();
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


// 讓整合測試能用 WebApplicationFactory<Program> 啟動整個 server
public partial class Program;
