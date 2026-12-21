using NetStoneMCP.Security;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Security;

[TestFixture]
public class ApiKeyStoreTests
{
    private string _file = null!;

    [SetUp]
    public void SetUp() => _file = Path.Combine(Path.GetTempPath(), $"keys-{Guid.NewGuid():N}.json");

    [TearDown]
    public void TearDown() => File.Delete(_file);

    private void WriteKeys(string json, int secondsLater = 0)
    {
        File.WriteAllText(_file, json);
        // Make the change visible even on file systems with coarse timestamps.
        File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddSeconds(secondsLater));
    }

    [Test]
    public void FindName_MatchesOwnerAndFileKeys_IgnoresDisabled()
    {
        WriteKeys("""
            [
              { "name": "alice", "key": "a-key" },
              { "name": "bob", "key": "b-key", "enabled": false }, // trailing comma and comments are fine
            ]
            """);
        var store = new ApiKeyStore("owner-key", _file);

        Assert.That(store.FindName("owner-key"), Is.EqualTo(ApiKeyStore.OwnerName));
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));
        Assert.That(store.FindName("b-key"), Is.Null);
        Assert.That(store.FindName("nope"), Is.Null);
    }

    [Test]
    public void FindName_ReloadsWhenFileChanges()
    {
        WriteKeys("""[ { "name": "alice", "key": "a-key" } ]""");
        var store = new ApiKeyStore(null, _file);
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));

        WriteKeys("""[ { "name": "alice", "key": "a-key", "enabled": false }, { "name": "carol", "key": "c-key" } ]""", secondsLater: 5);

        Assert.That(store.FindName("a-key"), Is.Null);
        Assert.That(store.FindName("c-key"), Is.EqualTo("carol"));
    }

    [Test]
    public void FindName_BrokenFile_KeepsPreviousKeys()
    {
        WriteKeys("""[ { "name": "alice", "key": "a-key" } ]""");
        var store = new ApiKeyStore(null, _file);
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));

        WriteKeys("[ { \"name\": ", secondsLater: 5);

        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));
    }

    [Test]
    public void FindName_ExpiredKey_IsRejected()
    {
        var clock = new ManualClock(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        WriteKeys("""
            [
              { "name": "alice", "key": "a-key", "expires": "2027-01-31T00:00:00Z" },
              { "name": "bob", "key": "b-key", "expires": "2026-12-31T00:00:00Z" },
              { "name": "carol", "key": "c-key" }
            ]
            """);
        var store = new ApiKeyStore(null, _file, timeProvider: clock);

        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));
        Assert.That(store.FindName("b-key"), Is.Null);
        Assert.That(store.FindName("c-key"), Is.EqualTo("carol"));

        clock.Now = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.That(store.FindName("a-key"), Is.Null);
        Assert.That(store.FindName("c-key"), Is.EqualTo("carol"));
    }

    [Test]
    public void FindName_ReadDuringSave_RetriesEvenWhenTimestampAndSizeDontChange()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        WriteKeys("""[ { "name": "alice", "key": "a-key" } ]""");
        var store = new ApiKeyStore(null, _file, timeProvider: clock);
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"));

        // A save caught half-way, then finished within the same timestamp tick and at the same size.
        const string saved = """[ { "name": "alice", "key": "a-key", "enabled": false } ]""";
        var stamp = DateTime.UtcNow.AddSeconds(5);
        File.WriteAllText(_file, saved[..^1] + " ");
        File.SetLastWriteTimeUtc(_file, stamp);
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"), "broken read keeps the previous keys");

        File.WriteAllText(_file, saved);
        File.SetLastWriteTimeUtc(_file, stamp);
        Assert.That(store.FindName("a-key"), Is.EqualTo("alice"), "no retry before the delay");

        clock.Now += ApiKeyStore.RetryAfterFailedRead;
        Assert.That(store.FindName("a-key"), Is.Null, "revocation applies after the retry");
    }

    [Test]
    public void InvalidIdentityReload_IsAtomicAndRecoversOnCorrection()
    {
        WriteKeys("""[{"name":"alice","key":"a-key"}]""");
        var store = new ApiKeyStore("owner-key", _file);
        Assert.AreEqual("alice", store.FindName("a-key"));
        var stamp = 0;
        foreach (var invalid in new[]
        {
            """{"name":"  ","key":"new"}""",
            """{"name":" BOB ","key":"new"}""",
            """{"name":"OWNER","key":"new"}""",
            """{"name":"Internal","key":"new"}""",
            """{"name":"Access:alice","key":"new"}""",
            """{"name":"other","key":"b-key"}""",
            """{"name":"other","key":"owner-key"}""",
            "null"
        })
        {
            WriteKeys("""[{"name":"bob","key":"b-key"},""" + invalid + "]", ++stamp);
            Assert.AreEqual("alice", store.FindName("a-key"));
            Assert.IsNull(store.FindName("b-key"));
            Assert.IsNull(store.FindName("new"));
        }

        WriteKeys("""[{"name":"alice","key":"a-key","enabled":false},{"name":" alice ","key":"new"}]""", ++stamp);
        Assert.IsNull(store.FindName("a-key"));
        Assert.AreEqual("alice", store.FindName("new"));
    }

    [Test]
    public void FindName_MissingFile_OnlyOwnerKeyWorks()
    {
        var store = new ApiKeyStore("owner-key", _file);

        Assert.That(store.IsConfigured, Is.True);
        Assert.That(store.FindName("owner-key"), Is.EqualTo(ApiKeyStore.OwnerName));
        Assert.That(store.FindName("a-key"), Is.Null);
    }

    [Test]
    public void IsConfigured_FalseWithoutAnySource()
    {
        Assert.That(new ApiKeyStore(null, null).IsConfigured, Is.False);
        Assert.That(new ApiKeyStore("", " ").IsConfigured, Is.False);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
