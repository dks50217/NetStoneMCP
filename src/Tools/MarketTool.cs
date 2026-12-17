using ModelContextProtocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    // 市場工具直接收英文物品名稱或 ID，省掉先呼叫 get_item_by_name 的那一輪；
    // 只有這幾支開結構化輸出：其他工具的輸出 schema 太大（全開 tools/list 會從 15 KB 變 44 KB）
    [McpServerToolType]
    public class MarketTool(IUniversalisService universalisService, ICraftProfitService craftProfitService, IXIVAPIService xivapiService)
    {
        private const string ItemParam = "Exact English item name (e.g. 'Hi-Potion') or item ID. If the name is not exact, the error lists candidates to retry with.";

        [McpServerTool(UseStructuredContent = true, Name = "get_market_price", Title = "Get market board price")]
        [Description("Get current FFXIV market board prices for an item from Universalis: lowest NQ/HQ price, average sold price, sales per day, the 5 cheapest listings and the 5 most recent sales. Returns null if the world/data center name is wrong or the item cannot be sold on the market board.")]
        public async Task<UniversalisMarketDto?> GetMarketPrice(
            [Description("World, data center or region name (e.g. 'Tonberry', 'Mana', 'Japan', 'North-America'). A data center gives cross-world prices. If the user has not said which world or data center, ask them; never guess.")] string worldOrDataCenter,
            [Description(ItemParam)] string item,
            CancellationToken cancellationToken = default)
        {
            var id = (await ResolveAsync([item], cancellationToken))[0].ItemId;
            return await universalisService.GetMarketAsync(worldOrDataCenter, id, cancellationToken);
        }

        [McpServerTool(UseStructuredContent = true, Name = "get_craft_profit", Title = "Calculate crafting profit")]
        [Description("Calculate whether crafting an FFXIV item is profitable on a world/data center. Expands the recipe tree (up to 3 levels), prices every material on the market board via Universalis, picks the cheaper of buying or crafting each intermediate material, and returns craft cost per unit, expected sell price, profit, margin, sales per day and the material tree with a buy/craft decision per material. If failedRecipeLookups is not empty, those materials were priced as buy-only and the cost may be too high; mention it to the user. Returns null if the item has no recipe. Use this instead of calling get_item_recipes and get_market_price repeatedly.")]
        public async Task<CraftProfitDto?> GetCraftProfit(
            [Description("World, data center or region name (e.g. 'Tonberry', 'Mana'). A data center buys materials from the cheapest world. If the user has not said which world or data center, ask them; never guess.")] string worldOrDataCenter,
            [Description("The item to craft. " + ItemParam)] string item,
            CancellationToken cancellationToken = default)
        {
            var id = (await ResolveAsync([item], cancellationToken))[0].ItemId;
            try
            {
                return await craftProfitService.GetCraftProfitAsync(worldOrDataCenter, id, cancellationToken);
            }
            catch (HttpRequestException)
            {
                throw new McpException("XIVAPI is unavailable or rate limited right now; try again in a minute.");
            }
        }

        [McpServerTool(UseStructuredContent = true, Name = "get_market_arbitrage", Title = "Find cross-world market arbitrage")]
        [Description("Find FFXIV items worth buying on another world in the same data center and reselling on the user's home world. For each given item (NQ and HQ separately), compares listings on other worlds in the data center against the average sale price on the home world, after 5% sales tax. Expected daily profit walks the profitable listings from cheapest up, capped at the home world's daily sales, so items that rarely sell or have little stock rank low; profitableUnitsListed is how many units can be bought at a profit. Only profitable rows are returned; an empty list means none are profitable. Pass all candidate items in one call.")]
        public async Task<List<MarketArbitrageDto>> GetMarketArbitrage(
            [Description("The user's home world name (e.g. 'Tonberry'), not a data center. If the user has not said, ask them; never guess.")] string homeWorld,
            [Description("Candidate items, at most 100. Each is an exact English item name or an item ID.")] string[] items,
            [Description("How many results to return (default 10).")] int top = 10,
            CancellationToken cancellationToken = default)
        {
            if (items.Length > UniversalisService.MaxItemsPerRequest)
                throw new McpException($"At most {UniversalisService.MaxItemsPerRequest} items per call.");

            var resolved = await ResolveAsync(items, cancellationToken);
            var rows = await universalisService.GetArbitrageAsync(homeWorld, resolved.Select(r => r.ItemId), top, cancellationToken)
                ?? throw new McpException($"Unknown world '{homeWorld}' or Universalis is unavailable. Use a world name, not a data center.");
            var names = resolved.Where(r => r.Name != null).GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.First().Name);
            foreach (var row in rows) row.Name = names.GetValueOrDefault(row.ItemId);
            return rows;
        }

        /// <summary>名稱或 ID → 物品；有任何一個對不到就丟錯並附候選，讓 LLM 自己修正重試</summary>
        private async Task<List<ItemInformationDto>> ResolveAsync(IEnumerable<string> items, CancellationToken cancellationToken)
        {
            var result = await xivapiService.ResolveItemsAsync(items, cancellationToken);
            if (result.Unresolved.Count > 0)
            {
                var problems = result.Unresolved.Select(u => u.Value.Count == 0
                    ? $"'{u.Key}': no item found"
                    : $"'{u.Key}': not an exact name, candidates: {string.Join(", ", u.Value.Select(c => $"{c.Name} ({c.ItemId})"))}");
                throw new McpException($"{string.Join("; ", problems)}. Retry with an exact English item name or item ID.");
            }
            if (result.Resolved.Count == 0) throw new McpException("No item given.");
            return result.Resolved.Values.ToList();
        }
    }
}
