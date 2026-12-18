# NetStone.MCP

[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/dks50217/NetStoneMCP)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)

A .NET 10 [MCP](https://modelcontextprotocol.io/) server for Final Fantasy XIV. Works with Claude (Desktop, custom connectors, Duet), Cursor, ChatGPT and Discord bots over **Stdio**, **Streamable HTTP** or **legacy SSE**.

Data from [NetStone](https://github.com/xivapi/NetStone) (Lodestone), [PaissaDB](https://github.com/zhudotexe/FFXIV_PaissaHouse), [FFXIV Collect](https://ffxivcollect.com/), [XIVAPI v2](https://xivapi.com/), [Lodestone News](https://lodestonenews.com/), [Thaliak](https://thaliak.xiv.dev/) and the Square Enix Store.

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
cp .env.example .env   # fill in OPENAI_API_KEY, DISCORD_BOT_KEY, MCP_API_KEY
docker compose up -d --build
```

**Remote access** — Configure an HTTP listener and set `MCP_EXTERNAL_PORT` to its port number to require an API key or a Cloudflare Access (OAuth) login and apply per-user rate limits. See [docs/remote-access.md](./docs/remote-access.md).

## Tools

| Area | Tools |
|---|---|
| Character & social (Lodestone) | `get_player_info`, `get_player_class_job`, `get_character_mount_count`, `get_fc_information`, `get_fc_members`, `get_linkshell_information`, `get_crossworld_linkshell_information` |
| Collectibles (FFXIV Collect) | `search_ffxiv_collectable` (mounts, minions, emotes, hairstyles, orchestrions, BLU spells, bardings, fashions), `get_ffxiv_achievement` |
| Items & crafting (XIVAPI) | `get_item_by_name`, `get_item_recipes` |
| Market (Universalis) | `get_market_price`, `get_craft_profit` (recipe tree + market prices → craft cost and profit), `get_market_arbitrage` (buy on another world in the data center, resell on your home world) |
| Housing & servers | `get_house_information`, `get_data_center`, `get_world`, `get_ffxiv_cht_lock_server` |
| News, versions & store | `ffxiv_get_current_maintenance`, `ffxiv_get_topics`, `ffxiv_get_post`, `get_ffxiv_latest_versions`, `get_ffxiv_latest_chn_text_patch`, `get_store_categories`, `get_store_new_product`, `get_store_on_sale_product`, `get_store_product` |

### Calling tools

All tools advertise read-only access to external data. The server sends shared guidance through `initialize` and `server/discover`. Use `tools/list` for parameter names, allowed values and defaults.

- `get_player_info`, `get_player_class_job` and `get_character_mount_count` accept `{"characterId":"12345678"}` or `{"name":"Tataru Taru","world":"Tonberry"}`. Omit `world` to search across worlds. A supplied ID takes precedence and must be a positive decimal string without leading zeros. An invalid ID returns a tool error.
- To skip another name search, pass `results[].id` from `get_fc_members`, `members[].id` from a linkshell or `characterId` from `get_player_info` as `characterId` in the next call.
- For ingredients and yields, call `get_item_recipes` directly with `{"name":"Potion"}` or `{"id":4551}`. A supplied ID takes precedence and must be a positive integer. For prices or crafting profit, call `get_market_price` or `get_craft_profit` directly with an exact English name or a numeric ID **as a string**. Use `get_item_by_name` for partial names. If several IDs match, confirm the intended item before retrying with an ID.
- For housing, call `get_house_information` with a world name. It accepts a unique prefix of at least three characters and an optional `dataCenter` to narrow the match. An ambiguous prefix returns up to five suggestions.
- `search_ffxiv_collectable` accepts Chinese category aliases including 坐騎, 寵物, 情感動作, 髮型, 樂譜, 青魔法, 陸行鳥裝甲 and 時尚配件, plus their simplified forms. The item name search still uses FFXIV Collect's supported languages.
- `get_market_arbitrage` accepts 1–100 items and a home world. Its `top` parameter accepts 1–200 rows (default 10) because each item can produce an NQ and an HQ row.
- Store product tools accept a `limit` of 1–50 (default 10). Out-of-range values now return a tool error instead of being clamped.

### Structured output

All 27 tools advertise an `outputSchema` in `tools/list`. Check `isError` first, then read `structuredContent` from the tool result using the schema for the negotiated protocol version. A lookup with no match can return empty content. Optional fields with no value are omitted.

| Tool return type | `structuredContent` in 2025-06-18 and 2025-11-25 | `structuredContent` in 2026-07-28 | Legacy `content[0].text` |
|---|---|---|---|
| Object, e.g. mount count | `{"count":12}` | `{"count":12}` | JSON object |
| Array, e.g. an empty item search | `{"result":[]}` | `[]` | JSON array |
| String, e.g. character creation status | `{"result":"status"}` | `"status"` | Plain text |

The array tools are `get_data_center`, `get_world`, `ffxiv_get_topics`, `get_ffxiv_latest_versions`, `get_house_information`, `get_item_by_name`, `get_item_recipes` and `get_store_categories`. Only `get_ffxiv_cht_lock_server` returns plain text. Product queries return an object with `products` and `hasMore`. Paginated search tools keep their `results` field across versions.

**Migration for Lodestone clients**

- `get_player_info` keeps `characterId`, `character`, `race` and optional `clan`. The profile omits gear, attributes and decorative icons. Free Company and PvP team references contain an ID and name. Player-written `character.bio` is untrusted and requires `includeBio: true`.
- `get_player_class_job` returns a map such as `{"paladin":100,"darkKnight":80}` with unlocked jobs only. `get_character_mount_count` returns `{"count":12}`.
- `get_fc_information` uses `activeText` for activity and a string for `estateBuild`. It omits the redundant `active` value and crest layers.
- Both linkshell tools return `id`, `name`, `members`, `hasResults`, `currentPage` and `numPages`. Cross-world linkshells also include `dataCenter`. Member entries keep character IDs, names, servers and ranks and omit avatar and icon URLs.

### Pagination and filters

`get_fc_members`, `search_ffxiv_collectable` and `get_ffxiv_achievement` accept a zero-based `offset` (default 0) and a `limit` of 1–50 (default 20). Invalid ranges return a tool error. Filters apply before pagination. The response includes the filtered `total`, the current `results` and `hasMore`. When `hasMore` is true, pass `nextOffset` as `offset` with the same filters. The last page omits `nextOffset`. An offset past the end returns an empty page with the same total.

**Migration for FC clients** — `get_fc_members` now wraps the member array in `results`. Update callers that read the top-level array and follow `nextOffset` to retrieve the full roster. The server caches complete rosters for two minutes by default.

| Tool | Filters | Example arguments |
|---|---|---|
| `get_fc_members` | `memberName` matches part of a character name. `freeCompanyRank` (FC) and `rank` (Grand Company) match exactly. All three ignore case. | `{"name":"Test FC","world":"Tonberry","memberName":"Taru","limit":5}` |
| `search_ffxiv_collectable` | Required `category` accepts canonical values and existing aliases. Filter by `name` and exact `patch`. | `{"category":"mounts","patch":"4.45","countOnly":false}` |
| `get_ffxiv_achievement` | Filter by `name`, exact `patch` and exact case-insensitive `category` name. | `{"category":"Battle","countOnly":false,"offset":20}` |

For collectables and achievements, an omitted or blank `name` defaults to count only. Set `countOnly` to `false` to browse without a name or `true` to count a named search. A count-only response includes `total`, an empty `results` array and `hasMore: false`.

## Tool errors and partial results

An empty search result means the query succeeded with no matches. API failures and timeouts return `isError: true`. If the upstream service sends a `Retry-After` header with HTTP 429, the error includes the suggested delay.

- `get_craft_profit` reports `isPartial`, `warnings`, `failedRecipeLookups` and `unpricedItems`. A missing ingredient price rules out that crafting path. When no complete cost is available, the response omits unit cost, profit and margin. A missing sale price also leaves profit and margin unknown.
- `get_market_arbitrage` keeps the `structuredContent.result` array and adds `isPartial`, `warnings` and `missingItemIds`. An empty partial result only covers the items that could be compared. If no requested item has comparable data, the tool returns an error.

Each call can make up to 40 requests through the server's registered HTTP clients, including parallel recipe lookups. Item resolution uses one batch lookup for names and at most five fuzzy searches. Use exact English names or numeric IDs for large batches. NetStone initializes on the first Lodestone query and retries on the next query after an initialization failure. NetStone and Octokit manage their own HTTP calls. Cancelling stops the wait for those libraries, though an in-flight request can continue.

## Tool cache

Each server process shares an in-memory cache across MCP sessions. Restarting the process clears it. Concurrent misses for the same key or identical batch share a request. Each caller keeps its own deadline. When the last caller leaves, the server cancels the lookup. Errors, null results and incomplete FC rosters are never cached.

Character tools share name lookups by name and home world. They cache compact results by character ID. Explicit `includeBio=true` profile requests bypass the profile cache. XIVAPI caches only unique name-to-ID matches. Market and item batches request only missing entries. Market keys separate locations and listing counts.

Set `McpCache__MaxEntries` to change the default limit of 4096 entries. A list counts as one entry, so memory use depends on response sizes. Set it to `0` to disable caching and request sharing. Each lifetime below is in seconds from insertion. A zero lifetime allows concurrent requests to share a lookup without retaining the result. Override settings with environment variables such as `McpCache__MarketSeconds=120` or in the `McpCache` section of `appsettings.json`. Restart the server to apply changes.

| Setting | Default (seconds) | Data |
|---|---:|---|
| `CharacterIdSeconds` | 1800 | Character name and world to ID |
| `ProfileSeconds`, `JobsSeconds` | 300 | Basic profile, job levels |
| `MountsSeconds` | 600 | Mount count |
| `RosterSeconds`, `HousingSeconds` | 120 | FC rosters, housing |
| `MarketSeconds` | 60 | Universalis prices, listings and aggregate sales |
| `WorldsSeconds` | 43200 | World and data center lists |
| `XivapiSeconds` | 86400 | Items, name resolution and recipes |
| `CollectSeconds` | 1800 | Collectables and achievements |
| `StoreCategoriesSeconds` | 21600 | Store categories |
| `StoreProductsSeconds` | 300 | Products by filter, category and limit |
| `MaintenanceSeconds` | 300 | Maintenance |
| `TopicsSeconds`, `VersionsSeconds` | 600 | News topics, game versions |
| `PostSeconds` | 1800 | Individual news posts |
| `ReleaseSeconds` | 900 | GitHub patch release |

## MCP activity logs

Filter information-level logs by `NetStoneMCP.McpActivity`. For example, a recipe request with both the ID and recipe cached can produce this entry.

```text
MCP tools/call client=muse tool=get_item_recipes outcome=ok elapsedMs=2 httpRequests=0 cacheHits=2 cacheMisses=0
```

- Tool calls report `ok`, `error`, `timeout` or `cancelled`. The HTTP count covers the registered HTTP clients subject to the per-call budget. NetStone and Octokit are excluded.
- `cacheHits` and `cacheMisses` count lookups, including individual batch entries. Joining an ongoing lookup counts as a miss. Only the initiating call counts the shared HTTP request.
- The server also records incoming `server/discover`, `tools/list`, `resources/list`, `resources/templates/list`, `resources/read`, `prompts/list` and `prompts/get` requests. An entry indicates an attempt. Clients may skip discovery for capabilities the server does not advertise, so missing entries cannot establish lack of support.
- Labels such as `muse`, `claude-duet` and `claude` are derived from self-reported client names. A generic Claude name cannot identify Duet. These activity entries omit raw client names, arguments, URIs and results. Other SDK and application log categories have their own settings.

## Configuration

Transport selection uses command-line arguments first, then environment variables, then `appsettings.json` in the working directory. Within each source, `TransportType` takes precedence over `TRANSPORT_TYPE`. Values are case-insensitive. Stdio opens no HTTP listener and sends logs to stderr.

| Variable | Default | Description |
|---|---|---|
| `TransportType` / `TRANSPORT_TYPE` | `Stdio` | `Stdio`, `Http` (Streamable HTTP), or `SSE` (Streamable HTTP plus legacy SSE) |
| `MCP_EXTERNAL_PORT` | *(none)* | Public port for remote clients; requires an API key or Cloudflare Access login |
| `MCP_API_KEY` | *(none)* | Single API key for the external port (logged as `owner`) |
| `MCP_API_KEYS_FILE` | *(none)* | JSON file of named keys ([format](./docs/remote-access.md#api-keys)). With no key or Access settings, the external port returns 503 |
| `MCP_CF_ACCESS_TEAM_DOMAIN` | *(none)* | Cloudflare Access team domain, e.g. `https://<team>.cloudflareaccess.com` |
| `MCP_CF_ACCESS_AUD` | *(none)* | Application Audience (AUD) tag of the Access application |
| `MCP_RATE_LIMIT_PER_MINUTE` | `60` | Requests per minute per key or user on the external port; over the limit returns 429 |
| `MCP_TOOL_TIMEOUT_SECONDS` | `30` | Overall timeout per tool call, in seconds (1–3600). Applies to all transports. |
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
