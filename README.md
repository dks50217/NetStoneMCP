# NetStone.MCP

[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/dks50217/NetStoneMCP)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)

A .NET 10 [MCP](https://modelcontextprotocol.io/) server for Final Fantasy XIV. Works with Claude (Desktop, custom connectors, Duet), Cursor, ChatGPT and Discord bots, over **Stdio** or **HTTP/SSE**.

Data from [NetStone](https://github.com/xivapi/NetStone) (Lodestone), [PaissaDB](https://github.com/zhudotexe/FFXIV_PaissaHouse), [FFXIV Collect](https://ffxivcollect.com/), [XIVAPI v2](https://xivapi.com/), [Lodestone News](https://lodestonenews.com/), [Thaliak](https://thaliak.xiv.dev/) and the Square Enix Store.

## Quickstart

**Claude Desktop (Stdio)** — `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "netstone-mcp": {
      "command": "dotnet",
      "args": ["run", "--project", "C:\\path\\to\\NetStoneMCP\\src\\NetStoneMCP.csproj", "--no-build"]
    }
  }
}
```

**HTTP / SSE**:

```bash
TransportType=SSE dotnet run --project src/NetStoneMCP.csproj   # http://localhost:5000/sse
```

**Docker (server + Discord bot)**:

```bash
cp .env.example .env   # fill in OPENAI_API_KEY, DISCORD_BOT_KEY, MCP_API_KEY
docker compose up -d --build
```

### Remote connectors (Claude custom connector / Claude Duet / Meta Muse)

> NetStone.MCP is a lightweight, self-hosted hobby project. The public endpoint runs on a home server and is provided as-is, with no uptime guarantee; access keys may be revoked at any time.

Set `MCP_EXTERNAL_PORT` plus `MCP_API_KEY` and/or `MCP_API_KEYS_FILE`: requests on that port must send `Authorization: Bearer <key>` (or `X-API-Key: <key>`) and are rate limited per key. Other ports stay unauthenticated, for internal use only. Expose only the external port, e.g. through a Cloudflare Tunnel, and use `https://<your-host>/sse` as the connector URL.

To give each person their own key, point `MCP_API_KEYS_FILE` at a JSON file. Changes apply without a restart; set `"enabled": false` to revoke a key:

```json
[
  { "name": "alice", "key": "<random key>", "enabled": true },
  { "name": "bob", "key": "<random key>", "enabled": false }
]
```

Generate a key with `openssl rand -hex 32`. Each request is logged with the key's name (never the key itself).

<p align="center">
  <img src="./docs/sample7.png" alt="Claude Duet checking FFXIV housing availability via the NetStone connector" height="640"/>
  <img src="./docs/sample8.png" alt="Meta Muse checking FFXIV housing availability via the NetStone connector" height="640"/>
</p>

## Tools

| Area | Tools |
|---|---|
| Character & social (Lodestone) | `get_player_info`, `get_player_class_job`, `get_character_mount_count`, `get_fc_information`, `get_fc_members`, `get_linkshell_information`, `get_crossworld_linkshell_information` |
| Collectibles (FFXIV Collect) | `get_ffxiv_mount`, `get_ffxiv_minion`, `get_ffxiv_emote`, `get_ffxiv_hairstyle`, `get_ffxiv_orchestrion`, `get_ffxiv_blue_mage_spell`, `get_ffxiv_barding`, `get_ffxiv_fashion`, `get_ffxiv_achievement`, `search_ffxiv_collectable` |
| Items & crafting (XIVAPI) | `get_item_by_name`, `get_item_recipes` |
| Housing & servers | `get_house_information`, `get_data_center`, `get_world`, `get_ffxiv_cht_lock_server` |
| News, versions & store | `ffxiv_get_current_maintenance`, `ffxiv_get_topics`, `ffxiv_get_post`, `get_ffxiv_latest_versions`, `get_ffxiv_latest_chn_text_patch`, `get_store_categories`, `get_store_new_product`, `get_store_on_sale_product`, `get_store_product` |

## Configuration

| Variable | Default | Description |
|---|---|---|
| `TransportType` / `TRANSPORT_TYPE` | `Stdio` | `Stdio` or `SSE` |
| `MCP_EXTERNAL_PORT` | *(none)* | Port that requires `MCP_API_KEY` (remote connectors) |
| `MCP_API_KEY` | *(none)* | Single API key for the external port (logged as `owner`) |
| `MCP_API_KEYS_FILE` | *(none)* | JSON file of named keys (see above). With neither key setting, the external port returns 503 |
| `MCP_RATE_LIMIT_PER_MINUTE` | `60` | Requests per minute allowed per key on the external port; over the limit returns 429 |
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
