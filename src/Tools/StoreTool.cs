using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class StoreTool(IStoreService storeService, ILogger<StoreTool> logger)
    {
        private readonly IStoreService _storeService = storeService;
        private readonly ILogger<StoreTool> _logger = logger;

        [McpServerTool(Name = "get_store_categories", Title = "Get FFXIV store categories")]
        [Description("Get all product categories available in the FFXIV Online Store.")]
        public async Task<IEnumerable<StoreCategory>?> GetStoreCategories(CancellationToken cancellationToken = default)
        {
            return await _storeService.GetStoreCategories(cancellationToken);
        }

        [McpServerTool(Name = "get_store_new_product", Title = "Get FFXIV store new products")]
        [Description("Get newly released items and products in the FFXIV Online Store.")]
        public async Task<StoreProductDto?> GetStoreNewItem(
            [Description("How many products to return (1-50, default 10). The result's hasMore tells whether more exist.")] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            return await _storeService.GetStoreNewItem(limit, cancellationToken);
        }

        [McpServerTool(Name = "get_store_on_sale_product", Title = "Get FFXIV store on sale products")]
        [Description("Get items and products currently on discount/sale in the FFXIV Online Store.")]
        public async Task<StoreProductDto?> GetStoreOnSaleNewItem(
            [Description("How many products to return (1-50, default 10). The result's hasMore tells whether more exist.")] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            return await _storeService.GetStoreOnSaleItem(limit, cancellationToken);
        }

        [McpServerTool(Name = "get_store_product", Title = "Get FFXIV store products by category name")]
        [Description("Get FFXIV Online Store products under a specific category (e.g. 'Mounts', 'Minions', 'Costumes').")]
        public async Task<StoreProductDto?> GetStoreProduct(
            [Description("The store category name (e.g. 'Mounts', 'Minions', 'Costumes').")] string name,
            [Description("How many products to return (1-50, default 10). The result's hasMore tells whether more exist.")] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            return await _storeService.GetStoreProduct(name, limit, cancellationToken)
                ?? throw new ModelContextProtocol.McpException("Unknown category. Use get_store_categories to check the name.");
        }
    }
}
