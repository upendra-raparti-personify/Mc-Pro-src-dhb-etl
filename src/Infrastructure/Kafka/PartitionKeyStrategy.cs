using System.Text;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Infrastructure.Kafka;

/// <summary>
/// Deterministic partition key derivation.
///
/// Ordering guarantee: all messages for the same (clientId, entityType) tuple are
/// routed to the same partition because Kafka hashes the message key consistently.
/// This preserves the phase dependency invariant — Phase 2 records for a given
/// client always land on the same partition as their Phase 1 predecessors, so a
/// single consumer processes them in sequence without cross-partition coordination.
///
/// Hotspot prevention: entityType is included in the key so a client with a very
/// large Person dataset does not monopolise one partition while Invoice sits idle.
/// The compound key spreads load across partitions proportionally to entity volume.
/// </summary>
public static class PartitionKeyStrategy
{
    /// <summary>
    /// Key for migration batch messages: "{clientId}:{entityType}".
    /// </summary>
    public static string ForBatch(migration_batches batch) =>
        BuildKey(batch.MdpClientId.ToString(), batch.EntityType);

    /// <summary>
    /// Key for migration job messages: "{clientId}".
    /// A single job message covers multiple entity types, so the entity type is not part of
    /// the key. Using just clientId routes all jobs for the same client to one partition,
    /// preserving the Phase 1 → Phase 2 → Phase 3 dispatch ordering within the jobs topic.
    /// </summary>
    public static string ForJob(string clientId) => clientId;

    /// <summary>
    /// Validates that the partition key is not empty and fits within Kafka's
    /// recommended key size (< 1 KB) to avoid unnecessary overhead.
    /// </summary>
    public static void AssertValid(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Kafka partition key must not be null or whitespace.", nameof(key));

        var bytes = Encoding.UTF8.GetByteCount(key);
        if (bytes > 1_024)
            throw new ArgumentException(
                $"Kafka partition key '{key}' is {bytes} bytes; keys must be < 1 KB to avoid overhead.",
                nameof(key));
    }

    private static string BuildKey(string clientId, string entityType) =>
        $"{clientId}:{entityType}";
}
