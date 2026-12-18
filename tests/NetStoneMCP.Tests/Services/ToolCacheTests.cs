using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NetStoneMCP.Services;
using NetStoneMCP.Tests.Helpers;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services;

public class ToolCacheTests
{
    private sealed class BlockedApi(string body = """{"itemID":42}""") : HttpMessageHandler
    {
        public int Calls;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            try { await Release.Task.WaitAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    [Test]
    public async Task TwentyCallers_CancellingTheInitiatorKeepsOneSharedRequestAlive()
    {
        using var cache = new ToolCache();
        var handler = new BlockedApi();
        using var http = new HttpClient(handler);
        UniversalisService Client() => new(http, NullLogger<UniversalisService>.Instance, cache);
        using var cts = new CancellationTokenSource();
        var first = Client().GetMarketAsync(" Mana ", 42, cts.Token);
        var others = Enumerable.Range(0, 19).Select(_ => Client().GetMarketAsync("mana", 42)).ToList();
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => first);
        Assert.IsFalse(handler.Cancelled.Task.IsCompleted);
        handler.Release.SetResult();
        var results = await Task.WhenAll(others).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(results.All(r => r?.ItemId == 42));
        Assert.AreEqual(42, (await Client().GetMarketAsync("Mana", 42))!.ItemId);
        Assert.AreEqual(1, handler.Calls);
    }

    [Test]
    public async Task EquivalentBatches_ShareOneRequestAndPopulateIndividualEntries()
    {
        using var cache = new ToolCache();
        var handler = new BlockedApi("""{"items":{"1":{"itemID":1},"2":{"itemID":2}}}""");
        using var http = new HttpClient(handler);
        var service = new UniversalisService(http, NullLogger<UniversalisService>.Instance, cache);
        var first = service.GetMarketsAsync("Mana", [2, 1]);
        var second = service.GetMarketsAsync("mana", [1, 2]);
        handler.Release.SetResult();
        Assert.AreEqual(2, (await first).Count);
        Assert.AreEqual(2, (await second).Count);
        Assert.AreEqual(2, (await service.GetMarketsAsync("Mana", [2]))[2].ItemId);
        Assert.AreEqual(1, handler.Calls);
    }

    [Test]
    public async Task LastWaiterLeaving_CancelsUpstreamAndNextLookupCanRetry()
    {
        using var cache = new ToolCache();
        var handler = new BlockedApi();
        using var http = new HttpClient(handler);
        var service = new UniversalisService(http, NullLogger<UniversalisService>.Instance, cache);
        using var cts = new CancellationTokenSource();
        var first = service.GetMarketAsync("Mana", 42, cts.Token);
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => first);
        await handler.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        handler.Release.SetResult();
        Assert.AreEqual(42, (await service.GetMarketAsync("Mana", 42))!.ItemId);
        Assert.AreEqual(2, handler.Calls);
    }

    [TestCase(0, 60)]
    [TestCase(100, 0)]
    public async Task DisabledCacheOrZeroLifetime_DoesNotReuseCompletedResults(int maxEntries, int seconds)
    {
        using var cache = new ToolCache(new() { MaxEntries = maxEntries, MarketSeconds = seconds });
        var handler = new FakeHttpMessageHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent("""{"itemID":42}""") });
        using var http = new HttpClient(handler);
        var service = new UniversalisService(http, NullLogger<UniversalisService>.Instance, cache);
        await service.GetMarketAsync("Mana", 42);
        await service.GetMarketAsync("Mana", 42);
        Assert.AreEqual(2, handler.CallCount);
    }

    [Test]
    public async Task ExpiredMarketValue_IsFetchedAgain()
    {
        using var cache = new ToolCache(new() { MarketSeconds = 1 });
        var handler = new FakeHttpMessageHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent("""{"itemID":42}""") });
        using var http = new HttpClient(handler);
        var service = new UniversalisService(http, NullLogger<UniversalisService>.Instance, cache);
        await service.GetMarketAsync("Mana", 42);
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        await service.GetMarketAsync("Mana", 42);
        Assert.AreEqual(2, handler.CallCount);
    }

    [Test]
    public async Task CapacityBound_PreventsRetainingBothEntries()
    {
        using var cache = new ToolCache(new() { MaxEntries = 1 });
        var handler = new FakeHttpMessageHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent("""{"itemID":42}""") });
        using var http = new HttpClient(handler);
        var service = new UniversalisService(http, NullLogger<UniversalisService>.Instance, cache);
        await service.GetMarketAsync("Mana", 42);
        await service.GetMarketAsync("Gaia", 42);
        await service.GetMarketAsync("Mana", 42);
        await service.GetMarketAsync("Gaia", 42);
        Assert.GreaterOrEqual(handler.CallCount, 3);
    }
}
