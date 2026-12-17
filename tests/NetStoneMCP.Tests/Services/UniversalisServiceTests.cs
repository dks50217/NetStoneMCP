using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NetStoneMCP.Services;
using NetStoneMCP.Tests.Helpers;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services
{
    public class UniversalisServiceTests
    {
        private static UniversalisService CreateService(HttpStatusCode status, string body) =>
            new(new HttpClient(new FakeHttpMessageHandler(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            })), new NullLogger<UniversalisService>());

        [Test]
        public async Task GetMarketAsync_MapsPricesListingsAndSales()
        {
            const string json = """
                {
                  "itemID": 4551, "dcName": "Mana", "lastUploadTime": 1797155105254,
                  "minPriceNQ": 1, "minPriceHQ": 6, "averagePriceNQ": 10.4, "averagePriceHQ": 167.9,
                  "regularSaleVelocity": 13.5, "currentAveragePrice": 4103674,
                  "listings": [ { "pricePerUnit": 1, "quantity": 2, "hq": false, "worldName": "Ixion", "retainerName": "Haloo" } ],
                  "recentHistory": [ { "pricePerUnit": 12, "quantity": 12, "hq": true, "worldName": "Chocobo", "timestamp": 1796933728 } ]
                }
                """;

            var result = await CreateService(HttpStatusCode.OK, json).GetMarketAsync(" Mana ", 4551);

            Assert.IsNotNull(result);
            Assert.AreEqual("Mana", result!.DcName);
            Assert.AreEqual(6, result.MinPriceHQ);
            Assert.AreEqual(167.9, result.AverageSoldPriceHQ);
            Assert.AreEqual("Ixion", result.CheapestListings[0].WorldName);
            Assert.IsTrue(result.RecentSales[0].Hq);
            Assert.AreEqual(1796933728, result.RecentSales[0].SoldAt.ToUnixTimeSeconds());
        }

        [Test]
        public async Task GetMarketAsync_UnknownWorld_ReturnsNull()
        {
            var result = await CreateService(HttpStatusCode.NotFound, "").GetMarketAsync("NotAWorld", 4551);

            Assert.IsNull(result);
        }

        private static (UniversalisService service, FakeHttpMessageHandler handler) CreateRouted(System.Func<string, string> bodyForUrl)
        {
            var handler = new FakeHttpMessageHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(bodyForUrl(req.RequestUri!.ToString()), Encoding.UTF8, "application/json")
            });
            return (new UniversalisService(new HttpClient(handler), new NullLogger<UniversalisService>()), handler);
        }

        [Test]
        public async Task GetMarketsAsync_HandlesMultiAndSingleItemResponseShapes()
        {
            var (multi, multiHandler) = CreateRouted(_ => """
                { "itemIDs": [1, 2], "items": { "1": { "itemID": 1, "minPriceNQ": 10 }, "2": { "itemID": 2, "minPriceHQ": 20 } }, "unresolvedItems": [3] }
                """);
            var result = await multi.GetMarketsAsync("Mana", new[] { 1, 2, 3 });
            Assert.AreEqual(1, multiHandler.CallCount);
            Assert.AreEqual(10, result[1].MinPriceNQ);
            Assert.AreEqual(20, result[2].MinPriceHQ);
            Assert.IsFalse(result.ContainsKey(3));

            // 只查一個物品時 Universalis 回單一物品格式
            var (single, _) = CreateRouted(_ => """{ "itemID": 5, "minPriceNQ": 7 }""");
            Assert.AreEqual(7, (await single.GetMarketsAsync("Mana", new[] { 5 }))[5].MinPriceNQ);
        }

        [Test]
        public async Task GetArbitrageAsync_BuysElsewhereSellsHomeAfterTax()
        {
            const string worlds = """[ { "id": 1, "name": "Home" }, { "id": 2, "name": "Cheap" } ]""";
            const string aggregated = """
                { "results": [
                  { "itemId": 100,
                    "nq": { "minListing": { "dc": { "price": 50, "worldId": 2 } }, "averageSalePrice": { "world": { "price": 200 } }, "dailySaleVelocity": { "world": { "quantity": 3 } } },
                    "hq": { "minListing": { "dc": { "price": 500, "worldId": 2 } }, "averageSalePrice": { "world": { "price": 400 } } } },
                  { "itemId": 101,
                    "nq": { "minListing": { "dc": { "price": 10, "worldId": 1 } }, "averageSalePrice": { "world": { "price": 999 } } } },
                  { "itemId": 102,
                    "nq": { "minListing": { "dc": { "price": 10, "worldId": 2 } }, "recentPurchase": { "world": { "price": 100 } }, "dailySaleVelocity": { "world": { "quantity": 10 } } } },
                  { "itemId": 103,
                    "nq": { "minListing": { "dc": { "price": 10, "worldId": 2 } }, "averageSalePrice": { "world": { "price": 5000 } } } }
                ], "failedItems": [] }
                """;
            var (service, handler) = CreateRouted(url => url.EndsWith("/worlds") ? worlds : aggregated);

            var result = await service.GetArbitrageAsync("home", new[] { 100, 101, 102, 103 });

            Assert.AreEqual(2, handler.CallCount); // 世界清單 + 一次 aggregated
            Assert.IsNotNull(result);
            // 102 NQ 沒成交均價改用最近成交：(100×0.95−10)=85/個 × 10/天 = 850/天
            // 100 NQ: (200×0.95−50)=140/個 × 3/天 = 420/天
            // 103 價差最大 (4740/個) 但沒有成交量 → 排最後
            // 100 HQ 賠錢、101 最低價就在自己伺服器 → 都排除
            Assert.AreEqual(new[] { 102, 100, 103 }, result!.Select(r => r.ItemId).ToArray());
            Assert.AreEqual(85, result[0].ProfitPerUnit);
            Assert.AreEqual(850, result[0].ExpectedDailyProfit);
            Assert.AreEqual(140, result[1].ProfitPerUnit);
            Assert.AreEqual("Cheap", result[1].BuyWorld);
            Assert.AreEqual(3, result[1].HomeSalesPerDay);
            Assert.AreEqual(4740, result[2].ProfitPerUnit);

            Assert.IsNull(await service.GetArbitrageAsync("Nowhere", new[] { 100 }));
        }
    }
}
