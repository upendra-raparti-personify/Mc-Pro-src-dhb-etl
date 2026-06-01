using System.Collections.Concurrent;
using MCProHistoryMigration.Core.Interfaces.DataHub;

namespace MCProHistoryMigration.Infrastructure.Observability;

/// <summary>
/// Thread-safe singleton cache for DataHub 404 responses.
///
/// <para><b>TTL:</b> Entries expire after <see cref="Ttl"/> (5 min) so that an entity
/// successfully pushed earlier in a job is not incorrectly skipped when looked up again
/// in a later batch of the same migration.</para>
///
/// <para><b>Size cap (H2 FIX):</b> The cache is bounded at <see cref="MaxCacheSize"/>
/// entries. When that limit is reached, <see cref="MarkNotFound"/> triggers a two-pass
/// eviction: first remove all expired entries (always correct), then evict the oldest
/// live entries until the cache is back at 80 % capacity. Eviction is intentionally
/// lazy — only on writes — so <see cref="IsNotFound"/> (hot read path) stays
/// allocation-free.</para>
/// </summary>
public class NotFoundEntityCache : INotFoundEntityCache
{
    // 5-minute TTL: long enough to cover an entire batch run, short enough that a
    // successfully pushed entity is not permanently shadowed by a stale 404 entry.
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    // H2 FIX: hard cap to prevent unbounded memory growth across 2K+ customer migrations.
    // At ~120 bytes per entry (composite key + DateTime) this is roughly 6 MB at capacity —
    // well within a pod's memory budget.
    private const int MaxCacheSize      = 50_000;
    private const double EvictTargetRatio = 0.80; // evict down to 80 % of cap

    private readonly ConcurrentDictionary<string, DateTime> _cache = new();

    /// <inheritdoc/>
    public bool IsNotFound(string entityType, string externalId, string clientId)
    {
        var key = MakeKey(entityType, externalId, clientId);
        if (_cache.TryGetValue(key, out var cachedAt))
        {
            if (DateTime.UtcNow - cachedAt < Ttl)
                return true;

            // Entry expired — evict inline so the next live lookup is not penalised.
            _cache.TryRemove(key, out _);
        }
        return false;
    }

    /// <inheritdoc/>
    public void MarkNotFound(string entityType, string externalId, string clientId)
    {
        // Enforce size cap before inserting so the dictionary never grows past MaxCacheSize.
        if (_cache.Count >= MaxCacheSize)
            Evict();

        _cache[MakeKey(entityType, externalId, clientId)] = DateTime.UtcNow;
    }

    /// <summary>
    /// Two-pass eviction triggered when the cache reaches capacity.
    /// Pass 1 — remove all expired entries (cheap, always safe).
    /// Pass 2 — if still at or above capacity, remove the oldest live entries until
    ///           the count drops to <see cref="EvictTargetRatio"/> × <see cref="MaxCacheSize"/>.
    /// Enumeration over a <see cref="ConcurrentDictionary{TKey,TValue}"/> takes a
    /// lock-free snapshot, so this is safe to call without external synchronisation.
    /// In the worst case two threads may trigger eviction concurrently; both will
    /// complete correctly — the second run will simply find less work to do.
    /// </summary>
    private void Evict()
    {
        var now = DateTime.UtcNow;

        // Pass 1: sweep expired entries — iterate once, remove in-place.
        foreach (var (key, cachedAt) in _cache)
        {
            if (now - cachedAt >= Ttl)
                _cache.TryRemove(key, out _);
        }

        // Pass 2: if still at capacity, evict the oldest live entries.
        if (_cache.Count >= MaxCacheSize)
        {
            var target     = (int)(MaxCacheSize * EvictTargetRatio);
            var excessCount = _cache.Count - target;

            if (excessCount > 0)
            {
                var oldest = _cache
                    .OrderBy(kvp => kvp.Value)  // ascending = oldest first
                    .Take(excessCount)
                    .Select(kvp => kvp.Key)
                    .ToList();

                foreach (var key in oldest)
                    _cache.TryRemove(key, out _);
            }
        }
    }

    private static string MakeKey(string entityType, string externalId, string clientId)
        => $"{entityType}|{externalId}|{clientId}";
}
