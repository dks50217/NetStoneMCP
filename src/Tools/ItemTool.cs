using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace NetStoneMCP.Tools
{
    [McpServerToolType]
    public class ItemTool(IXIVAPIService xivapiService, ILogger<ItemTool> logger)
    {
        private readonly IXIVAPIService _xivapiService = xivapiService;
        private readonly ILogger<ItemTool> _logger = logger;

        [McpServerTool(Name = "get_item_by_name", Title = "Item search",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("Find up to 20 candidates by partial English or Traditional Chinese name. Skip this search if the item name or ID is known.")]
        public async Task<IEnumerable<ItemInformationDto>?> GetItemByName(
            [Description("Partial English or Traditional Chinese name, e.g. Potion or 治療藥.")] string name,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ModelContextProtocol.McpException("Provide a partial item name.");
            var result = await _xivapiService.GetItemIdByNameAsync(name.Trim(), cancellationToken);

            if (result is null) return null;

            // ponytail: 模糊搜尋常回 100 筆，只給前 20 筆；要更多就請使用者給更精確的名稱
            return result.Take(20).Select(r => new ItemInformationDto
            {
                ItemId = r.RowId,
                Name = r.Fields.Name
            }).ToList();
        }

        [McpServerTool(Name = "get_item_recipes", Title = "Item recipes",
            UseStructuredContent = true, ReadOnly = true, Destructive = false, OpenWorld = true)]
        [Description("List recipes, job levels, yields and ingredients by ID or exact English or Traditional Chinese name. For profit estimates use get_craft_profit directly.")]
        public async Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemId(
            [Range(1, int.MaxValue), Description("Positive item ID. Takes precedence over name.")] int? id = null,
            [Description("Exact English or Traditional Chinese item name if id is omitted.")] string? name = null,
            CancellationToken cancellationToken = default)
        {
            if (id is < 1 || (id is null && string.IsNullOrWhiteSpace(name)))
                throw new ModelContextProtocol.McpException("Provide a positive item ID or an exact item name.");
            var itemId = id ?? (await _xivapiService.ResolveRequiredAsync([name!], cancellationToken))[0].ItemId;
            return await _xivapiService.GetRecipesByItemIdAsync(itemId, cancellationToken);
        }
    }
}
