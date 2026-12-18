using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using NetStoneMCP.Tools;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Tools
{
    public class CollectToolTests
    {
        // 保留舊版預設行為，空白名稱只回總數，具名查詢預設回前 20 筆。
        [TestCase("", 0)]
        [TestCase("  ", 0)]
        [TestCase("a", 20)]
        public async Task SearchCollectable_CapsResults_AndReportsTotal(string name, int expectedResults)
        {
            var items = Enumerable.Range(1, 356).Select(i => new CollectItemDto { Name = $"Mount {i}" }).ToList();
            var service = new Mock<IFFXIVCollectService>();
            service.Setup(s => s.SearchCollectablesAsync("mounts", name.Trim(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IEnumerable<CollectItemDto>)items);

            var page = await new CollectTool(service.Object, Moq.Mock.Of<IXIVAPIService>()).SearchCollectable("mounts", name);

            Assert.AreEqual(356, page!.Total);
            Assert.AreEqual(expectedResults, page.Results.Count());
            Assert.AreEqual(expectedResults > 0, page.HasMore);
            Assert.AreEqual(expectedResults > 0 ? 20 : (int?)null, page.NextOffset);
        }

        [TestCase(0, 50, 50, 50)]
        [TestCase(20, 20, 20, 40)]
        [TestCase(49, 2, 2, null)]
        [TestCase(50, 20, 1, null)]
        [TestCase(51, 20, 0, null)]
        [TestCase(int.MaxValue, 20, 0, null)]
        public async Task Collectables_FilterBeforePagingAllNames(int offset, int limit, int size, int? next)
        {
            var items = Enumerable.Range(1, 102).Select(id => new CollectItemDto
            {
                Id = id, Name = $"Mount {id}", Patch = id % 2 == 0 ? "4.45" : "4.4"
            });
            var service = new Mock<IFFXIVCollectService>();
            service.Setup(s => s.SearchCollectablesAsync("mounts", "", It.IsAny<CancellationToken>())).ReturnsAsync(items);

            var page = await new CollectTool(service.Object, Moq.Mock.Of<IXIVAPIService>()).SearchCollectable(
                "mounts", offset: offset, limit: limit, patch: "4.45", countOnly: false);

            Assert.AreEqual(51, page!.Total);
            Assert.AreEqual(size, page.Results.Count);
            if (size > 0) Assert.AreEqual((offset + 1) * 2, page.Results[0].Id);
            Assert.AreEqual(next, page.NextOffset);
            Assert.AreEqual(next.HasValue, page.HasMore);
        }

        [Test]
        public async Task SearchCollectable_ChineseName_MatchesUnlockItemName()
        {
            var service = new Mock<IFFXIVCollectService>();
            service.Setup(s => s.SearchCollectablesAsync("mounts", "", It.IsAny<System.Threading.CancellationToken>()))
                .ReturnsAsync(new List<CollectItemDto>
                {
                    new() { Id = 1, Name = "Fat Cat", ItemId = 100 },
                    new() { Id = 2, Name = "Fatter Cat", ItemId = 23983 },
                    new() { Id = 3, Name = "No Item" },
                });
            var xivapi = new Mock<IXIVAPIService>();
            xivapi.Setup(x => x.GetChineseNamesAsync(It.IsAny<System.Threading.CancellationToken>()))
                .ReturnsAsync(new Dictionary<int, string> { [100] = "肥貓角笛", [23983] = "貓大胖角笛" });

            var page = await new CollectTool(service.Object, xivapi.Object).SearchCollectable("坐騎", "貓大胖");

            Assert.AreEqual(1, page!.Total);
            Assert.AreEqual("Fatter Cat", page.Results!.Single().Name);
            Assert.AreEqual("貓大胖角笛", page.Results!.Single().NameZh);
        }

        [Test]
        public async Task Achievements_CombineFiltersAndPageWithoutChangingCachedResults()
        {
            var items = new[]
            {
                new CollectAchievementDto { Id = 1, Patch = "7.0" },
                new CollectAchievementDto { Id = 2, Patch = "7.0", Category = new() { Name = "Battle" } },
                new CollectAchievementDto { Id = 3, Patch = "7.1", Category = new() { Name = "Battle" } },
                new CollectAchievementDto { Id = 4, Patch = "7.0", Category = new() { Name = "Battle" } },
                new CollectAchievementDto { Id = 5, Patch = "7.0", Category = new() { Name = "Battlecraft" } }
            };
            var service = new Mock<IFFXIVCollectService>();
            service.Setup(s => s.SearchAchievementsAsync("", It.IsAny<CancellationToken>())).ReturnsAsync(items);
            var tool = new CollectTool(service.Object, Moq.Mock.Of<IXIVAPIService>());

            var page = await tool.GetAchievement(offset: 1, limit: 1, category: " battle ", patch: "7.0", countOnly: false);
            Assert.AreEqual(2, page!.Total);
            Assert.AreEqual(4, page.Results.Single().Id);
            Assert.IsFalse(page.HasMore);
            Assert.IsNull(page.NextOffset);

            var count = await tool.GetAchievement();
            Assert.AreEqual(5, count!.Total);
            Assert.IsEmpty(count.Results);
            Assert.IsFalse(count.HasMore);

            var empty = await tool.GetAchievement(category: "unknown", countOnly: false);
            Assert.AreEqual(0, empty!.Total);
            Assert.IsEmpty(empty.Results);
            Assert.IsNull(empty.NextOffset);
        }
    }
}
