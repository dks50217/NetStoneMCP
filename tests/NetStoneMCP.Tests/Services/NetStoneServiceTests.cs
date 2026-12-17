using NetStone;
using NetStoneMCP.Services;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services;

public class NetStoneServiceTests
{
    [Test]
    public void Initialization_IsLazySharedAndRetriedAfterFailure()
    {
        var attempts = 0;
        var pending = new TaskCompletionSource<LodestoneClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new NetStoneService(() =>
        {
            attempts++;
            return pending.Task;
        });
        Assert.AreEqual(0, attempts);

        using var cts = new CancellationTokenSource();
        var cancelled = service.GetCharacterId("name", "world", cts.Token);
        var other = service.GetFCInformation("fc", "world");
        Assert.AreEqual(1, attempts);
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => cancelled);
        Assert.IsFalse(other.IsCompleted);

        pending.SetException(new HttpRequestException("offline"));
        var error = Assert.ThrowsAsync<UpstreamException>(() => other);
        StringAssert.Contains("Lodestone", error!.Message);
        Assert.ThrowsAsync<UpstreamException>(() => service.GetCharacterMount("1"));
        Assert.AreEqual(2, attempts);
    }

    [Test]
    public void CancelledRequest_DoesNotStartInitialization()
    {
        var service = new NetStoneService(() => throw new AssertionException("unexpected initialization"));
        Assert.CatchAsync<OperationCanceledException>(() => service.GetCharacterInfo("1", new CancellationToken(true)));
    }
}
