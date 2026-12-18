using System.ComponentModel.DataAnnotations;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    // 市場工具直接收英文物品名稱或 ID，省掉先呼叫 get_item_by_name 的那一輪。
    [McpServerToolType]
    public class MarketTool(IUniversalisService universalisService, ICraftProfitService craftProfitService, IXIVAPIService xivapiService)
    {
        private const string ItemParam = "Exact English or Traditional Chinese name, or item ID as a string.";
        private const string ScopeParam = "World, data center or region, e.g. Tonberry, Mana or Japan.";
        // One NQ and one HQ result per candidate.
        private const int MaxRows = UniversalisService.MaxItemsPerRequest * 2;

        [McpServerTool(Name = "get_market_price", Title = "Market prices",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Check Universalis NQ/HQ prices, daily sales, five cheapest listings and five latest sales.")]
        public async Task<UniversalisMarketDto> GetMarketPrice(
            [Description(ScopeParam)] string worldOrDataCenter,
            [Description(ItemParam)] string item,
            CancellationToken cancellationToken = default)
        {
            RequireMarketScope(worldOrDataCenter);
            var id = (await xivapiService.ResolveRequiredAsync([item], cancellationToken))[0].ItemId;
            return await universalisService.GetMarketAsync(worldOrDataCenter, id, cancellationToken)
                ?? throw new McpException("Market not found. Check the world, data center or region and whether the item is marketable.");
        }

        [McpServerTool(Name = "get_craft_profit", Title = "Crafting profit",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Estimate unit cost, sale price, profit, margin and daily sales. Compare buying vs crafting materials up to three recipe levels. No result means no recipe.")]
        public async Task<CraftProfitDto?> GetCraftProfit(
            [Description(ScopeParam)] string worldOrDataCenter,
            [Description(ItemParam)] string item,
            CancellationToken cancellationToken = default)
        {
            RequireMarketScope(worldOrDataCenter);
            var id = (await xivapiService.ResolveRequiredAsync([item], cancellationToken))[0].ItemId;
            var result = await craftProfitService.GetCraftProfitAsync(worldOrDataCenter, id, cancellationToken);
            // 用中文問就用中文回：配方資料只有英文，名稱換成繁中（對照表沒有的保留英文）
            if (result != null && XIVAPIService.IsChinese(item))
            {
                var zh = await xivapiService.GetChineseNamesAsync(cancellationToken);
                result.Name = zh.GetValueOrDefault(result.ItemId, result.Name);
                void Translate(IEnumerable<CraftNodeDto> nodes)
                {
                    foreach (var n in nodes) { n.Name = zh.GetValueOrDefault(n.ItemId, n.Name ?? ""); Translate(n.Materials); }
                }
                Translate(result.Materials);
            }
            return result;
        }

        [McpServerTool(Name = "get_market_arbitrage", Title = "Market arbitrage",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Rank cross-world NQ/HQ purchases for resale at home after 5% tax. Daily profit is capped by listings and home sales volume. Check missingItemIds for skipped items.")]
        public async Task<MarketArbitrageResult> GetMarketArbitrage(
            [Description("Home world, e.g. Tonberry.")] string homeWorld,
            [MinLength(1), MaxLength(UniversalisService.MaxItemsPerRequest), Description("Batch of exact English or Traditional Chinese names, or item IDs as strings.")] string[] items,
            [Range(1, MaxRows), Description("Maximum profitable rows.")] int top = 10,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(homeWorld)) throw new McpException("Specify the user's home world.");
            if (top is < 1 or > MaxRows) throw new McpException($"top must be between 1 and {MaxRows}.");
            if (items is null || items.Length is < 1 or > UniversalisService.MaxItemsPerRequest)
                throw new McpException($"Provide 1 to {UniversalisService.MaxItemsPerRequest} items per call.");

            var resolved = await xivapiService.ResolveRequiredAsync(items, cancellationToken);
            var report = await universalisService.GetArbitrageAsync(homeWorld, resolved.Select(r => r.ItemId), top, cancellationToken)
                ?? throw new McpException($"Unknown world '{homeWorld}'. Use a world name from get_world.");
            var names = resolved.Where(r => r.Name != null).GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.First().Name);
            foreach (var row in report.Result) row.Name = names.GetValueOrDefault(row.ItemId);
            return report;
        }

        private static void RequireMarketScope(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope))
                throw new McpException("Specify a world, data center or region.");
        }
    }
}
