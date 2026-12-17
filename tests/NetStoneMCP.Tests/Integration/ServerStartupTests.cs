using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NetStoneMCP.Services;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Integration
{
    /// <summary>
    /// 實際啟動整個 server。單元測試抓不到的兩次事故：
    /// 升級 SDK 後 /sse 變 404、required + JsonIgnore 讓工具 schema 產生失敗導致 server 起不來。
    /// </summary>
    [TestFixture("SSE")]
    [TestFixture("Http")]
    public class ServerStartupTests(string transport)
    {
        private WebApplicationFactory<Program> _factory = null!;
        private HttpClient _client = null!;

        [OneTimeSetUp]
        public void SetUp()
        {
            var common = new Mock<ICommonService>();
            common.Setup(s => s.GetFFXIVTraditionalChineseLockServerStatus(It.IsAny<CancellationToken>()))
                .ReturnsAsync("test status");
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
                .UseSetting("TransportType", transport)
                .ConfigureTestServices(s => s
                    .AddSingleton(new Mock<INetStoneService>().Object)
                    .AddSingleton(common.Object)));
            _client = _factory.CreateClient();
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            _client.Dispose();
            _factory.Dispose();
        }

        private static StringContent Rpc(string json) => new(json, Encoding.UTF8, "application/json");

        private const string StatusTool = "get_ffxiv_cht_lock_server";

        private async Task<JsonElement> PostAsync(string json, string? sessionId = null, string? method = null, string? name = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/") { Content = Rpc(json) };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            if (sessionId != null)
            {
                req.Headers.Add("Mcp-Session-Id", sessionId);
                req.Headers.Add("MCP-Protocol-Version", "2025-06-18");
            }
            if (method != null)
            {
                req.Headers.Add("Mcp-Method", method);
                req.Headers.Add("MCP-Protocol-Version", "2026-07-28");
                if (name != null) req.Headers.Add("Mcp-Name", name);
            }
            using var res = await _client.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            Assert.IsTrue(res.IsSuccessStatusCode, $"{(int)res.StatusCode} {body}");
            if (method != null) Assert.IsFalse(res.Headers.Contains("Mcp-Session-Id"));
            return ParseResponse(body);
        }

        private static JsonElement ParseResponse(string body)
        {
            var data = body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("data: {"))?[6..] ?? body;
            using var doc = JsonDocument.Parse(data);
            return doc.RootElement.Clone();
        }

        private async Task<string> InitializeAsync()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/")
            {
                Content = Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""")
            };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            using var res = await _client.SendAsync(req);
            Assert.IsTrue(res.IsSuccessStatusCode, $"initialize: {(int)res.StatusCode}");
            AssertInstructions(ParseResponse(await res.Content.ReadAsStringAsync()).GetProperty("result"));
            // 有狀態模式才會發 session id；舊式 SSE 也靠這個模式
            Assert.IsTrue(res.Headers.TryGetValues("Mcp-Session-Id", out var ids), "no Mcp-Session-Id: server is running stateless");
            var sessionId = ids!.First();
            using var ack = new HttpRequestMessage(HttpMethod.Post, "/") { Content = Rpc("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") };
            ack.Headers.Accept.ParseAdd("application/json");
            ack.Headers.Accept.ParseAdd("text/event-stream");
            ack.Headers.Add("Mcp-Session-Id", sessionId);
            ack.Headers.Add("MCP-Protocol-Version", "2025-06-18");
            using var acknowledged = await _client.SendAsync(ack);
            Assert.AreEqual(202, (int)acknowledged.StatusCode);
            return sessionId;
        }

        [Test]
        public async Task StreamableHttp_InitializeClientUsesToolsWithSession()
        {
            var sessionId = await InitializeAsync();

            var result = await PostAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sessionId);

            AssertTools(result);
            var call = await PostAsync($$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"{{StatusTool}}","arguments":{} } }""", sessionId);
            AssertStatus(call);
        }

        [Test]
        public async Task StreamableHttp_DiscoveryClientUsesToolsWithoutSession()
        {
            Task<JsonElement> SendAsync(int id, string method, string? name = null)
            {
                var parameters = new Dictionary<string, object>
                {
                    ["_meta"] = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientInfo"] = new { name = "test", version = "1" },
                        ["io.modelcontextprotocol/clientCapabilities"] = new { }
                    }
                };
                if (name != null)
                {
                    parameters["name"] = name;
                    parameters["arguments"] = new { };
                }
                var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
                return PostAsync(json, method: method, name: name);
            }

            var discovery = (await SendAsync(1, "server/discover")).GetProperty("result");
            AssertInstructions(discovery);
            CollectionAssert.Contains(discovery.GetProperty("supportedVersions").EnumerateArray()
                .Select(v => v.GetString()).ToArray(), "2026-07-28");
            Assert.IsTrue(discovery.GetProperty("capabilities").TryGetProperty("tools", out _));
            AssertTools(await SendAsync(2, "tools/list"));
            AssertStatus(await SendAsync(3, "tools/call", StatusTool));
        }

        private static void AssertStatus(JsonElement response) =>
            Assert.AreEqual("test status", response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());

        private static void AssertInstructions(JsonElement result)
        {
            var instructions = result.GetProperty("instructions").GetString();
            StringAssert.Contains("get_craft_profit", instructions);
            StringAssert.Contains("isPartial", instructions);
            StringAssert.Contains("untrusted", instructions);
        }

        private static void AssertTools(JsonElement result)
        {
            var tools = result.GetProperty("result").GetProperty("tools").EnumerateArray()
                .ToDictionary(t => t.GetProperty("name").GetString()!);
            Assert.AreEqual(27, tools.Count);
            foreach (var (name, tool) in tools)
            {
                var annotations = tool.GetProperty("annotations");
                Assert.IsTrue(annotations.GetProperty("readOnlyHint").GetBoolean(), name);
                Assert.IsFalse(annotations.GetProperty("destructiveHint").GetBoolean(), name);
                Assert.IsTrue(annotations.GetProperty("openWorldHint").GetBoolean(), name);
            }

            JsonElement Parameter(string tool, string parameter) => tools[tool].GetProperty("inputSchema")
                .GetProperty("properties").GetProperty(parameter);
            var categories = Parameter("search_ffxiv_collectable", "category").GetProperty("enum")
                .EnumerateArray().Select(v => v.GetString()).ToArray();
            CollectionAssert.AreEquivalent(FFXIVCollectService.Categories.Split(", "), categories);
            Assert.AreEqual(1, Parameter("get_item_recipes", "id").GetProperty("minimum").GetInt32());
            var items = Parameter("get_market_arbitrage", "items");
            Assert.AreEqual(1, items.GetProperty("minItems").GetInt32());
            Assert.AreEqual(100, items.GetProperty("maxItems").GetInt32());
            AssertRange(Parameter("get_market_arbitrage", "top"), 200);
            foreach (var name in new[] { "get_store_product", "get_store_new_product", "get_store_on_sale_product" })
                AssertRange(Parameter(name, "limit"), 50);

            Assert.IsFalse(Parameter("get_player_info", "includeBio").GetProperty("default").GetBoolean());
            CollectionAssert.AreEquivalent(new[] { "get_market_price", "get_craft_profit", "get_market_arbitrage" },
                tools.Where(t => t.Value.TryGetProperty("outputSchema", out _)).Select(t => t.Key).ToArray());
        }

        private static void AssertRange(JsonElement parameter, int maximum)
        {
            Assert.AreEqual(1, parameter.GetProperty("minimum").GetInt32());
            Assert.AreEqual(maximum, parameter.GetProperty("maximum").GetInt32());
            Assert.AreEqual(10, parameter.GetProperty("default").GetInt32());
        }

        [Test]
        public async Task LegacySse_OnlyMappedInSseMode()
        {
            // Docker Compose 的 Discord bot 仍透過 /sse 連線
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get, "/sse");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var res = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            if (transport == "Http")
            {
                Assert.AreEqual(404, (int)res.StatusCode);
                return;
            }

            Assert.AreEqual(200, (int)res.StatusCode, "/sse is not mapped (EnableLegacySse off?)");
            using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));
            Assert.AreEqual("event: endpoint", await reader.ReadLineAsync(cts.Token));
            StringAssert.StartsWith("data: /message?sessionId=", await reader.ReadLineAsync(cts.Token));
        }
    }
}
