using Microsoft.Extensions.Caching.Memory;
using ModelContextProtocol;
using Moq;
using NetStone.Model.Parseables.FreeCompany.Members;
using NetStoneMCP.Services;
using NetStoneMCP.Tests.Helpers;
using NetStoneMCP.Tools;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Tools;

public class FreeCompanyToolTests
{
    private const string First = "<div><a href='/character/1/'>First Member</a><i>Captain</i><b>Recruit</b></div>";
    private const string Second = "<div><a href='/character/2/'>Tataru Taru</a><i>Lieutenant</i><b>Leader</b></div>";

    private static Mock<INetStoneService> SetUpCompany()
    {
        var service = new Mock<INetStoneService>();
        service.Setup(s => s.GetFCInformation("FC", "World", It.IsAny<CancellationToken>())).ReturnsAsync(FreeCompanyFixture.Company());
        service.Setup(s => s.GetFCMembers("42", 1, It.IsAny<CancellationToken>())).ReturnsAsync(FreeCompanyFixture.Page(1, First));
        return service;
    }

    [TestCase(-1, 1)]
    [TestCase(0, 0)]
    [TestCase(0, 51)]
    public void InvalidPage_DoesNotStartCompanyLookup(int offset, int limit)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new Mock<INetStoneService>();
        var tool = new FreeCompanyTool(service.Object, cache);
        Assert.ThrowsAsync<McpException>(() => tool.GetFCMembers("FC", "World", offset, limit));
        service.VerifyNoOtherCalls();
    }

    [Test]
    public async Task FiltersApplyBeforePagingAndReuseTheWholeRoster()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = SetUpCompany();
        service.Setup(s => s.GetFCMembers("42", 2, It.IsAny<CancellationToken>())).ReturnsAsync(FreeCompanyFixture.Page(2, Second));
        var tool = new FreeCompanyTool(service.Object, cache);

        var page = await tool.GetFCMembers("FC", "World", limit: 1, memberName: " taru ", freeCompanyRank: "leader", rank: "LIEUTENANT");
        Assert.AreEqual(1, page!.Total);
        Assert.AreEqual("2", page.Results.Single().Id);
        Assert.IsFalse(page.HasMore);
        Assert.AreEqual(0, (await tool.GetFCMembers("FC", "World", memberName: "Taru", rank: "Captain"))!.Total);
        Assert.AreEqual(0, (await tool.GetFCMembers("FC", "World", freeCompanyRank: "Lead"))!.Total);
        Assert.AreEqual(0, (await tool.GetFCMembers("FC", "World", memberName: "missing"))!.Total);
        Assert.AreEqual(2, (await tool.GetFCMembers("FC", "World"))!.Total);
        service.Verify(s => s.GetFCMembers("42", It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Test]
    public async Task MissingSecondPage_ReportsErrorAndDoesNotCachePartialRoster()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = SetUpCompany();
        service.SetupSequence(s => s.GetFCMembers("42", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync((FreeCompanyMembers?)null)
            .ReturnsAsync(FreeCompanyFixture.Page(2, Second));
        var tool = new FreeCompanyTool(service.Object, cache);

        Assert.ThrowsAsync<UpstreamException>(() => tool.GetFCMembers("FC", "World"));
        Assert.AreEqual(2, (await tool.GetFCMembers("FC", "World"))!.Total);
        service.Verify(s => s.GetFCMembers("42", 1, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
