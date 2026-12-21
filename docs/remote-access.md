# Remote access (self-hosting)

Use `TransportType=Http` for Streamable HTTP. Choose `TransportType=SSE` when an older connector or the sample Discord bot also needs legacy SSE. Both modes accept Streamable HTTP at `/`.

## Before upgrading a remote deployment

The default Host list now accepts only loopback names. **Add every host name that reaches the MCP server to `AllowedHosts` before restarting.** For Docker Compose, put the settings in `.env` and recreate the container. Keep the loopback entries for the Discord bot. Check the names in your API key file against the rules below.

```dotenv
AllowedHosts=localhost;127.0.0.1;[::1];mcp.example.com;login.example.com
# Only needed for clients that send Origin
MCP_ALLOWED_ORIGINS=https://app.example.com;http://localhost:6274
```

- `AllowedHosts` checks the HTTP `Host` received by ASP.NET Core on every listener. If Cloudflare Tunnel or a reverse proxy rewrites it, list the actual forwarded host and validate the public host at the proxy. Omit schemes and ports. Wildcards and unspecified addresses such as `0.0.0.0` are invalid. Unlisted hosts receive HTTP 400.
- `MCP_ALLOWED_ORIGINS` checks the requesting application's scheme, host and port on Streamable HTTP and legacy SSE. Use exact origins with no paths, trailing slashes or wildcards. Missing headers are allowed. Present but invalid, repeated or unlisted origins receive HTTP 403, including when the list is empty. This check does not enable browser CORS or grant access. OAuth callback URLs and client names do not determine the origin.
- Both lists are read at startup. Stdio ignores these HTTP settings.

## Listener and authentication

Set `MCP_EXTERNAL_PORT` to the local port on which the server receives traffic from your tunnel or reverse proxy. This setting enables authentication and rate limiting on that port. Configure the listener separately using `--urls` or `ASPNETCORE_URLS`. Startup fails if the setting is present but empty, outside 1–65535, malformed or missing from the bound listeners. Omitting the setting keeps local mode without authentication or rate limiting.

For a tunnel running on the same host, with an API key or Cloudflare Access already configured, use the following command.

```sh
AllowedHosts='localhost;127.0.0.1;[::1];mcp.example.com' MCP_EXTERNAL_PORT=5001 dotnet run --project src/NetStoneMCP.csproj -- --TransportType=Http --urls http://127.0.0.1:5001
```

Expose only the protected port. When `MCP_EXTERNAL_PORT` is configured, other ports are unauthenticated and must bind to loopback. The Docker setup binds the Discord bot listener to `127.0.0.1:5000` and publishes port 5001. If the bot runs in another container and must reach an internal port over the container network, set `MCP_ALLOW_PUBLIC_INTERNAL_PORTS=true`. Startup then logs a warning for each such port instead of failing. Don't publish those ports to the host or LAN, and add the host name the bot uses (for example the container name) to `AllowedHosts`. Use `https://<your-host>/` for Streamable HTTP or `https://<your-host>/sse` for legacy SSE in SSE mode.

## API keys

Clients send `Authorization: Bearer <key>` or `X-API-Key: <key>`.

- `MCP_API_KEY` identifies the owner of a single key.
- `MCP_API_KEYS_FILE`: a JSON file with one key per person. Changes apply without a restart; set `"enabled": false` to revoke a key, or give it an `"expires"` time after which it stops working. Comments and trailing commas are allowed. If the file can't be parsed, the previously loaded keys stay in effect and the file is read again a couple of seconds later, so a save caught half-way doesn't stick.

```json
[
  { "name": "alice", "key": "<random key>", "enabled": true, "expires": "2027-03-31T00:00:00+08:00" },
  { "name": "bob", "key": "<random key>", "enabled": false }
]
```

Enabled entries require unique, nonempty names. Names are trimmed and compared case-insensitively for uniqueness. Control characters, `owner`, `internal` and the `access:` prefix are reserved. Each enabled key must be unique, distinct from the owner key and free of surrounding whitespace. Disable the old entry when rotating a key under the same name. Keep each name assigned to the same person, since the name identifies the caller for sessions and rate limits.

