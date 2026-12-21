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
        private readonly ToolCache _cache;

        public UniversalisService(HttpClient httpClient, ILogger<UniversalisService> logger, ToolCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache ?? ToolCache.Disabled;
        }

        public Task<UniversalisMarketDto?> GetMarketAsync(string worldDcOrRegion, int itemId, CancellationToken cancellationToken = default)
        {
            var scope = worldDcOrRegion.Trim();
            return _cache.GetAsync(("Market", scope.ToUpperInvariant(), itemId), _cache.Settings.MarketSeconds,
                ct => LoadMarketAsync(scope, itemId, ct), cancellationToken);
        }

        private async Task<UniversalisMarketDto?> LoadMarketAsync(string scope, int itemId, CancellationToken cancellationToken)
        {
            try
            {
                var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{itemId}?listings=5&entries=5";
                var result = await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, cancellationToken);
                if (result == null || result.ItemId != itemId) throw new InvalidDataException();
                return result;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError("Error fetching Universalis market ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Universalis", ex);
            }
        }

        public async Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default, int listings = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = worldDcOrRegion.Trim();
            var normalized = scope.ToUpperInvariant();
            return await _cache.GetBatchAsync(itemIds.Distinct().ToList(),
                id => ("Listing", normalized, listings, id),
                ids => ("MarketBatch", normalized, listings, string.Join(',', ids.Order())),
                _cache.Settings.MarketSeconds, (ids, ct) => LoadBatchAsync(scope, ids, listings, ct),
                cancellationToken, batchSize: MaxItemsPerRequest);
        }

        private async Task<Dictionary<int, UniversalisMarketDto>> LoadBatchAsync(string scope, List<int> chunk, int listings, CancellationToken ct)
        {
            try
            {
                var url = $"{EndPoint}/{Uri.EscapeDataString(scope)}/{string.Join(',', chunk)}?listings={listings}&entries=5";
                // Universalis returns a single item directly for a one-item batch.
                List<UniversalisMarketDto> items = chunk.Count == 1
                    ? [await _httpClient.GetFromJsonAsync<UniversalisMarketDto>(url, ct) ?? throw new InvalidDataException()]
                    : (await _httpClient.GetFromJsonAsync<UniversalisMultiMarketDto>(url, ct))?.Items.Values.ToList() ?? throw new InvalidDataException();
                if (items.Any(m => m is null || !chunk.Contains(m.ItemId))) throw new InvalidDataException();
                return items.ToDictionary(m => m.ItemId);
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, ct))
            {
                _logger.LogError("Error fetching Universalis batch market ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Universalis", ex);
            }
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
                var aggregatedTask = GetSalesAsync(home.Value, ids, cancellationToken);
                var listingsTask = GetMarketsAsync(dataCenter, ids, cancellationToken, ArbitrageListings);
                await Task.WhenAll(aggregatedTask, listingsTask);
                var sales = await aggregatedTask;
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
                _logger.LogError("Error fetching Universalis aggregated prices ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Universalis", ex);
            }
        }

        private async Task<List<UniversalisAggregatedItem>> GetSalesAsync(string world, List<int> ids, CancellationToken ct)
        {
            var sales = await _cache.GetBatchAsync(ids, id => ("Sales", world, id),
                missing => ("SalesBatch", world, string.Join(',', missing.Order())),
                _cache.Settings.MarketSeconds, async (missing, token) =>
                {
                    var url = $"{EndPoint}/aggregated/{Uri.EscapeDataString(world)}/{string.Join(',', missing)}";
                    var data = await _httpClient.GetFromJsonAsync<UniversalisAggregatedDto>(url, token);
                    if (data?.Results == null || data.Results.Any(r => r == null || !missing.Contains(r.ItemId)))
                        throw new InvalidDataException();
                    return data.Results.ToDictionary(row => row.ItemId);
                }, ct, cacheable: row => HomePrice(row.Nq) != null || HomePrice(row.Hq) != null);
            return ids.Where(sales.ContainsKey).Select(id => sales[id]).ToList();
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

        private Task<List<UniversalisDataCenter>> GetDataCentersAsync(CancellationToken cancellationToken)
            => _cache.GetAsync("Universalis_DataCenters", _cache.Settings.WorldsSeconds, LoadDataCentersAsync, cancellationToken);

        private async Task<List<UniversalisDataCenter>> LoadDataCentersAsync(CancellationToken cancellationToken)
        {
            try
            {
                var dcs = await _httpClient.GetFromJsonAsync<List<UniversalisDataCenter>>($"{EndPoint}/data-centers", cancellationToken) ?? throw new InvalidDataException();
                if (dcs.Count == 0) throw new InvalidDataException();
                return dcs;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError("Error fetching Universalis data center list ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Universalis", ex);
            }
        }

        private Task<IReadOnlyDictionary<int, string>> GetWorldsAsync(CancellationToken cancellationToken)
            => _cache.GetAsync("Universalis_Worlds", _cache.Settings.WorldsSeconds, LoadWorldsAsync, cancellationToken);

        private async Task<IReadOnlyDictionary<int, string>> LoadWorldsAsync(CancellationToken cancellationToken)
        {
            try
            {
                var worlds = await _httpClient.GetFromJsonAsync<List<UniversalisWorld>>($"{EndPoint}/worlds", cancellationToken) ?? throw new InvalidDataException();
                if (worlds.Count == 0) throw new InvalidDataException();
                var map = worlds.ToDictionary(w => w.Id, w => w.Name);
                return map;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError("Error fetching Universalis world list ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Universalis", ex);
            }
        }
    }
}
