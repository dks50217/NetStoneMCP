using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetStone.StaticData;
using NetStoneMCP.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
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
        private const string ItemCacheKeyPrefix = "Xivapi_Item_";
        private const string RecipeCacheKeyPrefix = "Xivapi_Recipe_";

        public XIVAPIService(HttpClient httpClient, ILogger<XIVAPIService> logger, IMemoryCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache;
        }

        public async Task<IEnumerable<XivapiResult>?> GetItemIdByNameAsync(string itemName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = $"{ItemCacheKeyPrefix}{itemName.Trim().ToLowerInvariant()}";
            if (_cache != null && _cache.TryGetValue(cacheKey, out IEnumerable<XivapiResult>? cached) && cached != null)
            {
                return cached;
            }

            try
            {
                var query = $"\"{itemName}\"";
                var url = $"{_endPoint}/search?query=Name~{Uri.EscapeDataString(query)}&sheets=Item&fields=Name";

                var response = await GetJsonAsync<XivapiSearchResultDto>(url, cancellationToken);
                var results = response?.Results;

                if (results != null)
                {
                    var list = results.ToList();
                    _cache?.Set(cacheKey, (IEnumerable<XivapiResult>)list, StaticDataTtl);
                    return list;
                }

                throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error searching item by name: {ItemName}", itemName);
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        public async Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemIdAsync(int itemId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = $"{RecipeCacheKeyPrefix}{itemId}";
            if (_cache != null && _cache.TryGetValue(cacheKey, out IEnumerable<XivapiRecipeResultDto>? cached) && cached != null)
            {
                return cached;
            }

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

                _cache?.Set(cacheKey, (IEnumerable<XivapiRecipeResultDto>)list, StaticDataTtl);
                return list;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error searching recipes for item id: {ItemId}", itemId);
                throw new UpstreamException("XIVAPI", ex);
            }
        }

        public async Task<ItemResolution> ResolveItemsAsync(IEnumerable<string> items, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            static ItemInformationDto ToDto(XivapiResult r) => new() { ItemId = r.RowId, Name = r.Fields.Name };

            var result = new ItemResolution();
            var names = new List<string>();
            foreach (var raw in items.Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (int.TryParse(raw, out var id)) result.Resolved[raw] = new ItemInformationDto { ItemId = id, Name = null };
                else names.Add(raw);
            }
            if (names.Count == 0) return result;

            // XIVAPI 多個條件之間是 OR，一次請求比對全部名稱；= 有分大小寫。名稱裡的引號拿掉，避免改到查詢語法
            List<XivapiResult> exact;
            try
            {
                var query = string.Join(' ', names.Select(n => $"Name=\"{n.Replace("\"", "")}\""));
                var url = $"{_endPoint}/search?sheets=Item&fields=Name&limit=100&query={Uri.EscapeDataString(query)}";
                exact = (await GetJsonAsync<XivapiSearchResultDto>(url, cancellationToken))?.Results ?? throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error resolving item names: {Names}", string.Join(", ", names));
                throw new UpstreamException("XIVAPI", ex);
            }

            const int maxFuzzySearches = 5;
            var fuzzySearches = 0;
            foreach (var name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hit = exact.FirstOrDefault(r => string.Equals(r.Fields.Name, name, StringComparison.OrdinalIgnoreCase));
                if (hit is null)
                {
                    // 大小寫不同或名稱不完整：改用模糊搜尋（有快取），完全同名就採用，否則回傳候選讓 LLM 重試
                    if (++fuzzySearches > maxFuzzySearches)
                        throw new ModelContextProtocol.McpException($"More than {maxFuzzySearches} names need fuzzy matching. Retry with item IDs or fewer names.");
                    var fuzzy = (await GetItemIdByNameAsync(name.Replace("\"", ""), cancellationToken))?.ToList() ?? new();
                    hit = fuzzy.FirstOrDefault(r => string.Equals(r.Fields.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (hit is null)
                    {
                        result.Unresolved[name] = fuzzy.Take(5).Select(ToDto).ToList();
                        continue;
                    }
                }
                result.Resolved[name] = ToDto(hit);
            }
            return result;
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
