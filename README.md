# NetStone.MCP

[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/dks50217/NetStoneMCP)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)

A .NET 10 [MCP](https://modelcontextprotocol.io/) server for Final Fantasy XIV. Works with Claude (Desktop, custom connectors, Duet), Cursor, ChatGPT and Discord bots over **Stdio**, **Streamable HTTP** or **legacy SSE**.

Data from [NetStone](https://github.com/xivapi/NetStone) (Lodestone), [PaissaDB](https://github.com/zhudotexe/FFXIV_PaissaHouse), [FFXIV Collect](https://ffxivcollect.com/), [XIVAPI v2](https://xivapi.com/), [Lodestone News](https://lodestonenews.com/), [Thaliak](https://thaliak.xiv.dev/), [FFXIV Teamcraft](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft) (Traditional Chinese item names, MIT) and the Square Enix Store.

## Use the hosted server

A hosted instance is available for Claude, Claude Duet, Meta Muse and other MCP clients. Access is by request: send the maintainer a direct message to get the connector URL and your login or key.

> This is a lightweight, self-hosted hobby project. It runs on a home server and is provided as-is, with no uptime guarantee; access may be revoked at any time. Each user is limited to 60 requests per minute.

<p align="center">
  <img src="./docs/sample7.png" alt="Claude Duet checking FFXIV housing availability via the NetStone connector" height="640"/>
  <img src="./docs/sample8.png" alt="Meta Muse checking FFXIV housing availability via the NetStone connector" height="640"/>
</p>

## Run it yourself

**Claude Desktop (Stdio)** — Run `dotnet build src/NetStoneMCP.csproj` once, then add this entry to `claude_desktop_config.json`.

```json
{
  "mcpServers": {
    "netstone-mcp": {
      "command": "dotnet",
      "args": ["run", "--project", "C:\\path\\to\\NetStoneMCP\\src\\NetStoneMCP.csproj", "--no-build", "--", "--TransportType=Stdio"]
    }
  }
}
```

**Streamable HTTP** — Connect to `http://localhost:5000/`.

```bash
dotnet run --project src/NetStoneMCP.csproj -- --TransportType=Http
```

**Legacy SSE** — Use `--TransportType=SSE` for clients that require `http://localhost:5000/sse`. This also keeps Streamable HTTP available at `/`. Both HTTP modes support sessionless `server/discover` (2026-07-28) and session-based `initialize` clients.

**Docker (server + Discord bot)**:

```bash
cp .env.example .env   # configure the keys and add any public host names to AllowedHosts
docker compose up -d --build
```

**Remote access** — Add the host names received by the server to `AllowedHosts`. Configure an HTTP listener and set `MCP_EXTERNAL_PORT` to its port number to require an API key or a Cloudflare Access (OAuth) login and apply per-user rate limits. Clients that send an `Origin` also need an entry in `MCP_ALLOWED_ORIGINS`. See [docs/remote-access.md](./docs/remote-access.md).

## Tools

| Area | Tools |
|---|---|
| Character & social (Lodestone) | `get_player_info`, `get_player_class_job`, `get_character_mount_count`, `get_fc_information`, `get_fc_members`, `get_linkshell_information`, `get_crossworld_linkshell_information` |
| Collectibles (FFXIV Collect) | `search_ffxiv_collectable` (mounts, minions, emotes, hairstyles, orchestrions, BLU spells, bardings, fashions), `get_ffxiv_achievement` |
| Items & crafting (XIVAPI) | `get_item_by_name`, `get_item_recipes`. Item tools also accept Traditional Chinese names, e.g. 高級治療劑 |
| Market (Universalis) | `get_market_price`, `get_craft_profit` (recipe tree + market prices → craft cost and profit), `get_market_arbitrage` (buy on another world in the data center, resell on your home world) |
| Housing & servers | `get_house_information`, `get_data_center`, `get_world`, `get_ffxiv_cht_lock_server` |
| News, versions & store | `ffxiv_get_current_maintenance`, `ffxiv_get_topics`, `ffxiv_get_post`, `get_ffxiv_latest_versions`, `get_ffxiv_latest_chn_text_patch`, `get_store_categories`, `get_store_new_product`, `get_store_on_sale_product`, `get_store_product` |

For parameters, structured output, pagination, errors, caching and activity logs, see [docs/tools.md](./docs/tools.md).

## Configuration

Transport selection uses command-line arguments first, then environment variables, then `appsettings.json` in the working directory. Within each source, `TransportType` takes precedence over `TRANSPORT_TYPE`. Values are case-insensitive. Stdio opens no HTTP listener and sends logs to stderr.

| Variable | Default | Description |
|---|---|---|
| `TransportType` / `TRANSPORT_TYPE` | `Stdio` | `Stdio`, `Http` (Streamable HTTP), or `SSE` (Streamable HTTP plus legacy SSE) |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Accepted HTTP Host names, separated by semicolons, without ports |
| `MCP_ALLOWED_ORIGINS` | *(none)* | Exact HTTP(S) origins separated by semicolons. Requests without an Origin proceed to normal authentication |
| `MCP_EXTERNAL_PORT` | *(none)* | Public port for remote clients; requires an API key or Cloudflare Access login |
| `MCP_ALLOW_PUBLIC_INTERNAL_PORTS` | `false` | Allow ports other than `MCP_EXTERNAL_PORT` to bind beyond loopback, unauthenticated. Only for a private network, such as a bot in another container |
| `MCP_API_KEY` | *(none)* | Single API key for the external port (identity `owner`) |
| `MCP_API_KEYS_FILE` | *(none)* | JSON file of named keys ([format](./docs/remote-access.md#api-keys)). With no key or Access settings, the external port returns 503 |
| `MCP_CF_ACCESS_TEAM_DOMAIN` | *(none)* | Cloudflare Access team domain, e.g. `https://<team>.cloudflareaccess.com` |
| `MCP_CF_ACCESS_AUD` | *(none)* | Application Audience (AUD) tag of the Access application |
| `MCP_RATE_LIMIT_PER_MINUTE` | `60` | Requests per minute per external caller. Excess requests receive 429 and `Retry-After` |
| `MCP_MAX_CONCURRENT_TOOLS` | `20` | Maximum active tool calls per server process across all sessions |
| `MCP_MAX_CONCURRENT_TOOLS_PER_USER` | `5` | Maximum active tool calls per authenticated identity |
| `MCP_MAX_REQUEST_BODY_BYTES` | `262144` | HTTP request body limit in bytes (256 KiB), including legacy SSE messages |
| `MCP_LOG_CALLER_NAMES` | `false` | Set to `true` to include Cloudflare Access email addresses or subjects in audit logs. API key names are always logged |
| `MCP_TOOL_TIMEOUT_SECONDS` | `30` | Overall timeout per tool call, in seconds (1–3600). Applies to all transports. |
| `McpCache__*` | see [docs](./docs/tools.md#tool-cache) | Cache size and per-data lifetimes |
| `NETSTONE_SSE_URL` | `http://localhost:5000/sse` | SSE endpoint used by the sample clients |
| `OPENAI_API_KEY` / `OPENAI_MODEL` | — / `gpt-6.2-sol` | For the sample clients |
| `DISCORD_BOT_KEY` | *(none)* | For the Discord bot |

## Samples

- **Discord bot** (`sample/NetStoneDiscordBot`): OpenAI + MCP tools, per-channel memory (extendable to 1 hour), clickable buttons for ambiguous questions, and `!skill <name>` personas (雅·修特拉, 愛梅特賽爾克, 古拉哈·提亞, 塔塔露, 阿莉塞, 艾斯蒂尼安, 猴子; `!skill off` to reset). Personas live in `Skills/`.
- **WPF client** (`sample/NetStoneClient`): desktop chat using the OpenAI Responses API.

<p align="center">
  <img src="./docs/sample6.png" alt="Discord bot option buttons" width="720"/>
  <img src="./docs/sample5.png" alt="Claude Desktop" width="720"/>
</p>

## Development

```bash
dotnet build src/NetStoneMCP.sln
dotnet test src/NetStoneMCP.sln
```

## Disclaimer

NetStone.MCP is an unofficial fan project and is not affiliated with or endorsed by Square Enix.
FINAL FANTASY is a registered trademark of Square Enix Holdings Co., Ltd. FINAL FANTASY XIV © SQUARE ENIX.
