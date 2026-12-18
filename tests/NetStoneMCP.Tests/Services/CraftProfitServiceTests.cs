using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services
{
    public class CraftProfitServiceTests
    {
        // 沒列在 recipes 的物品 = 沒有配方（空集合），列在 failing 的模擬上游故障
        private class FakeXivapi(Dictionary<int, XivapiRecipeResultDto> recipes, params int[] failing) : IXIVAPIService
        {
            public Task<IEnumerable<XivapiResult>?> GetItemIdByNameAsync(string itemName, CancellationToken cancellationToken = default) => Task.FromResult<IEnumerable<XivapiResult>?>(null);
            public Task<IEnumerable<XivapiRecipeResultDto>?> GetRecipesByItemIdAsync(int itemId, CancellationToken cancellationToken = default) =>
                Task.FromResult<IEnumerable<XivapiRecipeResultDto>?>(
                    failing.Contains(itemId) ? throw new UpstreamException("XIVAPI", new HttpRequestException())
                    : recipes.TryGetValue(itemId, out var r) ? new[] { r } : System.Array.Empty<XivapiRecipeResultDto>());
            public Task<ItemResolution> ResolveItemsAsync(IEnumerable<string> items, CancellationToken cancellationToken = default) => Task.FromResult(new ItemResolution());
            public Task<Dictionary<int, string>> GetChineseNamesAsync(CancellationToken cancellationToken = default) => Task.FromResult(new Dictionary<int, string>());
        }

        private class FakeUniversalis(Dictionary<int, UniversalisMarketDto> markets) : IUniversalisService
        {
            public Task<UniversalisMarketDto?> GetMarketAsync(string worldDcOrRegion, int itemId, CancellationToken cancellationToken = default) =>
                Task.FromResult(markets.GetValueOrDefault(itemId));
            public int BatchCalls { get; private set; }
            public Task<IReadOnlyDictionary<int, UniversalisMarketDto>> GetMarketsAsync(string worldDcOrRegion, IEnumerable<int> itemIds, CancellationToken cancellationToken = default, int listings = 0)
            {
                BatchCalls++;
                return Task.FromResult<IReadOnlyDictionary<int, UniversalisMarketDto>>(itemIds.Where(markets.ContainsKey).ToDictionary(id => id, id => markets[id]));
            }
            public Task<MarketArbitrageResult?> GetArbitrageAsync(string homeWorld, IEnumerable<int> itemIds, int top = 10, CancellationToken cancellationToken = default) =>
                Task.FromResult<MarketArbitrageResult?>(null);
        }

        private static RecipeIngredient Ing(int id, string name, int amount) => new() { ID = id, Name = name, Amount = amount };

        [Test]
        public async Task GetCraftProfitAsync_PicksCheaperOfBuyOrCraft()
        {
            // 成品 100 = 2×中間素材 200 + 1×素材 301，一次產 2 個
            // 中間素材 200 市價 50，自己做 = 3×素材 300(5) = 15 → 選 craft
            // 素材 301 市價 NQ 40 / HQ 30 → 取 30；素材 302 沒人賣 → unpriced
            var recipes = new Dictionary<int, XivapiRecipeResultDto>
            {
                [100] = new() { Name = "Product", AmountResult = 2, Ingredients = { Ing(200, "Mid", 2), Ing(301, "Raw B", 1), Ing(302, "Untradeable", 1) } },
                [200] = new() { Name = "Mid", AmountResult = 1, Ingredients = { Ing(300, "Raw A", 3) } },
            };
            var markets = new Dictionary<int, UniversalisMarketDto>
            {
                [100] = new() { MinPriceHQ = 100, SalesPerDay = 4 },
                [200] = new() { MinPriceNQ = 50 },
                [300] = new() { MinPriceNQ = 5 },
                [301] = new() { MinPriceNQ = 40, MinPriceHQ = 30 },
            };

            var universalis = new FakeUniversalis(markets);
            var result = await new CraftProfitService(new FakeXivapi(recipes), universalis).GetCraftProfitAsync("Mana", 100);

            Assert.AreEqual(1, universalis.BatchCalls); // 整棵樹只查一次價

            Assert.IsNotNull(result);
            var mid = result!.Materials.Single(m => m.ItemId == 200);
            Assert.AreEqual("craft", mid.Decision);
            Assert.AreEqual(30, mid.TotalCost); // 2 × 15
            Assert.AreEqual(30, result.Materials.Single(m => m.ItemId == 301).BuyUnitPrice);
            Assert.AreEqual("unpriced", result.Materials.Single(m => m.ItemId == 302).Decision);
            Assert.AreEqual(new[] { "Untradeable" }, result.UnpricedItems);
            Assert.IsTrue(result.IsPartial);
            Assert.IsNotEmpty(result.Warnings);
            Assert.IsNull(result.CraftCostPerUnit);
            Assert.AreEqual(100, result.SellPricePerUnit);
            Assert.IsNull(result.ProfitPerUnit);
            Assert.IsNull(result.ProfitMargin);

            markets[302] = new() { MinPriceNQ = 10 };
            var complete = await new CraftProfitService(new FakeXivapi(recipes), universalis).GetCraftProfitAsync("Mana", 100);
            Assert.IsFalse(complete!.IsPartial);
            Assert.AreEqual(35, complete.CraftCostPerUnit);
            Assert.AreEqual(65, complete.ProfitPerUnit);
            Assert.AreEqual(0.65, complete.ProfitMargin);
        }

        [Test]
        public async Task GetCraftProfitAsync_NoRecipe_ReturnsNull()
        {
            var service = new CraftProfitService(new FakeXivapi(new()), new FakeUniversalis(new()));
            Assert.IsNull(await service.GetCraftProfitAsync("Mana", 5));
        }

        [Test]
        public async Task GetCraftProfitAsync_FailedRecipeLookup_IsReportedNotHidden()
        {
            // 成品 100 = 素材 200 + 素材 300；素材 200 的配方查詢失敗，素材 300 只是沒有配方
            var recipes = new Dictionary<int, XivapiRecipeResultDto>
            {
                [100] = new() { Name = "Product", AmountResult = 1, Ingredients = { Ing(200, "Flaky", 1), Ing(300, "Raw", 1) } },
            };
            var markets = new Dictionary<int, UniversalisMarketDto> { [200] = new() { MinPriceNQ = 10 }, [300] = new() { MinPriceNQ = 5 } };

            var result = await new CraftProfitService(new FakeXivapi(recipes, 200), new FakeUniversalis(markets)).GetCraftProfitAsync("Mana", 100);

            Assert.AreEqual(new[] { "Flaky" }, result!.FailedRecipeLookups);
            Assert.AreEqual(15, result.CraftCostPerUnit); // 失敗的素材仍以市價計入
        }

        [Test]
        public async Task GetCraftProfitAsync_DoesNotChooseUnknownCostOverKnownPurchase()
        {
            var recipes = new Dictionary<int, XivapiRecipeResultDto>
            {
                [100] = new() { Ingredients = { Ing(200, "Mid", 1) } },
                [200] = new() { Ingredients = { Ing(300, "Unknown", 1) } }
            };
            var market = new FakeUniversalis(new() { [100] = new() { MinPriceHQ = 100 }, [200] = new() { MinPriceNQ = 80 } });
            var result = await new CraftProfitService(new FakeXivapi(recipes), market).GetCraftProfitAsync("Mana", 100);

            Assert.IsTrue(result!.IsPartial);
            Assert.AreEqual("buy", result.Materials.Single().Decision);
            Assert.AreEqual(20, result.ProfitPerUnit);
        }

        [Test]
        public void GetCraftProfitAsync_RootLookupFails_Throws()
        {
            var service = new CraftProfitService(new FakeXivapi(new(), 100), new FakeUniversalis(new()));
            Assert.ThrowsAsync<UpstreamException>(() => service.GetCraftProfitAsync("Mana", 100));
        }
    }
}