An invalid entry rejects the whole update. **Previously loaded keys remain active until a valid update is loaded** or the file is removed. On the first load an invalid file supplies no keys. To change the file atomically, write a new file next to it and rename it over the old one.

Generate a key with `openssl rand -hex 32`. Access logins need a nonempty email or subject. An MCP session belongs to the caller identity that opened it.

### Caller privacy

Request and tool logs name API key callers by their key name (`caller=alice`). Cloudflare Access logins get a pseudonym such as `caller=access:90A2AA9B4FA4D351`, consistent within a process and changed on restart. Session ownership and quotas still use the authenticated identity. Set `MCP_LOG_CALLER_NAMES=true` only when operators need the original email addresses or subjects in logs. The API key value is never used as a label.

When running in Docker, mount the folder that holds the file (for example `./config:/config:ro`) rather than the file itself: many editors replace the file on save, and a single-file bind mount would keep pointing at the old one.

## OAuth login with Cloudflare Access

For clients that support OAuth (such as Claude and Meta Muse), users can log in instead of using a key:

1. In Cloudflare Zero Trust, create a self-hosted Access application for a hostname that routes to the external port, with an Allow policy (for example, a list of emails) and a login method such as One-time PIN.
2. In the application's **Advanced settings**, turn on **Managed OAuth** and add your client's redirect URIs (for Claude: `https://claude.ai/api/mcp/auth_callback` and `https://claude.com/api/mcp/auth_callback`; for Meta Muse: `https://agent.meta.ai/api/hatch/oauth/callback`).
3. Set `MCP_CF_ACCESS_TEAM_DOMAIN` (e.g. `https://<team>.cloudflareaccess.com`) and `MCP_CF_ACCESS_AUD` (the application's **Application Audience (AUD) Tag**).

The server validates the `Cf-Access-Jwt-Assertion` header (signature, issuer, audience, expiry, with one minute of clock skew) using the team's published signing keys, so it doesn't rely on Cloudflare being in front: a request that skips Access is rejected. Signing keys are cached for an hour and fetched again once when a token names an unknown key. If Cloudflare can't be reached, the cached keys stay in use and the next fetch waits 30 seconds, so requests aren't held up by repeated timeouts. Logged-in users have individual rate limits and pseudonymous caller labels by default.

Use a separate hostname for Access, and keep the API-key hostname for clients that can't do OAuth.

## Resource limits

Each external caller gets `MCP_RATE_LIMIT_PER_MINUTE` HTTP requests per minute (default 60). Wait for the number of seconds in `Retry-After` after an HTTP 429. Internal listeners skip this rate limit.

All listeners enforce `MCP_MAX_REQUEST_BODY_BYTES` (default 262144 bytes). Reduce the payload after HTTP 413. Kestrel and reverse proxies may enforce smaller limits.

The server accepts up to `MCP_MAX_CONCURRENT_TOOLS` active tool calls (default 20), with up to `MCP_MAX_CONCURRENT_TOOLS_PER_USER` per authenticated caller (default 5). Internal and Stdio calls use the global limit. Open SSE streams and tool discovery do not consume tool slots. Excess calls receive a tool error immediately. Wait two seconds and reduce parallel calls before retrying. Configure positive integers for both concurrency limits and the body size, then restart.

Each tool call has a timeout (`MCP_TOOL_TIMEOUT_SECONDS`, default 30 seconds) and a budget of 40 requests through registered HTTP clients. See [tool limits](./tools.md#tool-errors-and-partial-results) for library exceptions.

## What this protects, and what it doesn't

Every tool is read-only and queries public FFXIV data, so a leaked key costs upstream quota, not data. That is why access is all-or-nothing per key. Before adding a tool that reads private data (for example files on the host) or changes anything, add a per-key list of allowed tools and keep that tool off the external port by default.
