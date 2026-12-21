# Remote access (self-hosting)

Use `TransportType=Http` for Streamable HTTP. Choose `TransportType=SSE` when an older connector or the sample Discord bot also needs legacy SSE. Both modes accept Streamable HTTP at `/`.

Set `MCP_EXTERNAL_PORT` to the port on which the server receives traffic from your tunnel or reverse proxy. This setting enables authentication and rate limiting on that port. Configure the listener separately using `--urls` or `ASPNETCORE_URLS`. For example, with a tunnel running on the same host and an API key or Cloudflare Access already configured, use the following command.

```sh
MCP_EXTERNAL_PORT=5001 dotnet run --project src/NetStoneMCP.csproj -- --TransportType=Http --urls http://127.0.0.1:5001
```

Expose only the protected port. Other ports stay unauthenticated, so keep them internal. Use `https://<your-host>/` for Streamable HTTP or `https://<your-host>/sse` for legacy SSE in SSE mode.

## API keys

Clients send `Authorization: Bearer <key>` or `X-API-Key: <key>`.

- `MCP_API_KEY`: a single key, logged as `owner`.
- `MCP_API_KEYS_FILE`: a JSON file with one key per person. Changes apply without a restart; set `"enabled": false` to revoke a key, or give it an `"expires"` time after which it stops working. Comments and trailing commas are allowed. If the file can't be parsed, the previously loaded keys stay in effect and the file is read again a couple of seconds later, so a save caught half-way doesn't stick.

```json
[
  { "name": "alice", "key": "<random key>", "enabled": true, "expires": "2027-03-31T00:00:00+08:00" },
  { "name": "bob", "key": "<random key>", "enabled": false }
]
```

To change the file without anyone reading a half-written copy, write a new file next to it and rename it over the old one.

Generate a key with `openssl rand -hex 32`. Requests and tool calls are logged with the key's name (`caller=alice`, or `caller=access:<email>` for Cloudflare Access logins), never the key itself. An MCP session belongs to the key or login that opened it and can't be continued with another one.

When running in Docker, mount the folder that holds the file (for example `./config:/config:ro`) rather than the file itself: many editors replace the file on save, and a single-file bind mount would keep pointing at the old one.

## OAuth login with Cloudflare Access

For clients that support OAuth (such as Claude and Meta Muse), users can log in instead of using a key:

1. In Cloudflare Zero Trust, create a self-hosted Access application for a hostname that routes to the external port, with an Allow policy (for example, a list of emails) and a login method such as One-time PIN.
2. In the application's **Advanced settings**, turn on **Managed OAuth** and add your client's redirect URIs (for Claude: `https://claude.ai/api/mcp/auth_callback` and `https://claude.com/api/mcp/auth_callback`; for Meta Muse: `https://agent.meta.ai/api/hatch/oauth/callback`).
3. Set `MCP_CF_ACCESS_TEAM_DOMAIN` (e.g. `https://<team>.cloudflareaccess.com`) and `MCP_CF_ACCESS_AUD` (the application's **Application Audience (AUD) Tag**).

The server validates the `Cf-Access-Jwt-Assertion` header (signature, issuer, audience, expiry, with one minute of clock skew) using the team's published signing keys, so it doesn't rely on Cloudflare being in front: a request that skips Access is rejected. Signing keys are cached for an hour and fetched again once when a token names an unknown key. If Cloudflare can't be reached, the cached keys stay in use and the next fetch waits 30 seconds, so requests aren't held up by repeated timeouts. Logged-in users are rate limited and logged as `access:<email>`.

Use a separate hostname for Access, and keep the API-key hostname for clients that can't do OAuth.

## Rate limiting

Each key or logged-in user gets `MCP_RATE_LIMIT_PER_MINUTE` requests per minute (default 60); over the limit returns 429. Internal ports aren't limited.

Each tool call is also limited by a timeout (`MCP_TOOL_TIMEOUT_SECONDS`, default 30 seconds) and to 40 upstream HTTP requests.

## What this protects, and what it doesn't

Every tool is read-only and queries public FFXIV data, so a leaked key costs upstream quota, not data. That is why access is all-or-nothing per key. Before adding a tool that reads private data (for example files on the host) or changes anything, add a per-key list of allowed tools and keep that tool off the external port by default.
