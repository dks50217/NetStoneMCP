using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NetStoneMCP.Security;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Security;

[TestFixture]
public class CloudflareAccessValidatorTests
{
    private const string Team = "https://team.cloudflareaccess.com";
    private const string Aud = "test-aud";

    private static RsaSecurityKey NewKey(string kid) => new(RSA.Create(2048)) { KeyId = kid };

    private static string Jwks(params RsaSecurityKey[] keys) => JsonSerializer.Serialize(new
    {
        keys = keys.Select(k =>
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(k);
            return new { kty = "RSA", kid = k.KeyId, use = "sig", alg = "RS256", n = jwk.N, e = jwk.E };
        })
    });

    private static string Token(RsaSecurityKey key, string issuer = Team, string audience = Aud, DateTime? expires = null,
        Claim[]? identity = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(identity ?? [new Claim("email", "alice@example.com"), new Claim("sub", "user-1")]),
            NotBefore = DateTime.UtcNow.AddMinutes(-10),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(5),
            IssuedAt = DateTime.UtcNow.AddMinutes(-10),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        });

    private static CloudflareAccessValidator Validator(Func<string> jwks, Action? onFetch = null) =>
        new(Team, Aud, fetchJwks: _ => { onFetch?.Invoke(); return Task.FromResult(jwks()); });

    [Test]
    public void CallerLabels_CorrelateWithoutExposingEmail()
    {
        var labels = new CallerLabels();
        const string alice = "access:alice@example.com";
        var label = labels.Format(alice);
        StringAssert.StartsWith("access:", label);
        StringAssert.DoesNotContain("alice", label);
        Assert.AreEqual(label, labels.Format(alice));
        Assert.AreNotEqual(label, labels.Format("access:bob@example.com"));
        Assert.AreNotEqual(label, new CallerLabels().Format(alice));
        Assert.AreEqual(alice, new CallerLabels(true).Format(alice));
        Assert.AreEqual("alice", labels.Format("alice"), "key names are operator-chosen and logged as-is");
    }

    [Test]
    public async Task ValidToken_ReturnsEmail()
    {
        var key = NewKey("k1");
        var validator = Validator(() => Jwks(key));

        Assert.That(await validator.ValidateAsync(Token(key)), Is.EqualTo("alice@example.com"));
    }

    [Test]
    public async Task MissingEmail_RequiresAnIdentifiableSubject()
    {
        var key = NewKey("k1");
        var validator = Validator(() => Jwks(key));
        Assert.AreEqual("user-1", await validator.ValidateAsync(Token(key, identity: [new Claim("sub", "user-1")])));
        Assert.IsNull(await validator.ValidateAsync(Token(key, identity: [])));
    }

    [Test]
    public async Task WrongAudienceIssuerOrExpired_ReturnsNull()
    {
        var key = NewKey("k1");
        var validator = Validator(() => Jwks(key));

        Assert.That(await validator.ValidateAsync(Token(key, audience: "other-app")), Is.Null);
        Assert.That(await validator.ValidateAsync(Token(key, issuer: "https://evil.cloudflareaccess.com")), Is.Null);
        Assert.That(await validator.ValidateAsync(Token(key, expires: DateTime.UtcNow.AddMinutes(-5))), Is.Null);
        Assert.That(await validator.ValidateAsync("not-a-jwt"), Is.Null);
    }

    [Test]
    public async Task TokenSignedByUnknownKey_ReturnsNull()
    {
        var trusted = NewKey("k1");
        var attacker = NewKey("k1"); // same kid, different key
        var validator = Validator(() => Jwks(trusted));

        Assert.That(await validator.ValidateAsync(Token(attacker)), Is.Null);
    }

    [Test]
    public async Task RotatedKey_RefetchesOnceAfterMinInterval()
    {
        var oldKey = NewKey("old");
        var newKey = NewKey("new");
        var published = Jwks(oldKey);
        var fetches = 0;
        var validator = Validator(() => published, () => fetches++);

        Assert.That(await validator.ValidateAsync(Token(oldKey)), Is.Not.Null);
        published = Jwks(oldKey, newKey);

        // Within the minimum refresh interval the cached keys are kept, so the new key is not known yet.
        Assert.That(await validator.ValidateAsync(Token(newKey)), Is.Null);
        Assert.That(fetches, Is.EqualTo(1));
    }

    [Test]
    public async Task FailedKeyFetch_BacksOffInsteadOfRefetchingOnEveryRequest()
    {
        var key = NewKey("k1");
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var fetches = 0;
        var cloudflareDown = true;
        var validator = new CloudflareAccessValidator(Team, Aud, fetchJwks: _ =>
        {
            fetches++;
            return cloudflareDown ? throw new HttpRequestException("unreachable") : Task.FromResult(Jwks(key));
        }, timeProvider: clock);

        Assert.That(await validator.ValidateAsync(Token(key)), Is.Null);
        Assert.That(await validator.ValidateAsync(Token(key)), Is.Null);
        Assert.That(fetches, Is.EqualTo(1), "second request reuses the failure instead of waiting on Cloudflare again");

        cloudflareDown = false;
        clock.Now += CloudflareAccessValidator.RetryAfterFailedFetch;
        Assert.That(await validator.ValidateAsync(Token(key)), Is.EqualTo("alice@example.com"));
        Assert.That(fetches, Is.EqualTo(2));
    }

    [Test]
    public async Task NotConfigured_ReturnsNull()
    {
        var key = NewKey("k1");
        var validator = new CloudflareAccessValidator(null, Aud, fetchJwks: _ => Task.FromResult(Jwks(key)));

        Assert.That(validator.IsConfigured, Is.False);
        Assert.That(await validator.ValidateAsync(Token(key)), Is.Null);
    }

    [Test]
    public async Task Middleware_AcceptsAccessJwt_EvenWithForeignBearerToken()
    {
        var key = NewKey("k1");
        var called = false;
        var middleware = new ExternalApiKeyMiddleware(
            _ => { called = true; return Task.CompletedTask; },
            5001,
            new ApiKeyStore("owner-key", null),
            Validator(() => Jwks(key)),
            NullLogger<ExternalApiKeyMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Connection.LocalPort = 5001;
        context.Request.Headers[CloudflareAccessValidator.HeaderName] = Token(key);
        context.Request.Headers.Authorization = "Bearer oauth:opaque-access-token";

        await middleware.InvokeAsync(context);

        Assert.That(called, Is.True);
        Assert.That(context.Items[ExternalApiKeyMiddleware.KeyNameItem], Is.EqualTo("access:alice@example.com"));
        Assert.That(context.User.Identity?.Name, Is.EqualTo("access:alice@example.com"));
    }

    [Test]
    public async Task Middleware_InvalidAccessJwtWithoutKey_Returns401()
    {
        var key = NewKey("k1");
        var middleware = new ExternalApiKeyMiddleware(
            _ => Task.CompletedTask,
            5001,
            new ApiKeyStore(null, null),
            Validator(() => Jwks(key)),
            NullLogger<ExternalApiKeyMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Connection.LocalPort = 5001;
        context.Request.Headers[CloudflareAccessValidator.HeaderName] = Token(NewKey("k1"));

        await middleware.InvokeAsync(context);

        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
