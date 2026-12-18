using System.ComponentModel.DataAnnotations;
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
        private const string LimitDescription = "Product limit. Check hasMore for additional products.";

        private static StoreProductResult? ToResult(StoreProductDto? response)
        {
            if (response is null) return null;
            if (response.products is null)
                throw new UpstreamException("FFXIV Online Store", new InvalidDataException());
            return new StoreProductResult(response.products, response.hasMore);
        }

        private static void ValidateLimit(int limit)
        {
            if (limit is < 1 or > StoreService.MaxProducts)
                throw new ModelContextProtocol.McpException($"limit must be between 1 and {StoreService.MaxProducts}.");
        }

        [McpServerTool(Name = "get_store_categories", Title = "Store categories",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List FFXIV Online Store categories for get_store_product.")]
        public async Task<IEnumerable<StoreCategory>?> GetStoreCategories(CancellationToken cancellationToken = default)
        {
            return await _storeService.GetStoreCategories(cancellationToken);
        }

        [McpServerTool(Name = "get_store_new_product", Title = "New products",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List new FFXIV Online Store products.")]
        public async Task<StoreProductResult?> GetStoreNewItem(
            [Range(1, StoreService.MaxProducts), Description(LimitDescription)] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            ValidateLimit(limit);
            return ToResult(await _storeService.GetStoreNewItem(limit, cancellationToken));
        }

        [McpServerTool(Name = "get_store_on_sale_product", Title = "Store sales",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List discounted FFXIV Online Store products.")]
        public async Task<StoreProductResult?> GetStoreOnSaleNewItem(
            [Range(1, StoreService.MaxProducts), Description(LimitDescription)] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            ValidateLimit(limit);
            return ToResult(await _storeService.GetStoreOnSaleItem(limit, cancellationToken));
        }

        [McpServerTool(Name = "get_store_product", Title = "Store products",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List FFXIV Online Store products by category.")]
        public async Task<StoreProductResult> GetStoreProduct(
            [Description("Category from get_store_categories.")] string name,
            [Range(1, StoreService.MaxProducts), Description(LimitDescription)] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            ValidateLimit(limit);
            return ToResult(await _storeService.GetStoreProduct(name, limit, cancellationToken))
                ?? throw new ModelContextProtocol.McpException("Unknown category. Use get_store_categories to check the name.");
        }
    }
}
