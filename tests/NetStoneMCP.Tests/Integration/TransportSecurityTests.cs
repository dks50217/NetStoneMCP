using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Integration;

public class TransportSecurityTests
{
    private const string Initialize = """
        {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}
        """;
    private const string Initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";
    private const string ListTools = """{"jsonrpc":"2.0","method":"tools/list","id":2}""";
    private const string Allowed = "https://app.example.test";

    // TestServer has no socket. Set its local port independently of the client-supplied Host.
    private sealed class ExternalPort : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, invoke) =>
            {
                context.Connection.LocalPort = 5001;
                return invoke(context);
            });
            next(app);
        };
    }

    private static WebApplicationFactory<Program> Create(string transport = "Http", string? file = null,
        string port = "5001", string origins = Allowed, string hosts = "localhost;mcp.example.test",
        string urls = "http://127.0.0.1:5001", bool allowPublicInternal = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("TransportType", transport)
            .UseSetting("urls", urls)
            .UseSetting("AllowedHosts", hosts)
            .UseSetting("MCP_ALLOWED_ORIGINS", origins)
            .UseSetting("MCP_EXTERNAL_PORT", port)
            .UseSetting("MCP_API_KEY", "test-owner")
            .UseSetting("MCP_API_KEYS_FILE", file ?? "")
            .UseSetting("MCP_ALLOW_PUBLIC_INTERNAL_PORTS", allowPublicInternal ? "true" : "false")
            .ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ExternalPort>()));

    private static HttpRequestMessage Post(string payload, string? key = "test-owner", string? session = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/") { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (key != null) request.Headers.Add("X-API-Key", key);
        if (session != null)
        {
            request.Headers.Add("Mcp-Session-Id", session);
            request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        }
        return request;
    }

    [TestCase("Http")]
    [TestCase("SSE")]
    public async Task SessionBelongsToTheAuthenticatedCaller(string transport)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """[{"name":"second","key":"test-second"}]""");
            using var factory = Create(transport, file);
            using var client = factory.CreateClient();
            using var init = await client.SendAsync(Post(Initialize));
            Assert.AreEqual(HttpStatusCode.OK, init.StatusCode);
            var session = init.Headers.GetValues("Mcp-Session-Id").Single();
            using var ack = await client.SendAsync(Post(Initialized, session: session));
            Assert.AreEqual(HttpStatusCode.Accepted, ack.StatusCode);

            using var other = await client.SendAsync(Post(Initialize, "test-second"));
            Assert.AreEqual(HttpStatusCode.OK, other.StatusCode);
            using var denied = await client.SendAsync(Post(ListTools, "test-second", session));
            Assert.That(denied.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            using var original = await client.SendAsync(Post(ListTools, session: session));
            Assert.AreEqual(HttpStatusCode.OK, original.StatusCode);
            StringAssert.Contains("get_player_info", await original.Content.ReadAsStringAsync());
        }
        finally { File.Delete(file); }
    }

    [TestCase(null, HttpStatusCode.OK)]
    [TestCase(Allowed, HttpStatusCode.OK)]
    [TestCase("https://APP.example.test:443", HttpStatusCode.OK)]
    [TestCase("https://app.example.test:8443", HttpStatusCode.Forbidden)]
    [TestCase("http://app.example.test", HttpStatusCode.Forbidden)]
    [TestCase("https://app.example.test/path", HttpStatusCode.Forbidden)]
    [TestCase("https://user@app.example.test", HttpStatusCode.Forbidden)]
    [TestCase("https://other.example.test", HttpStatusCode.Forbidden)]
    [TestCase("null", HttpStatusCode.Forbidden)]
    public async Task OriginMatchesOnlyTheConfiguredOrigin(string? origin, HttpStatusCode expected)
    {
        using var factory = Create();
        using var client = factory.CreateClient();
        using var request = Post(Initialize);
        request.Headers.Host = "mcp.example.test:443";
        if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(expected, response.StatusCode);
    }

    [Test]
    public async Task LegacySse_MessageEndpointRequiresTheStreamOwner()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """[{"name":"second","key":"test-second"}]""");
            using var factory = Create("SSE", file);
            using var client = factory.CreateClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var stream = new HttpRequestMessage(HttpMethod.Get, "/sse");
            stream.Headers.Accept.ParseAdd("text/event-stream");
            stream.Headers.Add("X-API-Key", "test-owner");
            using var response = await client.SendAsync(stream, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.AreEqual("event: endpoint", await reader.ReadLineAsync(timeout.Token));
            var endpoint = await reader.ReadLineAsync(timeout.Token);
            StringAssert.StartsWith("data: /message?sessionId=", endpoint);
            var path = new Uri(endpoint![6..], UriKind.Relative);
            using var foreign = Post(Initialize, "test-second");
            foreign.RequestUri = path;
            using var denied = await client.SendAsync(foreign, timeout.Token);
            Assert.That(denied.StatusCode, Is.AnyOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound));
            using var owner = Post(Initialize);
            owner.RequestUri = path;
            using var accepted = await client.SendAsync(owner, timeout.Token);
            Assert.AreEqual(HttpStatusCode.Accepted, accepted.StatusCode);
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task LocalMode_RejectsUnknownHostAndUnconfiguredOrigins()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("TransportType", "Http").UseSetting("MCP_ALLOWED_ORIGINS", ""));
        using var client = factory.CreateClient();
        using var untrusted = Post(Initialize, null);
        untrusted.Headers.Host = "other.example.test";
        using var badHost = await client.SendAsync(untrusted);
        Assert.AreEqual(HttpStatusCode.BadRequest, badHost.StatusCode);

        using var browser = Post(Initialize, null);
        browser.Headers.Add("Origin", Allowed);
        using var blocked = await client.SendAsync(browser);
        Assert.AreEqual(HttpStatusCode.Forbidden, blocked.StatusCode);

        using var local = Post(Initialize, null);
        local.Headers.Host = "127.0.0.1:5000";
        using var accepted = await client.SendAsync(local);
        Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Test]
    public async Task PresentButEmptyOriginIsInvalid()
    {
        using var factory = Create();
        // HttpClient drops empty headers, so supply the empty field directly to TestServer.
        var result = await factory.Server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
            context.Request.Headers["Origin"] = "";
        });
        Assert.AreEqual(403, result.Response.StatusCode);
    }

    [Test]
    public async Task HostAndOriginDoNotReplaceAuthentication()
    {
        using var factory = Create();
        using var client = factory.CreateClient();
        using var request = Post(Initialize, null);
        request.Headers.Add("Origin", Allowed);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        using var unknown = Post(Initialize);
        unknown.Headers.Host = "other.example.test";
        using var rejected = await client.SendAsync(unknown);
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [TestCase("GET", "/sse")]
    [TestCase("POST", "/message")]
    [TestCase("DELETE", "/")]
    public async Task RejectMultipleOriginsBeforeAuthentication(string method, string path)
    {
        using var factory = Create("SSE");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("Origin", new[] { Allowed, Allowed });
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [TestCase("invalid")]
    [TestCase("")]
    [TestCase("0")]
    [TestCase("65536")]
    [TestCase("5002")]
    public void MisconfiguredPortStopsStartup(string port)
    {
        using var factory = Create(port: port);
        var error = Assert.Catch<InvalidOperationException>(() => factory.CreateClient());
        StringAssert.Contains("MCP_EXTERNAL_PORT", error!.Message);
    }

    [Test]
    public void DualPortDeployment_LeavesOnlyLoopbackUnprotected()
    {
        const string urls = "http://127.0.0.1:5000;http://0.0.0.0:5001";
        using var correct = Create(urls: urls);
        using var client = correct.CreateClient();
        using var swapped = Create(port: "5000", urls: urls);
        var error = Assert.Catch<InvalidOperationException>(() => swapped.CreateClient());
        StringAssert.Contains("MCP_EXTERNAL_PORT", error!.Message);
    }

    [Test]
    public void PublicInternalPort_StartsOnlyWithOptIn()
    {
        const string urls = "http://0.0.0.0:5000;http://0.0.0.0:5001";
        using var blocked = Create(urls: urls);
        var error = Assert.Catch<InvalidOperationException>(() => blocked.CreateClient());
        StringAssert.Contains("MCP_ALLOW_PUBLIC_INTERNAL_PORTS", error!.Message);

        using var allowed = Create(urls: urls, allowPublicInternal: true);
        using var client = allowed.CreateClient();
    }

    [TestCase("https://example.test/path", "localhost", "MCP_ALLOWED_ORIGINS")]
    [TestCase("*", "localhost", "MCP_ALLOWED_ORIGINS")]
    [TestCase("", "*", "AllowedHosts")]
    [TestCase("", "localhost;[::]", "AllowedHosts")]
    [TestCase("", "0.0.0.0", "AllowedHosts")]
    public void InvalidAllowListsStopStartup(string origins, string hosts, string setting)
    {
        using var factory = Create(origins: origins, hosts: hosts);
        var error = Assert.Catch<InvalidOperationException>(() => factory.CreateClient());
        StringAssert.Contains(setting, error!.Message);
    }
}
