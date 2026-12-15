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
    }
}
