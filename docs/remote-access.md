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
- `MCP_API_KEYS_FILE`: a JSON file with one key per person. Changes apply without a restart; set `"enabled": false` to revoke a key. Comments and trailing commas are allowed. If the file can't be parsed, the previously loaded keys stay in effect.

```json
[
  { "name": "alice", "key": "<random key>", "enabled": true },
  { "name": "bob", "key": "<random key>", "enabled": false }
]
```

Generate a key with `openssl rand -hex 32`. Requests are logged with the key's name, never the key itself.

When running in Docker, mount the folder that holds the file (for example `./config:/config:ro`) rather than the file itself: many editors replace the file on save, and a single-file bind mount would keep pointing at the old one.

## OAuth login with Cloudflare Access

For clients that support OAuth (such as Claude and Meta Muse), users can log in instead of using a key:

1. In Cloudflare Zero Trust, create a self-hosted Access application for a hostname that routes to the external port, with an Allow policy (for example, a list of emails) and a login method such as One-time PIN.
2. In the application's **Advanced settings**, turn on **Managed OAuth** and add your client's redirect URIs (for Claude: `https://claude.ai/api/mcp/auth_callback` and `https://claude.com/api/mcp/auth_callback`; for Meta Muse: `https://agent.meta.ai/api/hatch/oauth/callback`).
3. Set `MCP_CF_ACCESS_TEAM_DOMAIN` (e.g. `https://<team>.cloudflareaccess.com`) and `MCP_CF_ACCESS_AUD` (the application's **Application Audience (AUD) Tag**).

The server validates the `Cf-Access-Jwt-Assertion` header (signature, issuer, audience, expiry) using the team's published signing keys, so it doesn't rely on Cloudflare being in front: a request that skips Access is rejected. Logged-in users are rate limited and logged as `access:<email>`.

Use a separate hostname for Access, and keep the API-key hostname for clients that can't do OAuth.

## Rate limiting

Each key or logged-in user gets `MCP_RATE_LIMIT_PER_MINUTE` requests per minute (default 60); over the limit returns 429. Internal ports aren't limited.
