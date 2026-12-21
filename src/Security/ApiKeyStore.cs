using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

/// <summary>
/// API keys for the external port: an optional single key (MCP_API_KEY, named "owner")
/// plus an optional JSON file (MCP_API_KEYS_FILE) that is re-read whenever it changes on disk.
/// File format: [ { "name": "alice", "key": "...", "enabled": true, "expires": "2027-03-31T00:00:00+08:00" } ]
/// </summary>
public sealed class ApiKeyStore
{
    public const string OwnerName = "owner";

    // After a failed read, try again this soon even if the file's timestamp and size look unchanged.
    public static readonly TimeSpan RetryAfterFailedRead = TimeSpan.FromSeconds(2);

    private sealed class Entry
    {
        public string Name { get; init; } = string.Empty;
        public string Key { get; init; } = string.Empty;
        public bool Enabled { get; init; } = true;
        public DateTimeOffset? Expires { get; init; }
    }

    private sealed record FileKey(string Name, byte[] Key, DateTimeOffset? Expires);

    // Timestamp alone can miss a change on file systems with coarse timestamps (SMB/NAS), so compare the size too.
    private sealed record FileState(DateTime WriteTime, long Length)
    {
        public static readonly FileState Missing = new(DateTime.MinValue, -1);
        public static readonly FileState NotLoaded = new(DateTime.MinValue, -2);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly (string Name, byte[] Key)? _ownerKey;
    private readonly string? _filePath;
    private readonly ILogger? _logger;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private FileState _loadedState = FileState.NotLoaded;
    private long _retryAtTicks; // 0 when the last read succeeded
    private FileKey[] _fileKeys = [];

    internal CallerLabels Labels { get; }

    public ApiKeyStore(string? ownerKey, string? filePath, ILogger? logger = null, TimeProvider? timeProvider = null,
        CallerLabels? labels = null)
    {
        Labels = labels ?? CallerLabels.Masked;
        _ownerKey = string.IsNullOrEmpty(ownerKey) ? null : (OwnerName, Encoding.UTF8.GetBytes(ownerKey));
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>False when neither MCP_API_KEY nor MCP_API_KEYS_FILE is set: the external port then rejects everything.</summary>
    public bool IsConfigured => _ownerKey is not null || _filePath is not null;

    /// <summary>Returns the name of the enabled, unexpired key matching <paramref name="providedKey"/>, or null.</summary>
    public string? FindName(string providedKey)
    {
        var provided = Encoding.UTF8.GetBytes(providedKey);

        if (_ownerKey is { } owner && CryptographicOperations.FixedTimeEquals(provided, owner.Key))
        {
            return owner.Name;
        }

        var now = _time.GetUtcNow();
        foreach (var entry in FileKeys(now))
        {
            if (CryptographicOperations.FixedTimeEquals(provided, entry.Key))
            {
                if (entry.Expires is { } expires && now >= expires)
                {
                    // ponytail: logs on every rejected request; dedupe per key if a stale client floods the log.
                    _logger?.LogWarning("Rejected API key {KeyName}: expired at {Expires:o}.", Labels.Format(entry.Name), expires);
                    return null;
                }
                return entry.Name;
            }
        }

        return null;
    }

    // ponytail: stat the file on every request instead of a FileSystemWatcher; watchers are unreliable on NAS/bind mounts.
    private FileKey[] FileKeys(DateTimeOffset now)
    {
        if (_filePath is null)
        {
            return [];
        }

        var state = CurrentState(_filePath);
        if (!NeedsReload(state, now))
        {
            return _fileKeys;
        }

        lock (_lock)
        {
            if (NeedsReload(state, now))
            {
                var failedBefore = Volatile.Read(ref _retryAtTicks) != 0 && state == _loadedState;
                if (TryLoad(state, logFailure: !failedBefore, out var keys))
                {
                    _fileKeys = keys;
                    Volatile.Write(ref _retryAtTicks, 0);
                }
                else
                {
                    // Keep the previous keys, but don't trust this state: the read may have caught a save in progress,
                    // and the finished save can keep the same timestamp and size. Without a retry, a revocation could be missed.
                    Volatile.Write(ref _retryAtTicks, (now + RetryAfterFailedRead).UtcTicks);
                }
                _loadedState = state;
            }
            return _fileKeys;
        }
    }

    private bool NeedsReload(FileState state, DateTimeOffset now)
    {
        if (state != _loadedState)
        {
            return true;
        }
        var retryAt = Volatile.Read(ref _retryAtTicks);
        return retryAt != 0 && now.UtcTicks >= retryAt;
    }

    private static FileState CurrentState(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileState(info.LastWriteTimeUtc, info.Length) : FileState.Missing;
    }

    private bool TryLoad(FileState state, bool logFailure, out FileKey[] keys)
    {
        if (state == FileState.Missing)
        {
            _logger?.LogWarning("API key file missing. Only MCP_API_KEY is accepted for key authentication.");
            keys = [];
            return true;
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_filePath!), JsonOptions)
                ?? throw new JsonException("Expected an array of API keys.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { OwnerName, "internal" };
            var secrets = new HashSet<string>(StringComparer.Ordinal);
            var enabled = new List<FileKey>();
            foreach (var entry in entries)
            {
                if (entry == null) throw new JsonException("Expected an API key entry.");
                if (!entry.Enabled) continue;

                // Names identify callers for session ownership, audit logs and rate limits.
                var name = entry.Name?.Trim();
                if (string.IsNullOrEmpty(name) || name.Any(char.IsControl) ||
                    name.StartsWith("access:", StringComparison.OrdinalIgnoreCase) || !names.Add(name))
                    throw new JsonException("Enabled API key names must be nonempty, unique and not reserved.");

                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Key != entry.Key.Trim() || !secrets.Add(entry.Key))
                    throw new JsonException("Enabled API keys must be nonempty, unique and have no surrounding whitespace.");
                var bytes = Encoding.UTF8.GetBytes(entry.Key);
                if (_ownerKey is { } owner && CryptographicOperations.FixedTimeEquals(bytes, owner.Key))
                    throw new JsonException("A file key cannot also be the owner key.");
                enabled.Add(new FileKey(name, bytes, entry.Expires));
            }
            keys = enabled.ToArray();
            _logger?.LogInformation("Loaded {Count} enabled API key(s).", keys.Length);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Keep the previous keys so a half-saved or mistyped file doesn't lock everyone out.
            if (logFailure)
            {
                _logger?.LogError("Could not read API key file ({ErrorType}). Keeping the previously loaded keys.", ex.GetType().Name);
            }
            keys = [];
            return false;
        }
    }
}
