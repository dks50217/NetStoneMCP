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

        [McpServerTool(Name = "search_ffxiv_collectable", Title = "Collectables",
            ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find acquisition sources, patch and ownership on FFXIV Collect. Spells are Blue Mage spells, fashions are accessories, orchestrions are music rolls. Returns total and up to 20 matches.")]
        public async Task<CollectSearchPage<CollectItemDto>?> SearchCollectable(
            [AllowedValues("mounts", "minions", "emotes", "hairstyles", "orchestrions", "spells", "bardings", "fashions")] string category,
            [Description("English or Japanese name. Use an empty string for count only.")] string name,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(category) || FFXIVCollectService.NormalizeCategory(category) is null)
                throw new McpException($"Unknown category '{category}'. Use one of: {FFXIVCollectService.Categories}.");
            return Page(await collectService.SearchCollectablesAsync(category, name, cancellationToken), name);
        }

        [McpServerTool(Name = "get_ffxiv_achievement", Title = "Achievements",
            ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find achievement requirements, points and rewards. Returns total and up to 20 matches.")]
        public async Task<CollectSearchPage<CollectAchievementDto>?> GetAchievement(
            [Description("English or Japanese name. Use an empty string for count only.")] string name,
            CancellationToken cancellationToken = default)
            => Page(await collectService.SearchAchievementsAsync(name, cancellationToken), name);
    }
}
