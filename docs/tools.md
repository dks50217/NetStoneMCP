# Tool reference

Details for MCP client authors. For setup, see the [README](../README.md).

## Calling tools

All tools advertise read-only access to external data. The server sends shared guidance through `initialize` and `server/discover`. Use `tools/list` for parameter names, allowed values and defaults.

- `get_player_info`, `get_player_class_job` and `get_character_mount_count` accept `{"characterId":"12345678"}` or `{"name":"Tataru Taru","world":"Tonberry"}`. Omit `world` to search across worlds. A supplied ID takes precedence and must be a positive decimal string without leading zeros. An invalid ID returns a tool error.
- To skip another name search, pass `results[].id` from `get_fc_members`, `members[].id` from a linkshell or `characterId` from `get_player_info` as `characterId` in the next call.
- For ingredients and yields, call `get_item_recipes` directly with `{"name":"Potion"}` or `{"id":4551}`. A supplied ID takes precedence and must be a positive integer. For prices or crafting profit, call `get_market_price` or `get_craft_profit` directly with an exact English name or a numeric ID **as a string**. Use `get_item_by_name` for partial names. If several IDs match, confirm the intended item before retrying with an ID.
- For housing, call `get_house_information` with a world name. It accepts a unique prefix of at least three characters and an optional `dataCenter` to narrow the match. An ambiguous prefix returns up to five suggestions.
- `search_ffxiv_collectable` accepts Chinese category aliases including 坐騎, 寵物, 情感動作, 髮型, 樂譜, 青魔法, 陸行鳥裝甲 and 時尚配件, plus their simplified forms. The item name search still uses FFXIV Collect's supported languages.
- `get_market_arbitrage` accepts 1–100 items and a home world. Its `top` parameter accepts 1–200 rows (default 10) because each item can produce an NQ and an HQ row.
- Store product tools accept a `limit` of 1–50 (default 10). Out-of-range values now return a tool error instead of being clamped.

## Structured output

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

## Pagination and filters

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

Tool schemas publish `maxLength` in Unicode code points. Character IDs allow 20, patch numbers 32, character names and locations 64, FC and linkshell names, ranks and post IDs 128, and other search text 256. Market batches accept up to 100 items with 256 characters each. The server checks lengths before contacting an upstream service.

When all tool slots are occupied, the server returns `isError: true` with a suggested retry delay. See [resource limits](./remote-access.md#resource-limits) for configuration.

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
MCP tools/call client=muse tool=get_item_recipes outcome=ok elapsedMs=2 httpRequests=0 cacheHits=2 cacheMisses=0 caller=alice
```

- Tool calls report `ok`, `error`, `busy`, `timeout` or `cancelled`. The HTTP count covers the registered HTTP clients subject to the per-call budget. NetStone and Octokit are excluded.
- External [caller labels](./remote-access.md#caller-privacy) show the key name; Access emails are pseudonymous by default. Local calls show `caller=internal`. The server suppresses routine SDK request diagnostics and HTTP client URL logging. Service errors record the operation, error type and HTTP status code.
- `cacheHits` and `cacheMisses` count lookups, including individual batch entries. Joining an ongoing lookup counts as a miss. Only the initiating call counts the shared HTTP request.
- The server also records incoming `server/discover`, `tools/list`, `resources/list`, `resources/templates/list`, `resources/read`, `prompts/list` and `prompts/get` requests. An entry indicates an attempt. Clients may skip discovery for capabilities the server does not advertise, so missing entries cannot establish lack of support.
- Labels such as `muse`, `claude-duet` and `claude` are derived from self-reported client names. A generic Claude name cannot identify Duet. These activity entries omit raw client names, arguments, URIs and results. Other SDK and application log categories have their own settings.
