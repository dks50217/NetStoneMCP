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
        /// <summary>批次查價，一次最多 100 個物品一個請求；listings = 每個物品附幾筆最便宜掛單（0 = 不附）；查不到的物品不會出現在結果裡</summary>
        public Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default, int listings = 0);
        /// <summary>從資料中心其他伺服器買進、在自己伺服器賣出的價差，依預估每日利潤排序；homeWorld 不存在時回傳 null</summary>
        public Task<MarketArbitrageResult?> GetArbitrageAsync(string homeWorld, IEnumerable<int> itemIds, int top = 10, CancellationToken cancellationToken = default);
    }

    public class UniversalisService : IUniversalisService
    {
        private const string EndPoint = "https://universalis.app/api/v2";
        public const int MaxItemsPerRequest = 100;
        // ponytail: 每個物品只看資料中心最便宜的 20 筆掛單（NQ/HQ 混在一起），更深的庫存不算，可利用數量可能低估
        private const int ArbitrageListings = 20;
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
            cancellationToken.ThrowIfCancellationRequested();
            var scope = worldDcOrRegion.Trim();
            var cacheKey = $"Universalis_{scope.ToLowerInvariant()}_{itemId}";
            if (_cache != null && _cache.TryGetValue(cacheKey, out UniversalisMarketDto? cached) && cached != null)
                return cached;

            try
            {
                var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{itemId}?listings=5&entries=5";
                var result = await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, cancellationToken);
                // ponytail: 價格變動快，只快取 5 分鐘擋重複查詢
                if (result == null || result.ItemId != itemId) throw new InvalidDataException();
                _cache?.Set(cacheKey, result, TimeSpan.FromMinutes(5));
                return result;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error fetching Universalis market for {Scope}/{ItemId}", scope, itemId);
                throw new UpstreamException("Universalis", ex);
            }
        }

        public async Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default, int listings = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = worldDcOrRegion.Trim();
            var result = new Dictionary<int, UniversalisMarketDto>();
            var missing = new List<int>();
            foreach (var id in itemIds.Distinct())
            {
                // 另一組快取 key：批次結果的掛單筆數不同，不能拿去回 get_market_price
                if (_cache != null && _cache.TryGetValue(BatchKey(scope, id, listings), out UniversalisMarketDto? cached) && cached != null) result[id] = cached;
                else missing.Add(id);
            }

            foreach (var chunk in missing.Chunk(MaxItemsPerRequest))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{string.Join(',', chunk)}?listings={listings}&entries=5";
                    // 只查一個物品時 Universalis 回傳單一物品格式，不是 items 字典
                    var items = chunk.Length == 1
                        ? new[] { await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, cancellationToken) }
                        : (await _httpClient.GetFromJsonAsync<UniversalisMultiMarketDto>(url, cancellationToken))?.Items.Values.ToArray() ?? throw new InvalidDataException();
                    foreach (var m in items)
                    {
                        if (m is null || !chunk.Contains(m.ItemId)) throw new InvalidDataException();
                        result[m.ItemId] = m;
                        _cache?.Set(BatchKey(scope, m.ItemId, listings), m, TimeSpan.FromMinutes(5));
                    }
                }
                catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
                {
                    _logger.LogError(ex, "Error fetching Universalis batch market for {Scope} ({Count} items)", scope, chunk.Length);
                    throw new UpstreamException("Universalis", ex);
                }
            }
            return result;
        }

        public async Task<MarketArbitrageResult?> GetArbitrageAsync(string homeWorld, IEnumerable<int> itemIds, int top = 10, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var worlds = await GetWorldsAsync(cancellationToken);
            var home = worlds.FirstOrDefault(w => string.Equals(w.Value, homeWorld.Trim(), StringComparison.OrdinalIgnoreCase));
            if (home.Value is null) return null;

            var dataCenter = (await GetDataCentersAsync(cancellationToken)).FirstOrDefault(dc => dc.Worlds.Contains(home.Key))?.Name;
            if (dataCenter is null) throw new UpstreamException("Universalis", new InvalidDataException());

            var ids = itemIds.Distinct().Take(MaxItemsPerRequest).ToList();
            if (ids.Count == 0) return new([], []);
            try
            {
                // 自己伺服器的成交均價與每日成交量（aggregated），加上資料中心最便宜的掛單與數量（一般市場端點）
                var url = $"{EndPoint}/aggregated/{Uri.EscapeDataString(home.Value)}/{string.Join(',', ids)}";
                var aggregatedTask = _httpClient.GetFromJsonAsync<UniversalisAggregatedDto>(url, cancellationToken);
                var listingsTask = GetMarketsAsync(dataCenter, ids, cancellationToken, ArbitrageListings);
                await Task.WhenAll(aggregatedTask, listingsTask);
                var sales = (await aggregatedTask)?.Results ?? throw new InvalidDataException();
                var listings = await listingsTask;
                var covered = sales.Where(item => HomePrice(item.Nq) != null || HomePrice(item.Hq) != null)
                    .Select(item => item.ItemId).Intersect(listings.Keys).ToHashSet();
                var missing = ids.Where(id => !covered.Contains(id)).ToList();
                if (missing.Count == ids.Count)
                    throw new ModelContextProtocol.McpException("Universalis returned no comparable market data. Check item IDs and retry later.");
                var rows = ComputeArbitrage(sales, listings, home.Value, top);
                return new MarketArbitrageResult(rows, missing);
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error fetching Universalis aggregated prices for {World}", homeWorld);
                throw new UpstreamException("Universalis", ex);
            }
        }

        private static double? HomePrice(UniversalisAggregatedQuality? quality)
        {
            var average = quality?.AverageSalePrice?.World?.Price;
            var recent = quality?.RecentPurchase?.World?.Price;
            return average > 0 ? average : recent > 0 ? recent : null;
        }

        /// <summary>
        /// 賣價 = 自己伺服器成交均價（沒有則用最近成交價），扣 5% 稅。
        /// 買進 = 資料中心其他伺服器的掛單由便宜往貴，只算買了還有賺的；
        /// 每日利潤 = 這些掛單一路買下去的利潤，但一天最多只算自己伺服器每日成交量那麼多個（賣不掉的不算）。
        /// </summary>
        internal static List<MarketArbitrageDto> ComputeArbitrage(IEnumerable<UniversalisAggregatedItem> items, IReadOnlyDictionary<int, UniversalisMarketDto> dcListings, string homeWorld, int top)
        {
            var rows = new List<MarketArbitrageDto>();
            foreach (var item in items)
            {
                var listings = dcListings.GetValueOrDefault(item.ItemId)?.CheapestListings ?? new();
                foreach (var (hq, q) in new[] { (false, item.Nq), (true, item.Hq) })
                {
                    var sell = HomePrice(q);
                    if (sell is null) continue;
                    var sellNet = sell.Value * (1 - SaleTax);

                    var profitable = listings
                        .Where(l => l.Hq == hq && l.PricePerUnit < sellNet && !string.Equals(l.WorldName, homeWorld, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(l => l.PricePerUnit)
                        .ToList();
                    if (profitable.Count == 0) continue;

                    var salesPerDay = q!.DailySaleVelocity?.World?.Quantity ?? 0;
                    double remaining = salesPerDay, dailyProfit = 0;
                    foreach (var l in profitable)
                    {
                        var take = Math.Min(l.Quantity, remaining);
                        dailyProfit += take * (sellNet - l.PricePerUnit);
                        remaining -= take;
                        if (remaining <= 0) break;
                    }

                    var cheapest = profitable[0];
                    rows.Add(new MarketArbitrageDto
                    {
                        ItemId = item.ItemId,
                        Hq = hq,
                        BuyWorld = cheapest.WorldName ?? "",
                        BuyPrice = cheapest.PricePerUnit,
                        HomeSellPrice = Math.Round(sell.Value, 0),
                        ProfitPerUnit = Math.Round(sellNet - cheapest.PricePerUnit, 0),
                        ProfitableUnitsListed = profitable.Sum(l => l.Quantity),
                        HomeSalesPerDay = Math.Round(salesPerDay, 1),
                        ExpectedDailyProfit = Math.Round(dailyProfit, 0),
                    });
                }
            }
            return rows.OrderByDescending(r => r.ExpectedDailyProfit).ThenByDescending(r => r.ProfitPerUnit).Take(top).ToList();
        }

        private async Task<List<UniversalisDataCenter>> GetDataCentersAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            const string cacheKey = "Universalis_DataCenters";
            if (_cache != null && _cache.TryGetValue(cacheKey, out List<UniversalisDataCenter>? cached) && cached != null)
                return cached;
            try
            {
                var dcs = await _httpClient.GetFromJsonAsync<List<UniversalisDataCenter>>($"{EndPoint}/data-centers", cancellationToken) ?? throw new InvalidDataException();
                if (dcs.Count == 0) throw new InvalidDataException();
                _cache?.Set(cacheKey, dcs, TimeSpan.FromDays(1));
                return dcs;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error fetching Universalis data center list");
                throw new UpstreamException("Universalis", ex);
            }
        }

        private async Task<IReadOnlyDictionary<int, string>> GetWorldsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            const string cacheKey = "Universalis_Worlds";
            if (_cache != null && _cache.TryGetValue(cacheKey, out IReadOnlyDictionary<int, string>? cached) && cached != null)
                return cached;
            try
            {
                var worlds = await _httpClient.GetFromJsonAsync<List<UniversalisWorld>>($"{EndPoint}/worlds", cancellationToken) ?? throw new InvalidDataException();
                if (worlds.Count == 0) throw new InvalidDataException();
                var map = worlds.ToDictionary(w => w.Id, w => w.Name);
                _cache?.Set(cacheKey, (IReadOnlyDictionary<int, string>)map, TimeSpan.FromDays(1));
                return map;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error fetching Universalis world list");
                throw new UpstreamException("Universalis", ex);
            }
        }

        private static string BatchKey(string scope, int id, int listings) => $"UniversalisBatch_{scope.ToLowerInvariant()}_{id}_{listings}";
    }
}
