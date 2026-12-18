using Microsoft.Extensions.DependencyInjection;
using Moq;
using NetStoneMCP.Model;
using NetStoneMCP.Services;

namespace NetStoneMCP.Tests.Helpers;

internal static class StructuredOutputFixture
{
    public static void Register(IServiceCollection services)
    {
        var common = new Mock<ICommonService>();
        common.Setup(s => s.GetFFXIVTraditionalChineseLockServerStatus(It.IsAny<CancellationToken>()))
            .ReturnsAsync("test status");
        common.Setup(s => s.GetDataCenter(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DataCenterDto { DatacenterId = 1, DatacenterName = "Elemental" }]);
        common.Setup(s => s.GetWorlds(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new WorldDto { id = 2, name = "Tonberry", datacenter_id = 1, datacenter_name = "Elemental" }]);
        services.AddSingleton(common.Object);

        var housing = new Mock<IPaissaHouseService>();
        housing.Setup(s => s.GetHouseList(2, It.IsAny<CancellationToken>())).ReturnsAsync(
            [new PaissaHouseDto { Area = "1-2", Type = "FC", Size = "S", Price = "3000000", LottoEntries = 3 }]);
        services.AddSingleton(housing.Object);

        var post = new LodeStoneNewsItem { Id = "42", Title = "公告", Desc = "Details" };
        var news = new Mock<ILodeStoneNewsService>();
        news.Setup(s => s.GetTopics(It.IsAny<CancellationToken>())).ReturnsAsync([post]);
        news.Setup(s => s.GetPost("42", It.IsAny<CancellationToken>())).ReturnsAsync(post);
        news.Setup(s => s.GetCurrentMaintenances(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LodeStoneNewsMaintenance { Game = [post] });
        services.AddSingleton(news.Object);

        var versions = new Mock<IThaliakService>();
        versions.Setup(s => s.GetLatestVersionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new LatestVersionDto("game", "1.0")]);
        services.AddSingleton(versions.Object);
        var patches = new Mock<ICustomService>();
        patches.Setup(s => s.GetGithubLastReleaseAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GithubReleaseDto { TagName = "v1.0" });
        services.AddSingleton(patches.Object);

        var items = new Mock<IXIVAPIService>();
        items.Setup(s => s.GetItemIdByNameAsync("Potion", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new XivapiResult { RowId = 12, Fields = new() { Name = "Potion" } }]);
        items.Setup(s => s.GetRecipesByItemIdAsync(12, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new XivapiRecipeResultDto
            {
                ItemResultTargetID = 12, Name = "Potion", Ingredients = [new() { ID = 5, Name = "Water", Amount = 1 }]
            }]);
        services.AddSingleton(items.Object);

        var store = new Mock<IStoreService>();
        store.Setup(s => s.GetStoreCategories(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new StoreCategory { id = 1, name = "Mounts" }]);
        var products = new StoreProductDto
        {
            products = [new() { Name = "Chocobo", PriceText = "$1" }],
            meta = new() { nextOffset = 1 }
        };
        store.Setup(s => s.GetStoreNewItem(10, It.IsAny<CancellationToken>())).ReturnsAsync(products);
        store.Setup(s => s.GetStoreOnSaleItem(10, It.IsAny<CancellationToken>())).ReturnsAsync(products);
        store.Setup(s => s.GetStoreProduct("Mounts", 10, It.IsAny<CancellationToken>())).ReturnsAsync(products);
        services.AddSingleton(store.Object);
    }
}
