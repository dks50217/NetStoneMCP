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
    public class ServerStartupTests
    {
        private WebApplicationFactory<Program> _factory = null!;
        private HttpClient _client = null!;

        [OneTimeSetUp]
        public void SetUp()
        {
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
                .UseSetting("TransportType", "SSE")
                // NetStone 初始化會連網下載資料，換成假的
                .ConfigureTestServices(s => s.AddSingleton(new Mock<INetStoneService>().Object)));
            _client = _factory.CreateClient();
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            _client.Dispose();
            _factory.Dispose();
        }

        private static StringContent Rpc(string json) => new(json, Encoding.UTF8, "application/json");

        private async Task<JsonElement> PostAsync(string json, string? sessionId = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/") { Content = Rpc(json) };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            if (sessionId != null) req.Headers.Add("Mcp-Session-Id", sessionId);
            using var res = await _client.SendAsync(req);
            Assert.IsTrue(res.IsSuccessStatusCode, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            var body = await res.Content.ReadAsStringAsync();
            var data = body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("data: "))?[6..] ?? body;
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
            // 有狀態模式才會發 session id；舊式 SSE 也靠這個模式
            Assert.IsTrue(res.Headers.TryGetValues("Mcp-Session-Id", out var ids), "no Mcp-Session-Id: server is running stateless");
            var sessionId = ids!.First();
            using var ack = new HttpRequestMessage(HttpMethod.Post, "/") { Content = Rpc("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") };
            ack.Headers.Accept.ParseAdd("application/json");
            ack.Headers.Accept.ParseAdd("text/event-stream");
            ack.Headers.Add("Mcp-Session-Id", sessionId);
            (await _client.SendAsync(ack)).Dispose();
            return sessionId;
        }

        [Test]
        public async Task StreamableHttp_ListsAllTools()
        {
            var sessionId = await InitializeAsync();

            var result = await PostAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sessionId);

            var names = result.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Select(t => t.GetProperty("name").GetString()).ToList();
            Assert.Greater(names.Count, 20);
            CollectionAssert.Contains(names, "get_craft_profit");
            CollectionAssert.Contains(names, "get_market_arbitrage");
            CollectionAssert.Contains(names, "search_ffxiv_collectable");
        }

        [Test]
        public async Task LegacySse_AnnouncesMessageEndpoint()
        {
            // 公開 connector、docker-compose、兩個 sample 都連 /sse
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get, "/sse");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var res = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            Assert.AreEqual(200, (int)res.StatusCode, "/sse is not mapped (EnableLegacySse off?)");
            using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));
            Assert.AreEqual("event: endpoint", await reader.ReadLineAsync(cts.Token));
            StringAssert.StartsWith("data: /message?sessionId=", await reader.ReadLineAsync(cts.Token));
        }
    }
}
