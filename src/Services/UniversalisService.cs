using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetStoneMCP.Model;
using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Services
{
    public interface IUniversalisService
    {
        public Task<UniversalisMarketDto?> GetMarketAsync(string worldDcOrRegion, int itemId, CancellationToken cancellationToken = default);
    }

    public class UniversalisService : IUniversalisService
    {
        private const string EndPoint = "https://universalis.app/api/v2";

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
    }
}
