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
    [McpServerToolType]
    public class CollectTool(IFFXIVCollectService collectService)
    {
        // 名稱留空時 FFXIV Collect 回傳整份清單（坐騎 356 筆約 4 萬 token、成就 4,000 筆），所以只給總數＋前幾筆
        public const int MaxResults = 20;

        private static CollectSearchPage<T>? Page<T>(IEnumerable<T>? items, string name)
        {
            if (items is null) return null;
            var list = items.ToList();
            return new(list.Count, string.IsNullOrWhiteSpace(name) ? [] : list.Take(MaxResults).ToList());
        }

        [McpServerTool(Name = "search_ffxiv_collectable", Title = "Search FFXIV collectables")]
        [Description("Search FFXIV collectables on FFXIV Collect by name (English or Japanese): acquisition sources (how/where to get it), patch, description, tradeability, and owned percentage. " +
            "Categories: 'mounts' (also seats), 'minions', 'emotes' (also /command), 'hairstyles' (Modern Aesthetics), 'orchestrions' (music rolls, also number/category), " +
            "'spells' (Blue Mage spells: where to learn, type, aspect), 'bardings' (chocobo barding), 'fashions' (fashion accessories: wings, glasses, parasols, backpacks). " +
            "Returns total (number of matches) and at most 20 results. Leave name empty to get only the total count of the category (e.g. how many mounts exist). " +
            "For achievements use get_ffxiv_achievement.")]
        public async Task<CollectSearchPage<CollectItemDto>?> SearchCollectable(
            [Description("One of: " + FFXIVCollectService.Categories + ".")] string category,
            [Description("The name to search (e.g. 'Fatter Cat', 'Moon Flute', 'でぶチョコボ').")] string name,
            CancellationToken cancellationToken = default)
        {
            if (FFXIVCollectService.NormalizeCategory(category) is null)
                throw new McpException($"Unknown category '{category}'. Use one of: {FFXIVCollectService.Categories}.");
            return Page(await collectService.SearchCollectablesAsync(category, name, cancellationToken), name);
        }

        [McpServerTool(Name = "get_ffxiv_achievement", Title = "Get FFXIV Achievement Information")]
        [Description("Search for FFXIV achievement details, points, descriptions, and unlock rewards (such as titles, mounts, or items). " +
            "Returns total (number of matches) and at most 20 results; leave name empty to get only the total count.")]
        public async Task<CollectSearchPage<CollectAchievementDto>?> GetAchievement(
            [Description("The achievement name (e.g. 'Pal-less Palace', 'I Hope Senpai Notices Me').")] string name,
            CancellationToken cancellationToken = default)
            => Page(await collectService.SearchAchievementsAsync(name, cancellationToken), name);
    }
}
