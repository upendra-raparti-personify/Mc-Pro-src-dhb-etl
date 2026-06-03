using System.ComponentModel.DataAnnotations;

namespace MCProHistoryMigration.Infrastructure.Configuration;

/// <summary>
/// Production-grade Kafka topology configuration. Validated at startup via
/// IValidateOptions so misconfigured deployments fail fast before consuming messages.
///
/// Wire via appsettings: "KafkaTopology": { ... }
/// </summary>
public sealed class KafkaTopologyOptions : IValidatableObject
{
    // ── Topic topology ──────────────────────────────────────────────────────

    [Required]
    public string BootstrapServers { get; set; } = "localhost:9092";

    /// <summary>Number of partitions for both pipeline topics. Must be >= MaxReplicasCeiling.</summary>
    [Range(1, 200)]
    public int PartitionCount { get; set; } = 12;

    [Range(1, 5)]
    public int ReplicationFactor { get; set; } = 3;

    // ── Consumer group IDs ──────────────────────────────────────────────────

    [Required]
    public string BatchConsumerGroup { get; set; } = "MCPro-migration-consumer-group";

    [Required]
    public string JobsConsumerGroup { get; set; } = "MCPro-migration-jobs-consumer-group";

    // ── Topics ──────────────────────────────────────────────────────────────

    [Required]
    public string BatchTopic { get; set; } = "MCPro-migration-batches";

    [Required]
    public string JobsTopic { get; set; } = "MCPro-migration-jobs";

    /// <summary>Dead-letter queue for poison messages that cannot be processed after all retries.</summary>
    [Required]
    public string BatchDlqTopic { get; set; } = "MCPro-migration-batches-dlq";

    [Required]
    public string JobsDlqTopic { get; set; } = "MCPro-migration-jobs-dlq";

    // ── KEDA / autoscaling ──────────────────────────────────────────────────

    /// <summary>Hard ceiling for KEDA scale-out. Never exceed PartitionCount (one consumer per partition).</summary>
    [Range(1, 200)]
    public int MaxReplicasCeiling { get; set; } = 12;

    [Range(1, 10)]
    public int MinReplicas { get; set; } = 2;

    /// <summary>
    /// Per-replica lag threshold that triggers a scale-out event in KEDA.
    /// e.g. 500 means: when total_lag / current_replicas > 500, add a replica.
    /// </summary>
    [Range(1, 1_000_000)]
    public int LagThreshold { get; set; } = 500;

    // ── Retention ───────────────────────────────────────────────────────────

    /// <summary>Topic retention in milliseconds. Default 7 days.</summary>
    public long TopicRetentionMs { get; set; } = 604_800_000L;

    // ── Consumer tuning ─────────────────────────────────────────────────────

    /// <summary>
    /// Maximum time between Kafka poll() calls before the broker considers the consumer dead.
    /// Must be > max batch processing time × ConcurrentBatchLimit.
    /// Default 10 minutes accommodates 3 concurrent 3-minute batches with headroom.
    /// </summary>
    [Range(60_000, 1_800_000)]
    public int MaxPollIntervalMs { get; set; } = 600_000;

    /// <summary>Heartbeat interval. Broker marks consumer dead after SessionTimeoutMs without one.</summary>
    [Range(6_000, 300_000)]
    public int SessionTimeoutMs { get; set; } = 45_000;

    /// <summary>Max bytes fetched per broker request across all assigned partitions.</summary>
    [Range(1_048_576, 104_857_600)]
    public int FetchMaxBytes { get; set; } = 52_428_800; // 50 MB

    /// <summary>Max bytes fetched per partition per request. Keep > MessageMaxBytes.</summary>
    [Range(1_048_576, 52_428_800)]
    public int MaxPartitionFetchBytes { get; set; } = 26_214_400; // 25 MB

    public bool EnableAutoCommit { get; set; } = false;

    // ── Producer tuning ─────────────────────────────────────────────────────

    /// <summary>Max Kafka message size (broker must match). Default 20 MB.</summary>
    [Range(1_048_576, 104_857_600)]
    public int MessageMaxBytes { get; set; } = 20_971_520; // 20 MB

    // ── Concurrency ─────────────────────────────────────────────────────────

    /// <summary>
    /// Number of batches processed concurrently per consumer pod.
    /// Total parallel work = ConcurrentBatchLimit × replica count.
    /// Ensure PartitionCount >= MaxReplicasCeiling × ConcurrentBatchLimit to avoid idle partitions.
    /// </summary>
    [Range(1, 20)]
    public int ConcurrentBatchLimit { get; set; } = 3;

    /// <summary>Max in-flight messages before producer back-pressures (queue-full retries).</summary>
    [Range(1, 100_000)]
    public int MaxInFlight { get; set; } = 5;

    // ── SASL / SSL ──────────────────────────────────────────────────────────

    public string? SecurityProtocol { get; set; }   // "SaslSsl" | "Ssl" | null (PLAINTEXT)
    public string? SaslMechanism { get; set; }       // "SCRAM-SHA-512" | "PLAIN"
    public string? SaslUsername { get; set; }
    public string? SaslPassword { get; set; }
    public string? SslCaLocation { get; set; }

    // ── Validation ──────────────────────────────────────────────────────────

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxReplicasCeiling > PartitionCount)
            yield return new ValidationResult(
                $"MaxReplicasCeiling ({MaxReplicasCeiling}) must not exceed PartitionCount ({PartitionCount}). " +
                "A consumer cannot own more partitions than exist.",
                [nameof(MaxReplicasCeiling), nameof(PartitionCount)]);

        if (MinReplicas > MaxReplicasCeiling)
            yield return new ValidationResult(
                $"MinReplicas ({MinReplicas}) must be <= MaxReplicasCeiling ({MaxReplicasCeiling}).",
                [nameof(MinReplicas), nameof(MaxReplicasCeiling)]);

        if (MaxPartitionFetchBytes > FetchMaxBytes)
            yield return new ValidationResult(
                $"MaxPartitionFetchBytes ({MaxPartitionFetchBytes}) must not exceed FetchMaxBytes ({FetchMaxBytes}).",
                [nameof(MaxPartitionFetchBytes), nameof(FetchMaxBytes)]);

        if (SessionTimeoutMs >= MaxPollIntervalMs)
            yield return new ValidationResult(
                $"SessionTimeoutMs ({SessionTimeoutMs}) must be < MaxPollIntervalMs ({MaxPollIntervalMs}).",
                [nameof(SessionTimeoutMs), nameof(MaxPollIntervalMs)]);

        // SASL: username + password must both be present or both absent
        var hasSasl = SecurityProtocol?.Contains("Sasl", StringComparison.OrdinalIgnoreCase) == true;
        if (hasSasl && (string.IsNullOrWhiteSpace(SaslUsername) || string.IsNullOrWhiteSpace(SaslPassword)))
            yield return new ValidationResult(
                "SaslUsername and SaslPassword are required when SecurityProtocol includes SASL.",
                [nameof(SaslUsername), nameof(SaslPassword)]);
    }
}
