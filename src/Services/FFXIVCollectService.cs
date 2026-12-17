using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetStoneMCP.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Services
{
    public interface IFFXIVCollectService
    {
        Task<IEnumerable<CollectAchievementDto>?> SearchAchievementsAsync(string name, CancellationToken cancellationToken = default);
        Task<IEnumerable<CollectItemDto>?> SearchCollectablesAsync(string category, string name, CancellationToken cancellationToken = default);
    }

    public class FFXIVCollectService : IFFXIVCollectService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<FFXIVCollectService> _logger;
        private readonly IMemoryCache? _cache;
        private readonly string _baseUrl = "https://ffxivcollect.com/api";

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public FFXIVCollectService(HttpClient httpClient, ILogger<FFXIVCollectService> logger, IMemoryCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache;
        }

        private async Task<IEnumerable<T>?> SearchEndpointAsync<T>(string endpoint, string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = $"Collect_{endpoint}_{name.Trim().ToLowerInvariant()}";
            if (_cache != null && _cache.TryGetValue(cacheKey, out IEnumerable<T>? cached) && cached != null)
            {
                return cached;
            }

            try
            {
                var queryParam = Uri.EscapeDataString(name);
                var url = $"{_baseUrl}/{endpoint}?name_en_or_name_ja_or_name_fr_or_name_de_cont={queryParam}";

                var response = await _httpClient.GetFromJsonAsync<CollectSearchResultDto<T>>(url, _jsonOptions, cancellationToken);
                var results = response?.Results;

                if (results != null)
                {
                    var list = results.ToList();
                    _cache?.Set(cacheKey, (IEnumerable<T>)list, TimeSpan.FromMinutes(30));
                    return list;
                }

                throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger.LogError(ex, "Failed to search FFXIV Collect endpoint '{Endpoint}' with query '{Query}'", endpoint, name);
                throw new UpstreamException("FFXIV Collect", ex);
            }
        }

        public Task<IEnumerable<CollectAchievementDto>?> SearchAchievementsAsync(string name, CancellationToken cancellationToken = default)
            => SearchEndpointAsync<CollectAchievementDto>("achievements", name, cancellationToken);

        public const string Categories = "mounts, minions, emotes, hairstyles, orchestrions, spells, bardings, fashions";

        /// <summary>接受單複數與 accessory 別名；不在白名單內回傳 null（避免任意字串進 URL 路徑）</summary>
        public static string? NormalizeCategory(string category) => category.Trim().ToLowerInvariant() switch
        {
            "mount" or "mounts" => "mounts",
            "minion" or "minions" => "minions",
            "emote" or "emotes" => "emotes",
            "hairstyle" or "hairstyles" => "hairstyles",
            "orchestrion" or "orchestrions" => "orchestrions",
            "spell" or "spells" => "spells",
            "barding" or "bardings" => "bardings",
            "fashion" or "fashions" or "accessory" or "accessories" => "fashions",
            _ => null
        };

        public Task<IEnumerable<CollectItemDto>?> SearchCollectablesAsync(string category, string name, CancellationToken cancellationToken = default)
            => NormalizeCategory(category) is string endpoint
                ? SearchEndpointAsync<CollectItemDto>(endpoint, name, cancellationToken)
                : Task.FromResult<IEnumerable<CollectItemDto>?>(null);
    }
}
