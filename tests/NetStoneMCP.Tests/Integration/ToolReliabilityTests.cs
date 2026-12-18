using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Integration;

public class ToolReliabilityTests
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private int _requests;
    private readonly ActivityLogs _activity = new();

    private sealed class ActivityLogs : ILoggerProvider, ILogger
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Entries = new();
        public ILogger CreateLogger(string categoryName) =>
            categoryName == "NetStoneMCP.McpActivity" ? this : NullLogger.Instance;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
            => Entries.Enqueue(format(state, error));
    }

    [OneTimeSetUp]
    public void Start()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("TransportType", "Http")
            .UseSetting("MCP_TOOL_TIMEOUT_SECONDS", "1")
            .UseSetting("McpCache:MarketSeconds", "0")
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(_activity).ConfigureHttpClientDefaults(client =>
                client.ConfigurePrimaryHttpMessageHandler(() => new TestApi(() => Interlocked.Increment(ref _requests))))));
        _client = _factory.CreateClient();
        _client.Timeout = TimeSpan.FromSeconds(8);
    }

    [OneTimeTearDown]
    public void Stop()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private sealed class TestApi(Action count) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            count();
            var uri = request.RequestUri!;
            if (uri.Host == "ffxivcollect.com" && uri.AbsolutePath == "/api/fashions")
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[{"name":"Parasol"}]}""") };
            if (uri.Host == "ffxivcollect.com" && uri.AbsolutePath == "/api/achievements")
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"results":[{"id":7,"name":"Battle I","points":5,"reward":{"type":"Title","title":{"name":"Hero"}}},
                                {"id":8,"name":"Battle II","points":10}]}
                    """) };
            if (uri.Host == "v2.xivapi.com")
            {
                var query = Uri.UnescapeDataString(uri.Query);
                if (query.Contains("Name=\"Potion\"") || query.Contains("Name~\"Pot\""))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""
                        {"results":[{"row_id":4551,"fields":{"Name":"Potion"}}]}
                        """) };
                if (uri.Query.Contains("ItemResult=4551"))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""
                        {"results":[{"fields":{"ItemResult":{"value":4551,"fields":{"Name":"Potion"}},"AmountResult":3}}]}
                        """) };
                if (uri.Query.Contains("ItemResult=1200"))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""
                        {"results":[{"fields":{"Ingredient":[{"value":2}],"AmountIngredient":[1]}}]}
                        """) };
                if (uri.Query.Contains("ItemResult=1000"))
                {
                    var recipe = new { fields = new
                    {
                        Ingredient = Enumerable.Range(2000, 45).Select(value => new { value }),
                        AmountIngredient = Enumerable.Repeat(1, 45)
                    }};
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { results = new[] { recipe } }) };
                }
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[]}""") };
            }

            if (uri.AbsolutePath.Contains("/aggregated/"))
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[{"itemId":111,"nq":{"recentPurchase":{"world":{"price":20}}}}]}""") };
            switch (Uri.UnescapeDataString(uri.Segments.Last()))
            {
                case "worlds": return new(HttpStatusCode.OK) { Content = new StringContent("""[{"id":1,"name":"Home"}]""") };
                case "data-centers": return new(HttpStatusCode.OK) { Content = new StringContent("""[{"name":"DC","worlds":[1]}]""") };
                case "111,112": return new(HttpStatusCode.OK) { Content = new StringContent("""{"items":{"111":{"itemID":111}}}""") };
                case "1200,2": return new(HttpStatusCode.OK) { Content = new StringContent("""{"items":{"1200":{"itemID":1200,"minPriceHQ":100}}}""") };
                case "101": throw new HttpRequestException("private upstream details");
                case "102":
                    var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
                    return response;
                case "103": await Task.Delay(Timeout.Infinite, ct); break;
                case "104": return new(HttpStatusCode.NotFound);
                case "105": return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
                case "106": return new(HttpStatusCode.OK) { Content = new StringContent("""{"itemID":106,"minPriceNQ":42}""") };
            }
            throw new InvalidOperationException("Unexpected test request");
        }
    }

    private async Task<JsonElement> Call(string name, object arguments)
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
        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, body);
        var data = body.Split('\n').FirstOrDefault(line => line.StartsWith("data: {"))?[6..] ?? body;
        using var doc = JsonDocument.Parse(data);
        Assert.IsTrue(doc.RootElement.TryGetProperty("result", out var result), data);
        return result.Clone();
    }

    private static void AssertToolError(JsonElement result, string expected)
    {
        Assert.IsTrue(result.GetProperty("isError").GetBoolean(), result.ToString());
        Assert.IsFalse(result.TryGetProperty("structuredContent", out _));
        StringAssert.Contains(expected, result.GetProperty("content")[0].GetProperty("text").GetString());
        StringAssert.DoesNotContain("private upstream details", result.ToString());
    }

    [TestCase("get_item_recipes", """{"id":0}""", "positive item ID")]
    [TestCase("get_item_recipes", """{"name":" "}""", "positive item ID")]
    [TestCase("get_item_recipes", """{"id":-1,"name":"Potion"}""", "positive item ID")]
    [TestCase("get_item_by_name", """{"name":" "}""", "partial item name")]
    [TestCase("get_house_information", """{"world":" "}""", "world")]
    [TestCase("get_store_new_product", """{"limit":0}""", "limit")]
    [TestCase("get_store_on_sale_product", """{"limit":51}""", "limit")]
    [TestCase("get_store_product", """{"name":"Mounts","limit":-1}""", "limit")]
    [TestCase("get_market_arbitrage", """{"homeWorld":"Mana","items":[]}""", "1 to 100")]
    [TestCase("get_market_arbitrage", """{"homeWorld":"Tonberry","items":["Potion"],"top":201}""", "top")]
    [TestCase("get_market_arbitrage", """{"homeWorld":"Tonberry","items":["Potion"," "]}""", "Each item")]
    [TestCase("get_market_price", """{"worldOrDataCenter":" ","item":"Potion"}""", "world")]
    [TestCase("get_craft_profit", """{"worldOrDataCenter":"Mana","item":"-1"}""", "positive item ID")]
    [TestCase("search_ffxiv_collectable", """{"category":"unknown","name":""}""", "Unknown category")]
    [TestCase("search_ffxiv_collectable", """{"category":"mounts","offset":-1}""", "offset")]
    [TestCase("search_ffxiv_collectable", """{"category":"mounts","limit":51}""", "limit")]
    [TestCase("get_ffxiv_achievement", """{"limit":0}""", "limit")]
    [TestCase("get_ffxiv_achievement", """{"offset":-1}""", "offset")]
    public async Task InvalidArgumentsFailBeforeAnyUpstreamRequest(string tool, string json, string expected)
    {
        var before = _requests;
        AssertToolError(await Call(tool, JsonSerializer.Deserialize<JsonElement>(json)), expected);
        Assert.AreEqual(before, _requests);
    }

    [Test]
    public async Task ArbitrageRejectsOversizedBatchBeforeResolvingNames()
    {
        var before = _requests;
        var items = Enumerable.Repeat("Potion", 101).ToArray();
        AssertToolError(await Call("get_market_arbitrage", new { homeWorld = "Tonberry", items }), "1 to 100");
        Assert.AreEqual(before, _requests);
    }

    [TestCase("accessory")]
    [TestCase("時尚配件")]
    [TestCase("时尚配件")]
    public async Task CollectableAliasAndEmptyNameStillReturnCountOnly(string category)
    {
        var result = await Call("search_ffxiv_collectable", new { category, name = "" });
        var page = JsonSerializer.Deserialize<JsonElement>(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.IsTrue(JsonElement.DeepEquals(result.GetProperty("structuredContent"), page));
        Assert.AreEqual(1, page.GetProperty("total").GetInt32());
        Assert.AreEqual(0, page.GetProperty("results").GetArrayLength());
        Assert.IsFalse(page.GetProperty("hasMore").GetBoolean());
        Assert.IsFalse(page.TryGetProperty("nextOffset", out _));
    }

    [Test]
    public async Task ActivityLog_RecordsToolOutcomeAndRequestCountWithoutRawInput()
    {
        _activity.Entries.Clear();
        await Call("get_item_by_name", new { name = "sensitive-search-term" });
        await Call("get_item_by_name", new { name = "sensitive-search-term" });
        await Call("get_item_recipes", new { id = -42 });
        var logs = string.Join("\n", _activity.Entries);
        StringAssert.Contains("tools/call client=muse tool=get_item_by_name outcome=ok", logs);
        StringAssert.Contains("httpRequests=1 cacheHits=0 cacheMisses=1", logs);
        StringAssert.Contains("httpRequests=0 cacheHits=1 cacheMisses=0", logs);
        StringAssert.Contains("tool=get_item_recipes outcome=error", logs);
        StringAssert.Contains("httpRequests=0 cacheHits=0 cacheMisses=0", logs);
        StringAssert.DoesNotContain("sensitive-search-term", logs);
        StringAssert.DoesNotContain("private-client-name", logs);
    }

    [Test]
    public async Task RecipeName_ResolvesOnceAndSharesCachedRecipeWithId()
    {
        var before = _requests;
        var response = await Call("get_item_recipes", new { name = " Potion " });
        var recipes = response.GetProperty("structuredContent");
        Assert.AreEqual(3, recipes[0].GetProperty("amountResult").GetInt32());
        Assert.AreEqual(2, _requests - before);
        var byName = await Call("get_item_recipes", new { name = "potion" });
        var byId = await Call("get_item_recipes", new { id = 4551, name = "Ignored" });
        Assert.IsTrue(JsonElement.DeepEquals(recipes, byName.GetProperty("structuredContent")));
        Assert.IsTrue(JsonElement.DeepEquals(recipes, byId.GetProperty("structuredContent")));
        Assert.AreEqual(2, _requests - before);
    }

    [Test]
    public async Task PartialRecipeName_SuggestsIdsWithoutGuessing()
    {
        var before = _requests;
        AssertToolError(await Call("get_item_recipes", new { name = "Pot" }), "Potion (4551)");
        Assert.AreEqual(2, _requests - before);
    }

    [Test]
    public async Task AchievementPage_MatchesLegacyJsonAndIncludesNestedRewards()
    {
        var reply = await Call("get_ffxiv_achievement", new { name = "Battle", limit = 1 });
        var page = reply.GetProperty("structuredContent");
        var text = reply.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.IsTrue(JsonElement.DeepEquals(page, JsonSerializer.Deserialize<JsonElement>(text)));
        Assert.AreEqual(2, page.GetProperty("total").GetInt32());
        Assert.AreEqual(1, page.GetProperty("nextOffset").GetInt32());
        var reward = page.GetProperty("results")[0].GetProperty("reward");
        Assert.AreEqual("Hero", reward.GetProperty("title").GetProperty("name").GetString());
        Assert.IsFalse(reward.TryGetProperty("item", out _));
    }

    [TestCase("101", "Universalis is temporarily unavailable")]
    [TestCase("102", "17 seconds")]
    [TestCase("103", "timed out")]
    [TestCase("104", "Market not found")]
    [TestCase("105", "invalid data")]
    public async Task MarketFailureIsActionable(string item, string expected)
    {
        var result = await Call("get_market_price", new { worldOrDataCenter = "Mana", item });
        AssertToolError(result, expected);
    }

    [Test]
    public async Task PartialArbitragePreservesResultArrayAndReportsMissingItem()
    {
        var reply = await Call("get_market_arbitrage", new { homeWorld = "Home", items = new[] { "111", "112" } });
        var data = reply.GetProperty("structuredContent");
        Assert.IsTrue(data.GetProperty("isPartial").GetBoolean());
        Assert.AreEqual(112, data.GetProperty("missingItemIds")[0].GetInt32());
        Assert.AreEqual(0, data.GetProperty("result").GetArrayLength());
    }

    [Test]
    public async Task MissingIngredientPriceOmitsProfitAndReportsWarning()
    {
        var reply = await Call("get_craft_profit", new { worldOrDataCenter = "Mana", item = "1200" });
        var data = reply.GetProperty("structuredContent");
        Assert.IsTrue(data.GetProperty("isPartial").GetBoolean());
        Assert.Greater(data.GetProperty("warnings").GetArrayLength(), 0);
        Assert.IsFalse(data.TryGetProperty("profitPerUnit", out _));
        Assert.IsFalse(data.TryGetProperty("craftCostPerUnit", out _));
    }

    [Test]
    public async Task EmptyItemSearchIsSuccessful()
    {
        var result = await Call("get_item_by_name", new { name = "Absent" });
        Assert.IsFalse(result.TryGetProperty("isError", out var error) && error.GetBoolean());
        Assert.AreEqual("[]", result.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.AreEqual(0, result.GetProperty("structuredContent").GetArrayLength());
    }

    [Test]
    public async Task ConfiguredZeroMarketLifetime_RefetchesAcrossToolCalls()
    {
        var before = _requests;
        for (var i = 0; i < 2; i++)
        {
            var price = await Call("get_market_price", new { worldOrDataCenter = "Gaia", item = "106" });
            Assert.AreEqual(42, price.GetProperty("structuredContent").GetProperty("minPriceNQ").GetInt32());
        }
        Assert.AreEqual(2, _requests - before);
    }

    [Test]
    public async Task ParallelRecipeRequestsShareOneBudgetAndNextCallGetsFreshBudget()
    {
        var before = _requests;
        var result = await Call("get_craft_profit", new { worldOrDataCenter = "Mana", item = "1000" });
        AssertToolError(result, "request limit");
        Assert.AreEqual(40, _requests - before);

        var next = await Call("get_market_price", new { worldOrDataCenter = "Mana", item = "106" });
        Assert.AreEqual(42, next.GetProperty("structuredContent").GetProperty("minPriceNQ").GetInt32());
    }
}
