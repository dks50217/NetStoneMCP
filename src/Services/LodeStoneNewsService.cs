using Microsoft.Extensions.Logging;
using NetStoneMCP.Model;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Services
{
    public interface ILodeStoneNewsService
    {
        Task<LodeStoneNewsMaintenance?> GetCurrentMaintenances(CancellationToken cancellationToken = default);
        Task<IEnumerable<LodeStoneNewsItem>?> GetTopics(CancellationToken cancellationToken = default);
        Task<LodeStoneNewsItem?> GetPost(string id, CancellationToken cancellationToken = default);
    }

    public class LodeStoneNewsService : ILodeStoneNewsService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<LodeStoneNewsService>? _logger;
        private readonly ToolCache _cache;
        private readonly string _endPoint = "https://lodestonenews.com/news";

        private const string MaintenanceCacheKey = "Lodestone_Maintenance";
        private const string TopicsCacheKey = "Lodestone_Topics_jp";
        private const string PostCacheKeyPrefix = "Lodestone_Post_";

        public LodeStoneNewsService(
            HttpClient httpClient, 
            ILogger<LodeStoneNewsService>? logger = null, 
            ToolCache? cache = null)
        {
            _httpClient = httpClient;
            _logger = logger;
            _cache = cache ?? ToolCache.Disabled;
        }

        public Task<LodeStoneNewsMaintenance?> GetCurrentMaintenances(CancellationToken cancellationToken = default)
            => _cache.GetAsync(MaintenanceCacheKey, _cache.Settings.MaintenanceSeconds, LoadCurrentMaintenances, cancellationToken);

        private async Task<LodeStoneNewsMaintenance?> LoadCurrentMaintenances(CancellationToken cancellationToken)
        {
            try
            {
                var results = await _httpClient.GetFromJsonAsync<LodeStoneNewsMaintenance>(
                    $"{_endPoint}/maintenance/current", 
                    cancellationToken);

                return results;
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger?.LogError("Failed to get current maintenance ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Lodestone News", ex);
            }
        }

        public Task<IEnumerable<LodeStoneNewsItem>?> GetTopics(CancellationToken cancellationToken = default)
            => _cache.GetAsync(TopicsCacheKey, _cache.Settings.TopicsSeconds, LoadTopics, cancellationToken);

        private async Task<IEnumerable<LodeStoneNewsItem>?> LoadTopics(CancellationToken cancellationToken)
        {
            try
            {
                var results = await _httpClient.GetFromJsonAsync<IEnumerable<LodeStoneNewsItem>>(
                    $"{_endPoint}/topics?locale=jp", 
                    cancellationToken);

                if (results != null)
                {
                    var list = results as IReadOnlyList<LodeStoneNewsItem> ?? new List<LodeStoneNewsItem>(results);
                    return list;
                }

                throw new InvalidDataException();
            }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger?.LogError("Failed to get topics ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Lodestone News", ex);
            }
        }

        public Task<LodeStoneNewsItem?> GetPost(string id, CancellationToken cancellationToken = default)
            => _cache.GetAsync(PostCacheKeyPrefix + id, _cache.Settings.PostSeconds, ct => LoadPost(id, ct), cancellationToken);

        private async Task<LodeStoneNewsItem?> LoadPost(string id, CancellationToken cancellationToken)
        {
            try
            {
                var results = await _httpClient.GetFromJsonAsync<LodeStoneNewsItem>(
                    $"{_endPoint}/posts/{Uri.EscapeDataString(id)}", 
                    cancellationToken);

                return results;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
            catch (Exception ex) when (UpstreamException.ShouldWrap(ex, cancellationToken))
            {
                _logger?.LogError("Failed to get post ({ErrorType}).", UpstreamException.Describe(ex));
                throw new UpstreamException("Lodestone News", ex);
            }
        }
    }
}
