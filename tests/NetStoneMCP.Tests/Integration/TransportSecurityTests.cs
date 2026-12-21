using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NetStoneMCP.Services;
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

    [Test]
    public async Task ConcurrentTools_EnforceCallerAndGlobalLimitsAndReleaseSlots()
    {
        var file = Path.GetTempFileName();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var started = new SemaphoreSlim(0);
        try
        {
            File.WriteAllText(file, """[{"name":"alice@example.test","key":"second-secret"},{"name":"bob","key":"third-secret"}]""");
            var logs = new TestLogs();
            var common = new Mock<ICommonService>();
            common.Setup(s => s.GetFFXIVTraditionalChineseLockServerStatus(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken ct) => { started.Release(); return release.Task.WaitAsync(ct); });
            using var server = Create(file: file);
            using var configured = server.WithWebHostBuilder(b => b
                .UseSetting("MCP_MAX_CONCURRENT_TOOLS", "2")
                .UseSetting("MCP_MAX_CONCURRENT_TOOLS_PER_USER", "1")
                .ConfigureTestServices(s => s.AddSingleton(common.Object).AddSingleton<ILoggerProvider>(logs)));
            using var client = configured.CreateClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<JsonElement> Call(string key) =>
                client.CallToolAsync("get_ffxiv_cht_lock_server", new { }, key, timeout.Token);
            var first = Call("test-owner");
            await started.WaitAsync(timeout.Token);
            var sameUser = await Call("test-owner");
            Assert.IsTrue(sameUser.GetProperty("isError").GetBoolean());
            StringAssert.Contains("Retry", sameUser.GetProperty("content")[0].GetProperty("text").GetString());
            var second = Call("second-secret");
            await started.WaitAsync(timeout.Token);
            Assert.IsTrue((await Call("third-secret")).GetProperty("isError").GetBoolean());
            Assert.AreEqual(2, common.Invocations.Count);

            release.SetResult("Ready");
            await Task.WhenAll(first, second);
            StringAssert.Contains("Ready", (await Call("test-owner")).ToString());
            StringAssert.Contains("Ready", (await Call("third-secret")).ToString());
            var output = string.Join("\n", logs.Entries);
            StringAssert.Contains("outcome=busy", output);
            StringAssert.Contains("caller=key:", output);
            StringAssert.DoesNotContain("second-secret", output);
            StringAssert.DoesNotContain("alice@example.test", output);
            StringAssert.DoesNotContain("private-client-name", output);
        }
        finally
        {
            release.TrySetCanceled();
            File.Delete(file);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task CancellationOrTimeoutReturnsTheSlotToTheCaller(bool cancel)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var common = new Mock<ICommonService>();
        common.Setup(s => s.GetFFXIVTraditionalChineseLockServerStatus(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                if (!started.TrySetResult()) return "Ready";
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { stopped.TrySetResult(); }
                return null;
            });
        using var server = Create();
        using var configured = server.WithWebHostBuilder(b => b
            .UseSetting("MCP_TOOL_TIMEOUT_SECONDS", cancel ? "10" : "1")
            .UseSetting("MCP_MAX_CONCURRENT_TOOLS", "1")
            .ConfigureTestServices(s => s.AddSingleton(common.Object)));
        using var client = configured.CreateClient();
        const string tool = "get_ffxiv_cht_lock_server";
        using var abort = new CancellationTokenSource();
        var call = client.CallToolAsync(tool, new { }, "test-owner", abort.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
        {
            abort.Cancel();
            Assert.CatchAsync<OperationCanceledException>(() => call);
        }
        else StringAssert.Contains("timed out", (await call).ToString());
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // The HTTP client can finish cancellation just before the server unwinds its filter.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var result = await client.CallToolAsync(tool, new { }, "test-owner", timeout.Token);
            if (!result.ToString().Contains("Too many tools"))
            {
                StringAssert.Contains("Ready", result.ToString());
                break;
            }
            await Task.Delay(50, timeout.Token);
        }
    }

    [Test]
    public async Task CallerNameLogging_IsExplicitAndDoesNotIncludeKeyValues()
    {
        var logs = new TestLogs();
        using var server = Create();
        using var configured = server.WithWebHostBuilder(b => b
            .UseSetting("MCP_LOG_CALLER_NAMES", "true")
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        using var client = configured.CreateClient();
        await client.CallToolAsync("get_item_recipes", new { id = -42 }, "test-owner");
        var output = string.Join("\n", logs.Entries);
        StringAssert.Contains("caller=owner", output);
        StringAssert.DoesNotContain("test-owner", output);
        StringAssert.DoesNotContain("private-client-name", output);
    }

    [Test]
    public async Task BodyLimitAndRateLimitReturnDistinctResponses()
    {
        using var server = Create();
        using var configured = server.WithWebHostBuilder(b => b
            .UseSetting("MCP_MAX_REQUEST_BODY_BYTES", Encoding.UTF8.GetByteCount(Initialize).ToString())
            .UseSetting("MCP_RATE_LIMIT_PER_MINUTE", "2"));
        using var client = configured.CreateClient();
        using var large = await client.SendAsync(Post(Initialize + " "));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        using var boundary = await client.SendAsync(Post(Initialize));
        Assert.AreEqual(HttpStatusCode.OK, boundary.StatusCode);
        using var limited = await client.SendAsync(Post(Initialize));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Greater(limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 0);
    }

    [TestCase("MCP_MAX_CONCURRENT_TOOLS", "0")]
    [TestCase("MCP_MAX_CONCURRENT_TOOLS_PER_USER", "-1")]
    [TestCase("MCP_MAX_REQUEST_BODY_BYTES", "invalid")]
    public void InvalidResourceLimitsFailAtStartup(string name, string value)
    {
        using var server = Create();
        using var configured = server.WithWebHostBuilder(b => b.UseSetting(name, value));
        StringAssert.Contains(name, Assert.Catch<InvalidOperationException>(() => configured.CreateClient())!.Message);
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
