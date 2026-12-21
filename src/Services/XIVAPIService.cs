using Microsoft.Extensions.Logging;
using NetStoneMCP.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Services
{
    public interface IXIVAPIService
    {
        public Task<IEnumerable<XivapiResult>?> GetItemIdByNameAsync(string itemName, CancellationToken cancellationToken = default);
        public Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemIdAsync(int itemId, CancellationToken cancellationToken = default);
        /// <summary>把物品名稱（英文）或數字 ID 解析成物品 ID；所有名稱共用 1 次精確比對請求</summary>
        public Task<ItemResolution> ResolveItemsAsync(IEnumerable<string> items, CancellationToken cancellationToken = default);
        /// <summary>物品 ID → 繁中名稱</summary>
        public Task<Dictionary<int, string>> GetChineseNamesAsync(CancellationToken cancellationToken = default);
    }

    public class XIVAPIService : IXIVAPIService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<XIVAPIService> _logger;
        private readonly ToolCache _cache;

        private readonly string _endPoint = "https://v2.xivapi.com/api";
        // XIVAPI 是志工維運、沒有公開 rate limit；整個程序同時最多 4 個請求，避免配方樹並行展開時爆量
        // ponytail: 單一程序內的限制，多實例部署時要改成共用的限流
        private static readonly SemaphoreSlim Throttle = new(4);
        private const string ItemCacheKeyPrefix = "Xivapi_Item_";
        private const string RecipeCacheKeyPrefix = "Xivapi_Recipe_";
        // 繁中服物品名稱（物品 ID → 繁中名稱），取自 FFXIV Teamcraft（MIT）；XIVAPI 只有國際服的語言
        public const string TwItemsUrl = "https://raw.githubusercontent.com/ffxiv-teamcraft/ffxiv-teamcraft/staging/libs/data/src/lib/json/tw/tw-items.json";
        private const int MaxChineseCandidates = 100;

        public XIVAPIService(HttpClient httpClient, ILogger<XIVAPIService> logger, ToolCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache ?? ToolCache.Disabled;
        }

        public async Task<IEnumerable<XivapiResult>?> GetItemIdByNameAsync(string itemName, CancellationToken cancellationToken = default)
        {
            itemName = itemName.Trim();
            if (IsChinese(itemName)) return await SearchChineseAsync(itemName, cancellationToken);
            return await _cache.GetAsync(ItemCacheKeyPrefix + itemName.ToLowerInvariant(), _cache.Settings.XivapiSeconds,
                ct => SearchItemsAsync(itemName, ct), cancellationToken);
        }

        private async Task<List<XivapiResult>> SearchItemsAsync(string itemName, CancellationToken cancellationToken)
        {
            try
            {
                var query = $"\"{itemName}\"";
                var url = $"{_endPoint}/search?query=Name~{Uri.EscapeDataString(query)}&sheets=Item&fields=Name";

                var response = await GetJsonAsync<XivapiSearchResultDto>(url, cancellationToken);
                return response?.Results ?? throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError("Error searching item by name ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        public async Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemIdAsync(int itemId, CancellationToken cancellationToken = default)
            => await _cache.GetAsync(RecipeCacheKeyPrefix + itemId, _cache.Settings.XivapiSeconds,
                ct => LoadRecipesAsync(itemId, ct), cancellationToken);

        private async Task<List<XivapiRecipeResultDto>> LoadRecipesAsync(int itemId, CancellationToken cancellationToken)
        {
            try
            {
                var sheets = "Recipe";
                var fields = "ItemResult,AmountResult,RecipeLevelTable,AmountIngredient,Ingredient";
                var url = $"{_endPoint}/search?query=ItemResult={itemId}&sheets={sheets}&fields={fields}";

                var response = await GetJsonAsync<XivapiRecipeSearchResponseDto>(url, cancellationToken);

                if (response?.Results is null)
                {
                    throw new InvalidDataException();
                }

                var list = new List<XivapiRecipeResultDto>();

                foreach (var entry in response.Results)
                {
                    var f = entry.Fields;
                    var recipeDto = new XivapiRecipeResultDto
                    {
                        ItemResultTargetID = f.ItemResult?.Value ?? itemId,
                        Name = f.ItemResult?.Fields?.Name ?? string.Empty,
                        ClassJobLevel = f.RecipeLevelTable?.Fields?.ClassJobLevel ?? 0,
                        AmountResult = Math.Max(1, f.AmountResult),
                        Ingredients = new List<RecipeIngredient>()
                    };

                    for (int i = 0; i < f.Ingredient.Count; i++)
                    {
                        var ing = f.Ingredient[i];
                        var amount = i < f.AmountIngredient.Count ? f.AmountIngredient[i] : 0;

                        if (ing.Value > 0 && amount > 0)
                        {
                            recipeDto.Ingredients.Add(new RecipeIngredient
                            {
                                ID = ing.Value,
                                Name = ing.Fields?.Name,
                                Amount = amount
                            });
                        }
                    }

                    list.Add(recipeDto);
                }

                return list;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError("Error searching recipes ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        private static string ExactKey(string name) => $"Xivapi_Exact_{name.ToLowerInvariant()}";

        public async Task<ItemResolution> ResolveItemsAsync(IEnumerable<string> items, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            static ItemInformationDto ToDto(XivapiResult r) => new() { ItemId = r.RowId, Name = r.Fields.Name };

            var result = new ItemResolution();
            var names = new List<string>();
            foreach (var raw in items.Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (int.TryParse(raw, out var id)) result.Resolved[raw] = new ItemInformationDto { ItemId = id, Name = null };
                else if (IsChinese(raw))
                {
                    // 繁中名稱：本地對照表完全同名就採用，否則回傳包含這段文字的候選
                    var hits = (await SearchChineseAsync(raw, cancellationToken)).ToList();
                    var same = hits.Where(h => h.Fields.Name == raw).ToList();
                    if (same.Count == 1) result.Resolved[raw] = ToDto(same[0]);
                    else result.Unresolved[raw] = (same.Count > 1 ? same : hits).Take(5).Select(ToDto).ToList();
                }
                else names.Add(raw);
            }
            if (names.Count == 0) return result;

            // XIVAPI 多個條件之間是 OR，一次請求比對全部名稱；= 有分大小寫。名稱裡的引號拿掉，避免改到查詢語法
            var exact = await _cache.GetBatchAsync<string, List<XivapiResult>>(names, ExactKey,
                missing => ("ExactBatch", System.Text.Json.JsonSerializer.Serialize(missing.Order(StringComparer.Ordinal))),
                _cache.Settings.XivapiSeconds, FindExactAsync, cancellationToken,
                cacheable: hits => hits.Count == 1, comparer: StringComparer.OrdinalIgnoreCase);

            const int maxFuzzySearches = 5;
            var fuzzySearches = 0;
            foreach (var name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!exact.TryGetValue(name, out var hits))
                {
                    // 大小寫不同或名稱不完整：改用模糊搜尋（有快取），完全同名就採用，否則回傳候選讓 LLM 重試
                    if (++fuzzySearches > maxFuzzySearches)
                        throw new ModelContextProtocol.McpException($"More than {maxFuzzySearches} names need fuzzy matching. Retry with item IDs or fewer names.");
                    var fuzzy = (await GetItemIdByNameAsync(name.Replace("\"", ""), cancellationToken))?.ToList() ?? new();
                    hits = fuzzy.Where(r => string.Equals(r.Fields.Name, name, StringComparison.OrdinalIgnoreCase))
                        .DistinctBy(r => r.RowId).ToList();
                    if (hits.Count == 0)
                    {
                        result.Unresolved[name] = fuzzy.Take(5).Select(ToDto).ToList();
                        continue;
                    }
                    if (hits.Count == 1) _cache.Store(ExactKey(name), hits, _cache.Settings.XivapiSeconds);
                }
                if (hits.Count == 1) result.Resolved[name] = ToDto(hits[0]);
                else result.Unresolved[name] = hits.Take(5).Select(ToDto).ToList();
            }
            return result;
        }

        public Task<Dictionary<int, string>> GetChineseNamesAsync(CancellationToken cancellationToken = default) =>
            _cache.GetAsync("TwItemNames", _cache.Settings.XivapiSeconds, LoadTwNamesAsync, cancellationToken);

        public static bool IsChinese(string s) => s.Any(c => c is >= '\u3400' and <= '\u9FFF');

        // 完全同名排最前，其次開頭相同，再依名稱長度（越短越接近）
        private async Task<List<XivapiResult>> SearchChineseAsync(string name, CancellationToken ct)
        {
            var names = await GetChineseNamesAsync(ct);
            return names.Where(n => n.Value.Contains(name, StringComparison.Ordinal))
                .OrderBy(n => n.Value == name ? 0 : n.Value.StartsWith(name, StringComparison.Ordinal) ? 1 : 2)
                .ThenBy(n => n.Value.Length).ThenBy(n => n.Key)
                .Take(MaxChineseCandidates)
                .Select(n => new XivapiResult { RowId = n.Key, Sheet = "Item", Fields = new XivapiItemFields { Name = n.Value } })
                .ToList();
        }

        private async Task<Dictionary<int, string>> LoadTwNamesAsync(CancellationToken ct)
        {
            try
            {
                var raw = await _httpClient.GetFromJsonAsync<Dictionary<string, Dictionary<string, string>>>(TwItemsUrl, ct)
                    ?? throw new InvalidDataException();
                return raw.Where(e => int.TryParse(e.Key, out _) && e.Value.TryGetValue("tw", out var n) && !string.IsNullOrWhiteSpace(n))
                    .ToDictionary(e => int.Parse(e.Key), e => e.Value["tw"].Trim());
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                _logger.LogError("Error loading Traditional Chinese item names ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Teamcraft", ex);
            }
        }

        private async Task<Dictionary<string, List<XivapiResult>>> FindExactAsync(List<string> names, CancellationToken ct)
        {
            try
            {
                var matches = new Dictionary<string, List<XivapiResult>>(StringComparer.OrdinalIgnoreCase);
                var missing = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var query = string.Join(' ', missing.Select(n => $"Name=\"{n.Replace("\"", "")}\""));
                var url = $"{_endPoint}/search?sheets=Item&fields=Name&limit=100&query={Uri.EscapeDataString(query)}";
                var rows = (await GetJsonAsync<XivapiSearchResultDto>(url, ct))?.Results ?? throw new InvalidDataException();
                foreach (var group in rows.Where(row => missing.Contains(row.Fields.Name))
                    .GroupBy(row => row.Fields.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var hits = group.DistinctBy(row => row.RowId).ToList();
                    matches[group.Key] = hits;
                }
                return matches;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                _logger.LogError("Error resolving {Count} item names ({ErrorType}).", names.Count, UpstreamException.Describe(ex));
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        private async Task<T?> GetJsonAsync<T>(string url, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Throttle.WaitAsync(cancellationToken);
            try { return await _httpClient.GetFromJsonAsync<T>(url, cancellationToken); }
            finally { Throttle.Release(); }
        }
    }
}
