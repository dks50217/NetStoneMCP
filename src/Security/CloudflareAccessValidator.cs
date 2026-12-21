using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace NetStoneMCP.Security;

/// <summary>
/// Validates the Cf-Access-Jwt-Assertion header that Cloudflare Access adds after a user logs in
/// (e.g. through Managed OAuth). Checks signature (team JWKS), issuer (team domain), audience (app AUD tag) and lifetime.
/// </summary>
public sealed class CloudflareAccessValidator
{
    public const string HeaderName = "Cf-Access-Jwt-Assertion";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan KeysMaxAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromMinutes(1);
    // After a failed fetch, wait this long before the next try, so requests don't each wait out the HTTP timeout while Cloudflare is unreachable.
    public static readonly TimeSpan RetryAfterFailedFetch = TimeSpan.FromSeconds(30);

    private readonly string? _teamDomain;
    private readonly string? _audience;
    private readonly Func<CancellationToken, Task<string>> _fetchJwks;
    private readonly ILogger? _logger;
    private readonly TimeProvider _time;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IList<SecurityKey> _keys = [];
    private DateTimeOffset _keysFetchedAt = DateTimeOffset.MinValue;
    private long _nextFetchAttemptTicks; // 0 when the last fetch succeeded

    /// <param name="teamDomain">e.g. https://myteam.cloudflareaccess.com</param>
    /// <param name="audience">The Access application's AUD tag.</param>
    /// <param name="fetchJwks">Override for tests; defaults to GET {teamDomain}/cdn-cgi/access/certs.</param>
    public CloudflareAccessValidator(string? teamDomain, string? audience, ILogger? logger = null, Func<CancellationToken, Task<string>>? fetchJwks = null, TimeProvider? timeProvider = null)
    {
        _teamDomain = string.IsNullOrWhiteSpace(teamDomain) ? null : teamDomain.Trim().TrimEnd('/');
        _audience = string.IsNullOrWhiteSpace(audience) ? null : audience.Trim();
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
        _fetchJwks = fetchJwks ?? (ct => Http.GetStringAsync($"{_teamDomain}/cdn-cgi/access/certs", ct));
    }

    public bool IsConfigured => _teamDomain is not null && _audience is not null;

    /// <summary>Returns the user's email (or subject) when the token is valid, otherwise null.</summary>
    public async Task<string?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var result = await ValidateWithKeysAsync(token, forceRefresh: false, cancellationToken);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // Cloudflare rotated its signing keys: refetch once and retry.
            result = await ValidateWithKeysAsync(token, forceRefresh: true, cancellationToken);
        }

        if (!result.IsValid)
        {
            _logger?.LogWarning("Rejected Cloudflare Access token ({ErrorType}).", result.Exception?.GetType().Name);
            return null;
        }

        var email = result.Claims.TryGetValue("email", out var e) ? e as string : null;
        var subject = result.Claims.TryGetValue("sub", out var s) ? s as string : null;
        // Never assign unrelated logins a shared fallback identity.
        return !string.IsNullOrWhiteSpace(email) ? email : !string.IsNullOrWhiteSpace(subject) ? subject : null;
    }

    private async Task<TokenValidationResult> ValidateWithKeysAsync(string token, bool forceRefresh, CancellationToken cancellationToken)
    {
        var keys = await GetKeysAsync(forceRefresh, cancellationToken);
        return await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = _teamDomain,
            ValidAudience = _audience,
            IssuerSigningKeys = keys,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        });
    }

    private async Task<IList<SecurityKey>> GetKeysAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        if (!IsStale(now, forceRefresh) || now.UtcTicks < Volatile.Read(ref _nextFetchAttemptTicks))
        {
            return _keys;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            now = _time.GetUtcNow();
            if (IsStale(now, forceRefresh) && now.UtcTicks >= Volatile.Read(ref _nextFetchAttemptTicks))
            {
                var json = await _fetchJwks(cancellationToken);
                _keys = new JsonWebKeySet(json).GetSigningKeys();
                _keysFetchedAt = _time.GetUtcNow();
                Volatile.Write(ref _nextFetchAttemptTicks, 0);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException)
        {
            // Keep using the previous keys if Cloudflare can't be reached, and back off before the next try.
            // A request the client itself cancelled says nothing about Cloudflare, so it doesn't start a back-off.
            if (!cancellationToken.IsCancellationRequested)
            {
                Volatile.Write(ref _nextFetchAttemptTicks, (_time.GetUtcNow() + RetryAfterFailedFetch).UtcTicks);
                _logger?.LogError("Could not fetch Cloudflare Access signing keys ({ErrorType}). Retrying in {Seconds}s.",
                    NetStoneMCP.Services.UpstreamException.Describe(ex), RetryAfterFailedFetch.TotalSeconds);
            }
        }
        finally
        {
            _refreshLock.Release();
        }

        return _keys;
    }

    private bool IsStale(DateTimeOffset now, bool forceRefresh)
    {
        var age = now - _keysFetchedAt;
        return _keys.Count == 0 || age > KeysMaxAge || (forceRefresh && age > MinRefreshInterval);
    }
}
