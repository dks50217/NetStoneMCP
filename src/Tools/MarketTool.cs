using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class MarketTool(IUniversalisService universalisService)
    {
        [McpServerTool(Name = "get_market_price", Title = "Get market board price")]
        [Description("Get current FFXIV market board prices for an item from Universalis: lowest NQ/HQ price, average sold price, sales per day, the 5 cheapest listings and the 5 most recent sales. Get the item ID first with get_item_by_name. Returns null if the world/data center name is wrong or the item cannot be sold on the market board.")]
        public Task<UniversalisMarketDto?> GetMarketPrice(
            [Description("World, data center or region name (e.g. 'Tonberry', 'Mana', 'Japan', 'North-America'). A data center gives cross-world prices. If the user has not said which world or data center, ask them; never guess.")] string worldOrDataCenter,
            [Description("The FFXIV item ID (e.g. 4551 for Potion).")] int itemId,
            CancellationToken cancellationToken = default)
            => universalisService.GetMarketAsync(worldOrDataCenter, itemId, cancellationToken);
    }
}
