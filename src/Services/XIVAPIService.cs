using Microsoft.Extensions.Caching.Memory;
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
    }

    public class XIVAPIService : IXIVAPIService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<XIVAPIService> _logger;
        private readonly IMemoryCache? _cache;

        private readonly string _endPoint = "https://v2.xivapi.com/api";
        // 物品名稱、配方只在遊戲改版時變動，快取一天
        private static readonly TimeSpan StaticDataTtl = TimeSpan.FromDays(1);
        // XIVAPI 是志工維運、沒有公開 rate limit；整個程序同時最多 4 個請求，避免配方樹並行展開時爆量
        // ponytail: 單一程序內的限制，多實例部署時要改成共用的限流
        private static readonly SemaphoreSlim Throttle = new(4);
        // Bounded locks shared by all typed clients. Waiters recheck the cache with their own cancellation token.
        private static readonly SemaphoreSlim[] CacheLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        private static SemaphoreSlim CacheLock(string key) => CacheLocks[(uint)key.GetHashCode() % CacheLocks.Length];
        private const string ItemCacheKeyPrefix = "Xivapi_Item_";
        private const string RecipeCacheKeyPrefix = "Xivapi_Recipe_";

        public XIVAPIService(HttpClient httpClient, ILogger<XIVAPIService> logger, IMemoryCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache;
        }

        private async Task<IEnumerable<T>?> CachedAsync<T>(string key, Func<Task<List<T>>> load, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_cache is null) return await load();
            if (_cache.TryGetValue(key, out List<T>? cached)) return cached;
            var gate = CacheLock(key);
            await gate.WaitAsync(ct);
            try
            {
                if (_cache.TryGetValue(key, out cached)) return cached;
                return _cache.Set(key, await load(), StaticDataTtl);
            }
            finally { gate.Release(); }
        }

        public Task<IEnumerable<XivapiResult>?> GetItemIdByNameAsync(string itemName, CancellationToken cancellationToken = default)
        {
            itemName = itemName.Trim();
            return CachedAsync($"{ItemCacheKeyPrefix}{itemName.ToLowerInvariant()}",
                () => SearchItemsAsync(itemName, cancellationToken), cancellationToken);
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
                _logger.LogError(ex, "Error searching item by name: {ItemName}", itemName);
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        public Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemIdAsync(int itemId, CancellationToken cancellationToken = default)
            => CachedAsync($"{RecipeCacheKeyPrefix}{itemId}", () => LoadRecipesAsync(itemId, cancellationToken), cancellationToken);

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
                _logger.LogError(ex, "Error searching recipes for item id: {ItemId}", itemId);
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
                else if (_cache != null && _cache.TryGetValue(ExactKey(raw), out XivapiResult? cached) && cached != null)
                    result.Resolved[raw] = ToDto(cached);
                else names.Add(raw);
            }
            if (names.Count == 0) return result;

            // XIVAPI 多個條件之間是 OR，一次請求比對全部名稱；= 有分大小寫。名稱裡的引號拿掉，避免改到查詢語法
            var exact = await FindExactAsync(names, cancellationToken);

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
                    if (hits.Count == 1) _cache?.Set(ExactKey(name), hits[0], StaticDataTtl);
                }
                if (hits.Count == 1) result.Resolved[name] = ToDto(hits[0]);
                else result.Unresolved[name] = hits.Take(5).Select(ToDto).ToList();
            }
            return result;
        }

        private async Task<Dictionary<string, List<XivapiResult>>> FindExactAsync(List<string> names, CancellationToken ct)
        {
            // A batch holds one lock only. Release it before starting any fuzzy searches.
            var gate = _cache is null ? null : CacheLock(ExactKey(names[0]));
            if (gate != null) await gate.WaitAsync(ct);
            try
            {
                var matches = new Dictionary<string, List<XivapiResult>>(StringComparer.OrdinalIgnoreCase);
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in names)
                {
                    if (_cache != null && _cache.TryGetValue(ExactKey(name), out XivapiResult? hit) && hit != null) matches[name] = [hit];
                    else missing.Add(name);
                }
                if (missing.Count == 0) return matches;
                var query = string.Join(' ', missing.Select(n => $"Name=\"{n.Replace("\"", "")}\""));
                var url = $"{_endPoint}/search?sheets=Item&fields=Name&limit=100&query={Uri.EscapeDataString(query)}";
                var rows = (await GetJsonAsync<XivapiSearchResultDto>(url, ct))?.Results ?? throw new InvalidDataException();
                foreach (var group in rows.Where(row => missing.Contains(row.Fields.Name))
                    .GroupBy(row => row.Fields.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var hits = group.DistinctBy(row => row.RowId).ToList();
                    if (hits.Count == 1) _cache?.Set(ExactKey(group.Key), hits[0], StaticDataTtl);
                    matches[group.Key] = hits;
                }
                return matches;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                _logger.LogError(ex, "Error resolving {Count} item names", names.Count);
                throw new UpstreamException("XIVAPI", ex);
            }
            finally { gate?.Release(); }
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
