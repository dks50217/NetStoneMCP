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
        [Description("Find up to 20 FFXIV item IDs and exact English names by partial name.")]
        public async Task<IEnumerable<ItemInformationDto>?> GetItemByName(
            [Description("Partial English name, e.g. Potion.")] string name,
            CancellationToken cancellationToken = default)
        {
            var result = await _xivapiService.GetItemIdByNameAsync(name, cancellationToken);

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
        [Description("List recipes, job levels, yields and ingredients for an item ID.")]
        public async Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemId(
            [Range(1, int.MaxValue), Description("Item ID from get_item_by_name.")] int id,
            CancellationToken cancellationToken = default)
        {
            if (id < 1) throw new ModelContextProtocol.McpException("Provide a positive item ID from get_item_by_name.");
            return await _xivapiService.GetRecipesByItemIdAsync(id, cancellationToken);
        }
    }
}
