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
}
