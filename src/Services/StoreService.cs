using Microsoft.Extensions.Logging;
using NetStoneMCP.Const;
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
    public interface IStoreService
    {
        Task<IEnumerable<StoreCategory>?> GetStoreCategories(CancellationToken cancellationToken = default);
        Task<StoreProductDto?> GetStoreNewItem(int limit = 5, CancellationToken cancellationToken = default);
        Task<StoreProductDto?> GetStoreOnSaleItem(int limit = 5, CancellationToken cancellationToken = default);
        Task<StoreProductDto?> GetStoreProduct(string name, int limit = 5, CancellationToken cancellationToken = default);
    }

    public class StoreService : IStoreService
    {
        public const int MaxProducts = 50;
        private readonly HttpClient _httpClient;
        private readonly ILogger<StoreService> _logger;
        private readonly ToolCache _cache;

        private readonly string _endPoint = "https://api.store.finalfantasyxiv.com/ffxivcatalog/api";
        private const string CategoriesCacheKey = "Store_Categories";
        private const int Offset = 0;
        private const string CurrentCulture = "en-US";

        public StoreService(HttpClient httpClient, ILogger<StoreService> logger, ToolCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache ?? ToolCache.Disabled;
        }

        public Task<IEnumerable<StoreCategory>?> GetStoreCategories(CancellationToken cancellationToken = default)
            => _cache.GetAsync(CategoriesCacheKey, _cache.Settings.StoreCategoriesSeconds, LoadStoreCategories, cancellationToken);

        private async Task<IEnumerable<StoreCategory>?> LoadStoreCategories(CancellationToken cancellationToken)
        {
            var requestUri = $"{_endPoint}/categories?lang={CurrentCulture}";
            _logger.LogInformation("Calling GetStoreCategories with URI: {RequestUri}", requestUri);

            try
            {
                var result = await _httpClient.GetFromJsonAsync<StoreDto>(requestUri, cancellationToken);

                if (result?.categories == null)
                {
                    _logger.LogWarning("GetStoreCategories returned null or empty categories.");
                    throw new InvalidDataException();
                }

                var categories = result.categories.ToList();

                _logger.LogInformation("GetStoreCategories returned {Count} categories.", categories.Count);
                return categories;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Exception occurred in GetStoreCategories.");
                throw new UpstreamException("FFXIV Online Store", ex);
            }
        }

        public Task<StoreProductDto?> GetStoreNewItem(int limit = 5, CancellationToken cancellationToken = default)
            => GetProductsAsync($"filters={StoreFilterTypes.NEW}", limit, cancellationToken);

        public Task<StoreProductDto?> GetStoreOnSaleItem(int limit = 5, CancellationToken cancellationToken = default)
            => GetProductsAsync($"filters={StoreFilterTypes.ON_SALE}", limit, cancellationToken);

        public async Task<StoreProductDto?> GetStoreProduct(string name, int limit = 5, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var categories = await GetStoreCategories(cancellationToken);
            var category = categories?.FirstOrDefault(c => string.Equals(c.name, name, StringComparison.OrdinalIgnoreCase));

            if (category == null)
            {
                _logger.LogWarning("Store category '{CategoryName}' not found.", name);
                return null;
            }

            // The store silently ignores a misspelled categoryId and returns new products.
            return await GetProductsAsync($"categoryId={category.id}", limit, cancellationToken);
        }

        private Task<StoreProductDto?> GetProductsAsync(string filter, int limit, CancellationToken cancellationToken)
        {
            var clampedLimit = Math.Clamp(limit, 1, MaxProducts);
            var requestUri = $"{_endPoint}/products/?lang={CurrentCulture}&currency=USD&limit={clampedLimit}&offset={Offset}&{filter}";
            return _cache.GetAsync(requestUri, _cache.Settings.StoreProductsSeconds,
                ct => LoadProductsAsync(requestUri, ct), cancellationToken);
        }

        private async Task<StoreProductDto?> LoadProductsAsync(string requestUri, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _httpClient.GetFromJsonAsync<StoreProductDto>(requestUri, cancellationToken);
                return result?.products != null ? result : throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Failed to fetch store products.");
                throw new UpstreamException("FFXIV Online Store", ex);
            }
        }
    }
}
