using NetStoneMCP.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Services
{
    public interface ICraftProfitService
    {
        Task<CraftProfitDto?> GetCraftProfitAsync(string worldOrDataCenter, int itemId, CancellationToken cancellationToken = default);
    }

    public class CraftProfitService(IXIVAPIService xivapi, IUniversalisService universalis) : ICraftProfitService
    {
        // ponytail: 展開 3 層夠涵蓋大部分中間素材；更深的配方超過就當成直接買
        private const int MaxDepth = 3;

        public async Task<CraftProfitDto?> GetCraftProfitAsync(string worldOrDataCenter, int itemId, CancellationToken cancellationToken = default)
        {
            var root = await BuildAsync(itemId, null, 1, 0, cancellationToken);
            if (root.RecipeLookupFailed) throw new UpstreamException("XIVAPI", new InvalidDataException());
            if (root.Materials.Count == 0) return null; // 不是可製作物品

            // 1. 先展開整棵配方樹，2. 再一次抓所有物品價格
            // 要在 Price() 之前收集：決定「直接買」的節點會清掉子素材
            var failedLookups = Flatten(root).Where(n => n.RecipeLookupFailed).Select(n => n.Name ?? n.ItemId.ToString()).Distinct().ToList();

            var ids = new HashSet<int>();
            Collect(root, ids);
            // 整棵樹一次批次查價（每 100 個物品一個請求）
            var batch = await universalis.GetMarketsAsync(worldOrDataCenter, ids, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var prices = ids.ToDictionary(id => id, id => batch.GetValueOrDefault(id));

            var unpriced = new List<string>();
            foreach (var child in root.Materials) Price(child, prices, unpriced);
            double? craftCost = root.Materials.All(c => c.TotalCost.HasValue)
                ? root.Materials.Sum(c => c.TotalCost) / root.AmountResult : null;

            var sell = prices.GetValueOrDefault(itemId);
            double? sellPrice = sell is null ? null
                : sell.MinPriceHQ > 0 ? sell.MinPriceHQ
                : sell.AverageSoldPriceHQ > 0 ? sell.AverageSoldPriceHQ
                : sell.MinPriceNQ > 0 ? sell.MinPriceNQ
                : sell.AverageSoldPriceNQ > 0 ? sell.AverageSoldPriceNQ
                : null;
            double? profit = sellPrice - craftCost;

            var warnings = new List<string>();
            if (failedLookups.Count > 0) warnings.Add("Some recipes could not be checked. Buying those materials may overestimate costs.");
            if (unpriced.Count > 0) warnings.Add("Some materials have no price. Incomplete crafting paths are excluded.");
            if (sellPrice is null) warnings.Add("The product has no sale price. Profit is unknown.");

            return new CraftProfitDto
            {
                ItemId = itemId,
                Name = root.Name ?? "",
                Scope = worldOrDataCenter.Trim(),
                AmountResult = root.AmountResult,
                SellPricePerUnit = sellPrice,
                AverageSoldPriceHQ = sell?.AverageSoldPriceHQ ?? 0,
                AverageSoldPriceNQ = sell?.AverageSoldPriceNQ ?? 0,
                SalesPerDay = sell?.SalesPerDay ?? 0,
                CraftCostPerUnit = craftCost is double cost ? Math.Round(cost, 1) : null,
                ProfitPerUnit = profit is null ? null : Math.Round(profit.Value, 1),
                ProfitMargin = sellPrice > 0 && profit.HasValue ? Math.Round(profit.Value / sellPrice.Value, 3) : null,
                Warnings = warnings,
                Materials = root.Materials,
                UnpricedItems = unpriced.Distinct().ToList(),
                FailedRecipeLookups = failedLookups,
            };
        }

        private async Task<CraftNodeDto> BuildAsync(int itemId, string? name, int quantity, int depth, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var node = new CraftNodeDto { ItemId = itemId, Name = name, Quantity = quantity };
            // 碎晶/水晶/晶簇 (ID 2~19) 沒有配方，省一次查詢
            if (depth >= MaxDepth || itemId < 20) return node;

            IEnumerable<XivapiRecipeResultDto>? recipes;
            try
            {
                recipes = await xivapi.GetRecipesByItemIdAsync(itemId, ct);
            }
            catch (UpstreamException ex) when (depth > 0 && !ex.RateLimited && !ct.IsCancellationRequested)
            {
                recipes = null;
            }
            if (recipes is null)
            {
                node.RecipeLookupFailed = true; // 查詢失敗 ≠ 沒有配方，要讓使用者看得到
                return node;
            }
            var recipe = recipes.FirstOrDefault();
            if (recipe is null) return node;

            node.Name ??= recipe.Name;
            node.AmountResult = recipe.AmountResult;
            node.Materials = (await Task.WhenAll(recipe.Ingredients.Select(i => BuildAsync(i.ID, i.Name, i.Amount, depth + 1, ct)))).ToList();
            return node;
        }

        private static IEnumerable<CraftNodeDto> Flatten(CraftNodeDto node) => node.Materials.SelectMany(Flatten).Prepend(node);

        private static void Collect(CraftNodeDto node, HashSet<int> ids)
        {
            ids.Add(node.ItemId);
            foreach (var c in node.Materials) Collect(c, ids);
        }

        /// <summary>由下往上算：每個素材選「買」或「做」較便宜者</summary>
        internal static void Price(CraftNodeDto node, IReadOnlyDictionary<int, UniversalisMarketDto?> prices, List<string> unpriced)
        {
            var m = prices.GetValueOrDefault(node.ItemId);
            var buy = new[] { m?.MinPriceNQ ?? 0, m?.MinPriceHQ ?? 0 }.Where(p => p > 0).DefaultIfEmpty().Min();
            node.BuyUnitPrice = buy > 0 ? buy : null;

            if (node.Materials.Count > 0)
            {
                foreach (var c in node.Materials) Price(c, prices, unpriced);
                if (node.Materials.All(c => c.TotalCost.HasValue))
                    node.CraftUnitCost = Math.Round(node.Materials.Sum(c => c.TotalCost!.Value) / node.AmountResult, 1);
            }

            // ponytail: 用單位成本 × 數量，不處理產量進位（做 3 個只用 1 個的剩餘）與掛單數量不足
            if (node.CraftUnitCost is double craft && (node.BuyUnitPrice is null || craft < node.BuyUnitPrice))
            {
                node.Decision = "craft";
                node.TotalCost = craft * node.Quantity;
            }
            else if (node.BuyUnitPrice is int b)
            {
                node.Decision = "buy";
                node.TotalCost = (double)b * node.Quantity;
                node.Materials = new(); // 直接買就不用列出子素材，省 token
            }
            else
            {
                node.Decision = "unpriced";
                unpriced.Add(node.Name ?? node.ItemId.ToString());
            }
        }
    }
}
