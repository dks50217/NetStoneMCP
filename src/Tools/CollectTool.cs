using System.ComponentModel.DataAnnotations;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class CollectTool(IFFXIVCollectService collectService)
    {
        private const string NameDescription = "English or Japanese name. Leave empty to match all names.";
        private const string CountDescription = "Defaults to true for an empty name. Set false to browse all names.";
        private const string PatchDescription = "Exact patch number as a string, e.g. 4.45.";

        [McpServerTool(Name = "search_ffxiv_collectable", Title = "Collectables",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find acquisition sources, patch and ownership on FFXIV Collect. Spells are Blue Mage spells, fashions are accessories, orchestrions are music rolls.")]
        public async Task<SearchPage<CollectItemDto>?> SearchCollectable(
            [AllowedValues("mounts", "minions", "emotes", "hairstyles", "orchestrions", "spells", "bardings", "fashions",
                "坐騎", "寵物", "情感動作", "髮型", "樂譜", "青魔法", "陸行鳥裝甲", "時尚配件",
                "坐骑", "宠物", "情感动作", "发型", "乐谱", "陆行鸟装甲", "时尚配件")] string category,
            [Description(NameDescription)] string name = "",
            [Range(0, int.MaxValue), Description(Pagination.OffsetDescription)] int offset = 0,
            [Range(1, Pagination.MaxLimit)] int limit = Pagination.DefaultLimit,
            [Description(PatchDescription)] string? patch = null,
            [Description(CountDescription)] bool? countOnly = null,
            CancellationToken cancellationToken = default)
        {
            var page = new Pagination(offset, limit);
            if (string.IsNullOrWhiteSpace(category) || FFXIVCollectService.NormalizeCategory(category) is not string endpoint)
                throw new McpException($"Unknown category '{category}'. Use one of: {FFXIVCollectService.Categories}.");

            var matches = await collectService.SearchCollectablesAsync(endpoint, name.Trim(), cancellationToken);
            patch = patch?.Trim();
            if (!string.IsNullOrEmpty(patch)) matches = matches?.Where(item => item.Patch == patch);
            return page.Apply(matches, countOnly ?? string.IsNullOrWhiteSpace(name));
        }

        [McpServerTool(Name = "get_ffxiv_achievement", Title = "Achievements",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find achievement requirements, points and rewards.")]
        public async Task<SearchPage<CollectAchievementDto>?> GetAchievement(
            [Description(NameDescription)] string name = "",
            [Range(0, int.MaxValue), Description(Pagination.OffsetDescription)] int offset = 0,
            [Range(1, Pagination.MaxLimit)] int limit = Pagination.DefaultLimit,
            [Description("Exact achievement category name, case-insensitive.")] string? category = null,
            [Description(PatchDescription)] string? patch = null,
            [Description(CountDescription)] bool? countOnly = null,
            CancellationToken cancellationToken = default)
        {
            var page = new Pagination(offset, limit);
            var matches = await collectService.SearchAchievementsAsync(name.Trim(), cancellationToken);
            category = category?.Trim();
            patch = patch?.Trim();
            if (!string.IsNullOrEmpty(category))
                matches = matches?.Where(item => string.Equals(item.Category?.Name, category, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(patch)) matches = matches?.Where(item => item.Patch == patch);
            return page.Apply(matches, countOnly ?? string.IsNullOrWhiteSpace(name));
        }
    }
}
