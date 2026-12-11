using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NetStoneMCP.Security;

/// <summary>
/// API keys for the external port: an optional single key (MCP_API_KEY, named "owner")
/// plus an optional JSON file (MCP_API_KEYS_FILE) that is re-read whenever it changes on disk.
/// File format: [ { "name": "alice", "key": "...", "enabled": true } ]
/// </summary>
public sealed class ApiKeyStore
{
    public const string OwnerName = "owner";

    private sealed class Entry
    {
        public string Name { get; init; } = string.Empty;
        public string Key { get; init; } = string.Empty;
        public bool Enabled { get; init; } = true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly (string Name, byte[] Key)? _ownerKey;
    private readonly string? _filePath;
    private readonly ILogger? _logger;
    private readonly Lock _lock = new();
    private DateTime _loadedWriteTime = DateTime.MinValue;
    private (string Name, byte[] Key)[] _fileKeys = [];

    public ApiKeyStore(string? ownerKey, string? filePath, ILogger? logger = null)
    {
        _ownerKey = string.IsNullOrEmpty(ownerKey) ? null : (OwnerName, Encoding.UTF8.GetBytes(ownerKey));
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _logger = logger;
    }

    /// <summary>False when neither MCP_API_KEY nor MCP_API_KEYS_FILE is set: the external port then rejects everything.</summary>
    public bool IsConfigured => _ownerKey is not null || _filePath is not null;

    /// <summary>Returns the name of the enabled key matching <paramref name="providedKey"/>, or null.</summary>
    public string? FindName(string providedKey)
    {
        var provided = Encoding.UTF8.GetBytes(providedKey);

        if (_ownerKey is { } owner && CryptographicOperations.FixedTimeEquals(provided, owner.Key))
        {
            return owner.Name;
        }

        foreach (var (name, key) in FileKeys())
        {
            if (CryptographicOperations.FixedTimeEquals(provided, key))
            {
                return name;
            }
        }

        return null;
    }

    // ponytail: stat the file on every request instead of a FileSystemWatcher; watchers are unreliable on NAS/bind mounts.
    private (string Name, byte[] Key)[] FileKeys()
    {
        if (_filePath is null)
        {
            return [];
        }

        var writeTime = File.Exists(_filePath) ? File.GetLastWriteTimeUtc(_filePath) : DateTime.MinValue;
        if (writeTime == _loadedWriteTime)
        {
            return _fileKeys;
        }

        lock (_lock)
        {
            if (writeTime != _loadedWriteTime)
            {
                _fileKeys = Load(writeTime);
                _loadedWriteTime = writeTime;
            }
            return _fileKeys;
        }
    }

    private (string Name, byte[] Key)[] Load(DateTime writeTime)
    {
        if (writeTime == DateTime.MinValue)
        {
            _logger?.LogWarning("API key file {Path} not found; only MCP_API_KEY is accepted.", _filePath);
            return [];
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_filePath!), JsonOptions) ?? [];
            var keys = entries
                .Where(e => e.Enabled && !string.IsNullOrEmpty(e.Key))
                .Select(e => (string.IsNullOrWhiteSpace(e.Name) ? "unnamed" : e.Name, Encoding.UTF8.GetBytes(e.Key)))
                .ToArray();
            _logger?.LogInformation("Loaded {Count} enabled API key(s) from {Path}.", keys.Length, _filePath);
            return keys;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Keep the previous keys so a half-saved or mistyped file doesn't lock everyone out.
            _logger?.LogError(ex, "Could not read API key file {Path}; keeping the previously loaded keys.", _filePath);
            return _fileKeys;
        }
    }
}
