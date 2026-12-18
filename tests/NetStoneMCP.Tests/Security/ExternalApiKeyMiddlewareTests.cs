using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetStoneMCP.Security;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Security;

[TestFixture]
public class ExternalApiKeyMiddlewareTests
{
    private const int InternalPort = 5000;
    private const int ExternalPort = 5001;
    private const string Key = "test-secret";

    private static (ExternalApiKeyMiddleware Middleware, Func<bool> NextCalled) Create(string? apiKey = Key)
    {
        var called = false;
        var middleware = new ExternalApiKeyMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            ExternalPort,
            new ApiKeyStore(apiKey, null),
            new CloudflareAccessValidator(null, null),
            NullLogger<ExternalApiKeyMiddleware>.Instance);
        return (middleware, () => called);
    }

    private static DefaultHttpContext Context(int port, string? authorization = null, string? apiKeyHeader = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.LocalPort = port;
        if (authorization is not null) context.Request.Headers.Authorization = authorization;
        if (apiKeyHeader is not null) context.Request.Headers["X-API-Key"] = apiKeyHeader;
        return context;
    }

    [Test]
    public async Task InternalPort_WithoutKey_PassesThrough()
    {
        var (middleware, nextCalled) = Create();
        var context = Context(InternalPort);

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.True);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task ExternalPort_WithoutKey_Returns401()
    {
        var (middleware, nextCalled) = Create();
        var context = Context(ExternalPort);

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    [Test]
    public async Task ExternalPort_WithWrongKey_Returns401()
    {
        var (middleware, nextCalled) = Create();
        var context = Context(ExternalPort, authorization: "Bearer wrong");

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    [Test]
    public async Task ExternalPort_WithBearerKey_PassesThrough()
    {
        var (middleware, nextCalled) = Create();
        var context = Context(ExternalPort, authorization: $"Bearer {Key}");

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.True);
        Assert.That(context.Items[ExternalApiKeyMiddleware.KeyNameItem], Is.EqualTo(ApiKeyStore.OwnerName));
        Assert.That(context.User.Identity?.IsAuthenticated, Is.True);
        Assert.That(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, Is.EqualTo(ApiKeyStore.OwnerName));
    }

    [Test]
    public async Task ExternalPort_WithXApiKeyHeader_PassesThrough()
    {
        var (middleware, nextCalled) = Create();
        var context = Context(ExternalPort, apiKeyHeader: Key);

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.True);
    }

    [Test]
    public async Task UseMiddleware_WithEmptyKey_BuildsPipelineAndRejectsExternalOnly()
    {
        // Mirrors Program.cs registration when MCP_API_KEY is unset.
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseMiddleware<ExternalApiKeyMiddleware>(ExternalPort, new ApiKeyStore(string.Empty, null), new CloudflareAccessValidator(null, null));
        app.Run(_ => Task.CompletedTask);
        var pipeline = app.Build();

        var external = Context(ExternalPort);
        await pipeline(external);
        Assert.That(external.Response.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));

        var internalContext = Context(InternalPort);
        await pipeline(internalContext);
        Assert.That(internalContext.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task ExternalPort_WhenKeyNotConfigured_Returns503()
    {
        var (middleware, nextCalled) = Create(apiKey: null);
        var context = Context(ExternalPort, authorization: "Bearer anything");

        await middleware.InvokeAsync(context);

        Assert.That(nextCalled(), Is.False);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status503ServiceUnavailable));
    }
}
