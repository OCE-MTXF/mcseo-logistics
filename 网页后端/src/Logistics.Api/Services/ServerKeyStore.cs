using System.Collections.Concurrent;

namespace Logistics.Api.Services;

/// <summary>
/// Keeps the plaintext game-server keys in memory only. Persistent storage keeps SHA-256 hashes.
/// This is required to verify HMAC request signatures; the plaintext never leaves the process.
/// </summary>
public sealed class ServerKeyStore
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public void Set(string serverId, string key)
    {
        var bucket = _keys.GetOrAdd(serverId, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
        bucket.TryAdd(key, 0);
    }

    public IReadOnlyList<string> GetKeys(string serverId)
    {
        if (!_keys.TryGetValue(serverId, out var bucket)) return Array.Empty<string>();
        return bucket.Keys.ToList();
    }
}
