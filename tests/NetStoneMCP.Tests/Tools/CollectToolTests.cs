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
        // 名稱留空時 FFXIV Collect 回傳整份清單：工具只能回總數，有名稱時最多 MaxResults 筆
        [TestCase("", 0)]
        [TestCase("  ", 0)]
        [TestCase("a", CollectTool.MaxResults)]
        public async Task SearchCollectable_CapsResults_AndReportsTotal(string name, int expectedResults)
        {
            var items = Enumerable.Range(1, 356).Select(i => new CollectItemDto { Name = $"Mount {i}" }).ToList();
            var service = new Mock<IFFXIVCollectService>();
            service.Setup(s => s.SearchCollectablesAsync("mounts", name, It.IsAny<CancellationToken>()))
                .ReturnsAsync((IEnumerable<CollectItemDto>)items);

            var page = await new CollectTool(service.Object).SearchCollectable("mounts", name);

            Assert.AreEqual(356, page!.Total);
            Assert.AreEqual(expectedResults, page.Results.Count());
        }
    }
}
