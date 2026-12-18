using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using NetStoneMCP.Tools;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Tools
{
    public class MarketToolTests
    {
        private static CraftProfitDto Potion() => new()
        {
            ItemId = 4552, Name = "Hi-Potion",
            Materials = { new CraftNodeDto { ItemId = 5, Name = "Distilled Water", Materials = { new CraftNodeDto { ItemId = 99, Name = "Not In Table" } } } },
        };

        private static MarketTool Tool(string input)
        {
            var resolution = new ItemResolution();
            resolution.Resolved[input] = new ItemInformationDto { ItemId = 4552, Name = input };
            var xivapi = new Mock<IXIVAPIService>();
            xivapi.Setup(x => x.ResolveItemsAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(resolution);
            xivapi.Setup(x => x.GetChineseNamesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<int, string> { [4552] = "高級治療劑", [5] = "蒸餾水" });
            var craft = new Mock<ICraftProfitService>();
            craft.Setup(c => c.GetCraftProfitAsync("Gaia", 4552, It.IsAny<CancellationToken>())).ReturnsAsync(Potion());
            return new MarketTool(Mock.Of<IUniversalisService>(), craft.Object, xivapi.Object);
        }

        [Test]
        public async Task GetCraftProfit_ChineseInput_ReturnsChineseNames()
        {
            var result = (await Tool("高級治療劑").GetCraftProfit("Gaia", "高級治療劑"))!;

            Assert.AreEqual("高級治療劑", result.Name);
            Assert.AreEqual("蒸餾水", result.Materials[0].Name);
            Assert.AreEqual("Not In Table", result.Materials[0].Materials[0].Name);  // 對照表沒有的保留英文
        }

        [Test]
        public async Task GetCraftProfit_EnglishInput_KeepsEnglishNames()
        {
            var result = (await Tool("Hi-Potion").GetCraftProfit("Gaia", "Hi-Potion"))!;

            Assert.AreEqual("Hi-Potion", result.Name);
            Assert.AreEqual("Distilled Water", result.Materials[0].Name);
        }
    }
}
