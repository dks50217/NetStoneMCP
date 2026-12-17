using ModelContextProtocol;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class CollectTool(IFFXIVCollectService collectService)
    {
        [McpServerTool(Name = "search_ffxiv_collectable", Title = "Search FFXIV collectables")]
        [Description("Search FFXIV collectables on FFXIV Collect by name (English or Japanese): acquisition sources (how/where to get it), patch, description, tradeability, and owned percentage. " +
            "Categories: 'mounts' (also seats), 'minions', 'emotes' (also /command), 'hairstyles' (Modern Aesthetics), 'orchestrions' (music rolls, also number/category), " +
            "'spells' (Blue Mage spells: where to learn, type, aspect), 'bardings' (chocobo barding), 'fashions' (fashion accessories: wings, glasses, parasols, backpacks). " +
            "For achievements use get_ffxiv_achievement.")]
        public Task<IEnumerable<CollectItemDto>?> SearchCollectable(
            [Description("One of: " + FFXIVCollectService.Categories + ".")] string category,
            [Description("The name to search (e.g. 'Fatter Cat', 'Moon Flute', 'でぶチョコボ').")] string name,
            CancellationToken cancellationToken = default)
        {
            if (FFXIVCollectService.NormalizeCategory(category) is null)
                throw new McpException($"Unknown category '{category}'. Use one of: {FFXIVCollectService.Categories}.");
            return collectService.SearchCollectablesAsync(category, name, cancellationToken);
        }

        [McpServerTool(Name = "get_ffxiv_achievement", Title = "Get FFXIV Achievement Information")]
        [Description("Search for FFXIV achievement details, points, descriptions, and unlock rewards (such as titles, mounts, or items).")]
        public Task<IEnumerable<CollectAchievementDto>?> GetAchievement(
            [Description("The achievement name (e.g. 'Pal-less Palace', 'I Hope Senpai Notices Me').")] string name,
            CancellationToken cancellationToken = default)
            => collectService.SearchAchievementsAsync(name, cancellationToken);
    }
}
