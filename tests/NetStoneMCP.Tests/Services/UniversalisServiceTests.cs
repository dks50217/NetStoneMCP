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

        private static (UniversalisService service, FakeHttpMessageHandler handler) CreateRouted(
            System.Func<string, string> bodyForUrl, ToolCache? cache = null)
        {
            var handler = new FakeHttpMessageHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(bodyForUrl(req.RequestUri!.ToString()), Encoding.UTF8, "application/json")
            });
            return (new UniversalisService(new HttpClient(handler), new NullLogger<UniversalisService>(), cache), handler);
        }

        [Test]
        public async Task CachedMarkets_SeparateScopeAndListingDepthAndFetchOnlyMissingItems()
        {
            using var cache = new ToolCache();
            var urls = new List<string>();
            var (service, handler) = CreateRouted(url =>
            {
                urls.Add(url);
                return url.Contains("/2?") ? """{"itemID":2}""" : """{"itemID":1}""";
            }, cache);
            await service.GetMarketAsync("Mana", 1);
            await service.GetMarketsAsync("Mana", [1]);
            await service.GetMarketsAsync("Mana", [1], listings: 20);
            await service.GetMarketsAsync("Gaia", [1]);
            var rows = await service.GetMarketsAsync(" mana ", [1, 2, 1]);
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual(5, handler.CallCount);
            StringAssert.Contains("/mana/2?listings=0", urls.Last());
            await service.GetMarketsAsync("Mana", [2, 1]);
            Assert.AreEqual(5, handler.CallCount);
        }

        [Test]
        public async Task InvalidBatch_DoesNotPublishEarlierRows()
        {
            using var cache = new ToolCache();
            var (service, handler) = CreateRouted(url => url.Contains("/1,2?")
                ? """{"items":{"1":{"itemID":1},"2":{"itemID":99}}}"""
                : """{"itemID":1}""", cache);
            Assert.ThrowsAsync<UpstreamException>(() => service.GetMarketsAsync("Mana", [1, 2]));
            await service.GetMarketsAsync("Mana", [1]);
            Assert.AreEqual(2, handler.CallCount);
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
        public async Task GetArbitrageAsync_MissingItemsAreSeparateFromUnprofitableItems()
        {
            var (service, _) = CreateRouted(url => url.EndsWith("/worlds") ? """[{"id":1,"name":"Home"}]"""
                : url.EndsWith("/data-centers") ? """[{"name":"DC","worlds":[1]}]"""
                : url.Contains("/aggregated/") ? """{"results":[{"itemId":100,"nq":{"averageSalePrice":{"world":{"price":20}}}},{"itemId":101}],"failedItems":[102]}"""
                : """{"items":{"100":{"itemID":100},"102":{"itemID":102}}}""");

            var report = await service.GetArbitrageAsync("Home", [100, 101, 102]);
            Assert.IsEmpty(report!.Result);
            Assert.IsTrue(report.IsPartial);
            Assert.IsNotEmpty(report.Warnings);
            CollectionAssert.AreEqual(new[] { 101, 102 }, report.MissingItemIds);
        }

        [Test]
        public void GetArbitrageAsync_NoHomePriceDoesNotMeanNoProfit()
        {
            var (service, _) = CreateRouted(url => url.EndsWith("/worlds") ? """[{"id":1,"name":"Home"}]"""
                : url.EndsWith("/data-centers") ? """[{"name":"DC","worlds":[1]}]"""
                : url.Contains("/aggregated/") ? """{"results":[{"itemId":100,"nq":{}}]}"""
                : """{"itemID":100,"listings":[]}""");

            var error = Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => service.GetArbitrageAsync("Home", [100]));
            StringAssert.Contains("no comparable market data", error!.Message);
        }

        [Test]
        public void GetArbitrageAsync_ListingFailureIsAnError()
        {
            var (service, _) = CreateRouted(url => url.EndsWith("/worlds") ? """[{"id":1,"name":"Home"}]"""
                : url.EndsWith("/data-centers") ? """[{"name":"DC","worlds":[1]}]"""
                : url.Contains("/aggregated/") ? """{"results":[{"itemId":100}]}"""
                : throw new HttpRequestException("offline"));

            Assert.ThrowsAsync<UpstreamException>(() => service.GetArbitrageAsync("Home", [100]));
        }

        [Test]
        public async Task GetArbitrageAsync_WalksProfitableListingsCappedByHomeSales()
        {
            const string worlds = """[ { "id": 1, "name": "Home" }, { "id": 2, "name": "Cheap" }, { "id": 3, "name": "Pricey" } ]""";
            const string dataCenters = """[ { "name": "Other", "worlds": [9] }, { "name": "Test", "worlds": [1, 2, 3] } ]""";
            const string aggregated = """
                { "results": [
                  { "itemId": 100,
                    "nq": { "averageSalePrice": { "world": { "price": 200 } }, "dailySaleVelocity": { "world": { "quantity": 3 } } },
                    "hq": { "averageSalePrice": { "world": { "price": 400 } } } },
                  { "itemId": 102,
                    "nq": { "recentPurchase": { "world": { "price": 100 } }, "dailySaleVelocity": { "world": { "quantity": 10 } } } },
                  { "itemId": 103,
                    "nq": { "averageSalePrice": { "world": { "price": 5000 } } } }
                ], "failedItems": [] }
                """;
            const string listings = """
                { "items": {
                  "100": { "itemID": 100, "listings": [
                    { "pricePerUnit": 10, "quantity": 99, "hq": false, "worldName": "Home" },
                    { "pricePerUnit": 50, "quantity": 1, "hq": false, "worldName": "Cheap" },
                    { "pricePerUnit": 100, "quantity": 5, "hq": false, "worldName": "Pricey" },
                    { "pricePerUnit": 195, "quantity": 9, "hq": false, "worldName": "Pricey" },
                    { "pricePerUnit": 500, "quantity": 1, "hq": true, "worldName": "Cheap" } ] },
                  "102": { "itemID": 102, "listings": [ { "pricePerUnit": 10, "quantity": 2, "hq": false, "worldName": "Cheap" } ] },
                  "103": { "itemID": 103, "listings": [ { "pricePerUnit": 10, "quantity": 5, "hq": false, "worldName": "Cheap" } ] }
                } }
                """;
            var urls = new List<string>();
            using var cache = new ToolCache();
            var (service, handler) = CreateRouted(url =>
            {
                urls.Add(url);
                return url.EndsWith("/worlds") ? worlds : url.EndsWith("/data-centers") ? dataCenters : url.Contains("/aggregated/") ? aggregated : listings;
            }, cache);

            var report = await service.GetArbitrageAsync("home", new[] { 100, 102, 103 });
            Assert.IsFalse(report!.IsPartial);
            var result = report.Result;

            // 世界清單、資料中心清單、aggregated、資料中心掛單各 1 次
            Assert.AreEqual(4, handler.CallCount);
            StringAssert.Contains("/Test/100,102,103?listings=20", urls.Single(u => !u.EndsWith("/worlds") && !u.EndsWith("/data-centers") && !u.Contains("/aggregated/")));
            Assert.IsNotNull(result);
            // 100 NQ：賣價 200×0.95=190；自己伺服器的掛單、190 以上的掛單不算
            //   每日賣 3 個：Cheap 1 個賺 140 + Pricey 2 個各賺 90 = 320
            // 102 NQ：沒有成交均價改用最近成交 100 → 95；每日能賣 10 個但只掛 2 個 → 2×85 = 170
            // 103 NQ：每個賺 4740 但沒有成交量 → 0，排最後
            // 100 HQ：最便宜 500 > 400×0.95 → 排除
            Assert.AreEqual(new[] { 100, 102, 103 }, result!.Select(r => r.ItemId).ToArray());
            Assert.AreEqual(320, result[0].ExpectedDailyProfit);
            Assert.AreEqual(140, result[0].ProfitPerUnit);
            Assert.AreEqual("Cheap", result[0].BuyWorld);
            Assert.AreEqual(6, result[0].ProfitableUnitsListed);
            Assert.AreEqual(170, result[1].ExpectedDailyProfit);
            Assert.AreEqual(2, result[1].ProfitableUnitsListed);
            Assert.AreEqual(0, result[2].ExpectedDailyProfit);
            Assert.AreEqual(4740, result[2].ProfitPerUnit);

            result[0].Name = "caller-specific name";
            var repeat = await service.GetArbitrageAsync("Home", [100, 102, 103], top: 1);
            Assert.IsNull(repeat!.Result.Single().Name);
            Assert.IsNull(await service.GetArbitrageAsync("Nowhere", new[] { 100 }));
            Assert.AreEqual(4, handler.CallCount);
        }
    }
}
