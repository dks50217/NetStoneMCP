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
    public interface IUniversalisService
    {
        public Task<UniversalisMarketDto?> GetMarketAsync(string worldDcOrRegion, int itemId, CancellationToken cancellationToken = default);
        /// <summary>批次查價（不含掛單明細），一次最多 100 個物品一個請求；查不到的物品不會出現在結果裡</summary>
        public Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default);
        /// <summary>從資料中心其他伺服器買進、在自己伺服器賣出的價差，依預估每日利潤排序；homeWorld 不存在時回傳 null</summary>
        public Task<List<MarketArbitrageDto>?> GetArbitrageAsync(string homeWorld, IEnumerable<int> itemIds, int top = 10, CancellationToken cancellationToken = default);
    }

    public class UniversalisService : IUniversalisService
    {
        private const string EndPoint = "https://universalis.app/api/v2";
        public const int MaxItemsPerRequest = 100;
        // ponytail: 雇員出售稅率固定 5%（各城市稅率可能不同）
        internal const double SaleTax = 0.05;

        private readonly HttpClient _httpClient;
        private readonly ILogger<UniversalisService> _logger;
        private readonly IMemoryCache? _cache;

        public UniversalisService(HttpClient httpClient, ILogger<UniversalisService> logger, IMemoryCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache;
        }

        public async Task<UniversalisMarketDto?> GetMarketAsync(string worldDcOrRegion, int itemId, CancellationToken cancellationToken = default)
        {
            var scope = worldDcOrRegion.Trim();
            var cacheKey = $"Universalis_{scope.ToLowerInvariant()}_{itemId}";
            if (_cache != null && _cache.TryGetValue(cacheKey, out UniversalisMarketDto? cached) && cached != null)
                return cached;

            try
            {
                var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{itemId}?listings=5&entries=5";
                var result = await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, cancellationToken);
                // ponytail: 價格變動快，只快取 5 分鐘擋重複查詢
                if (result != null) _cache?.Set(cacheKey, result, TimeSpan.FromMinutes(5));
                return result;
            }
            catch (Exception ex)
            {
                // 404 = 世界名稱錯誤或物品不能上市場
                _logger.LogError(ex, "Error fetching Universalis market for {Scope}/{ItemId}", scope, itemId);
                return null;
            }
        }

        public async Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default)
        {
            var scope = worldDcOrRegion.Trim();
            var result = new Dictionary<int, UniversalisMarketDto>();
            var missing = new List<int>();
            foreach (var id in itemIds.Distinct())
            {
                // 另一組快取 key：批次結果沒有掛單明細，不能拿去回 get_market_price
                if (_cache != null && _cache.TryGetValue(BatchKey(scope, id), out UniversalisMarketDto? cached) && cached != null) result[id] = cached;
                else missing.Add(id);
            }

            foreach (var chunk in missing.Chunk(MaxItemsPerRequest))
            {
                try
                {
                    var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{string.Join(',', chunk)}?listings=0&entries=5";
                    // 只查一個物品時 Universalis 回傳單一物品格式，不是 items 字典
                    var items = chunk.Length == 1
                        ? new[] { await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, cancellationToken) }
                        : (await _httpClient.GetFromJsonAsync<UniversalisMultiMarketDto>(url, cancellationToken))?.Items.Values.ToArray() ?? [];
                    foreach (var m in items.OfType<UniversalisMarketDto>())
                    {
                        result[m.ItemId] = m;
                        _cache?.Set(BatchKey(scope, m.ItemId), m, TimeSpan.FromMinutes(5));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error fetching Universalis batch market for {Scope} ({Count} items)", scope, chunk.Length);
                }
            }
            return result;
        }

        public async Task<List<MarketArbitrageDto>?> GetArbitrageAsync(string homeWorld, IEnumerable<int> itemIds, int top = 10, CancellationToken cancellationToken = default)
        {
            var worlds = await GetWorldsAsync(cancellationToken);
            var home = worlds.FirstOrDefault(w => string.Equals(w.Value, homeWorld.Trim(), StringComparison.OrdinalIgnoreCase));
            if (home.Value is null) return null;

            var ids = itemIds.Distinct().Take(MaxItemsPerRequest).ToList();
            if (ids.Count == 0) return new();
            try
            {
                var url = $"{EndPoint}/aggregated/{Uri.EscapeDataString(home.Value)}/{string.Join(',', ids)}";
                var response = await _httpClient.GetFromJsonAsync<UniversalisAggregatedDto>(url, cancellationToken);
                return ComputeArbitrage(response?.Results ?? new(), home.Key, worlds, top);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Universalis aggregated prices for {World}", homeWorld);
                return null;
            }
        }

        /// <summary>買價 = 資料中心最低掛單（不在自己伺服器）；賣價 = 自己伺服器成交均價，沒有則用最近成交價；扣 5% 稅</summary>
        internal static List<MarketArbitrageDto> ComputeArbitrage(IEnumerable<UniversalisAggregatedItem> items, int homeWorldId, IReadOnlyDictionary<int, string> worlds, int top)
        {
            var rows = new List<MarketArbitrageDto>();
            foreach (var item in items)
            {
                foreach (var (hq, q) in new[] { (false, item.Nq), (true, item.Hq) })
                {
                    var buy = q?.MinListing?.Dc;
                    var sell = q?.AverageSalePrice?.World?.Price ?? q?.RecentPurchase?.World?.Price;
                    if (buy is null || sell is null || buy.WorldId is null || buy.WorldId == homeWorldId) continue;

                    var profit = sell.Value * (1 - SaleTax) - buy.Price;
                    if (profit <= 0) continue;
                    rows.Add(new MarketArbitrageDto
                    {
                        ItemId = item.ItemId,
                        Hq = hq,
                        BuyWorld = worlds.GetValueOrDefault(buy.WorldId.Value, buy.WorldId.Value.ToString()),
                        BuyPrice = buy.Price,
                        HomeSellPrice = Math.Round(sell.Value, 0),
                        ProfitPerUnit = Math.Round(profit, 0),
                        HomeSalesPerDay = Math.Round(q!.DailySaleVelocity?.World?.Quantity ?? 0, 1),
                    });
                    rows[^1].ExpectedDailyProfit = Math.Round(rows[^1].ProfitPerUnit * rows[^1].HomeSalesPerDay, 0);
                }
            }
            // 價差大但賣不掉沒有意義，先依「每個利潤 × 每日成交量」排
            return rows.OrderByDescending(r => r.ExpectedDailyProfit).ThenByDescending(r => r.ProfitPerUnit).Take(top).ToList();
        }

        private async Task<IReadOnlyDictionary<int, string>> GetWorldsAsync(CancellationToken cancellationToken)
        {
            const string cacheKey = "Universalis_Worlds";
            if (_cache != null && _cache.TryGetValue(cacheKey, out IReadOnlyDictionary<int, string>? cached) && cached != null)
                return cached;
            try
            {
                var worlds = await _httpClient.GetFromJsonAsync<List<UniversalisWorld>>($"{EndPoint}/worlds", cancellationToken) ?? new();
                var map = worlds.ToDictionary(w => w.Id, w => w.Name);
                _cache?.Set(cacheKey, (IReadOnlyDictionary<int, string>)map, TimeSpan.FromDays(1));
                return map;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Universalis world list");
                return new Dictionary<int, string>();
            }
        }

        private static string BatchKey(string scope, int id) => $"UniversalisBatch_{scope.ToLowerInvariant()}_{id}";
    }
}
