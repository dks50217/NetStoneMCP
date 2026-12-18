using ModelContextProtocol;
using NetStoneMCP.Model;
using NetStoneMCP.Services;

namespace NetStoneMCP.Tools;

internal static class ItemLookup
{
    /// <summary>名稱或 ID → 物品；有任何一個對不到就丟錯並附候選，讓 LLM 自己修正重試</summary>
    public static async Task<List<ItemInformationDto>> ResolveRequiredAsync(
        this IXIVAPIService xivapiService, IEnumerable<string> items, CancellationToken cancellationToken)
    {
        if (items.Any(item => string.IsNullOrWhiteSpace(item) || (int.TryParse(item, out var id) && id < 1)))
            throw new McpException("Each item must be an English name or a positive item ID.");
        var result = await xivapiService.ResolveItemsAsync(items, cancellationToken);
        if (result.Unresolved.Count > 0)
        {
            var problems = result.Unresolved.Select(u => u.Value.Count == 0
                ? $"'{u.Key}': no item found"
                : $"'{u.Key}': no unique match, candidates: {string.Join(", ", u.Value.Select(c => $"{c.Name} ({c.ItemId})"))}");
            throw new McpException($"{string.Join("; ", problems)}. Retry with an exact English item name or item ID.");
        }
        if (result.Resolved.Count == 0) throw new McpException("No item given.");
        return result.Resolved.Values.ToList();
    }
}
