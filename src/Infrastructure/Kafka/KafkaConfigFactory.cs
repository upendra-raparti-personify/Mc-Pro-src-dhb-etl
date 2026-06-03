using Confluent.Kafka;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Infrastructure.Kafka;

/// <summary>
/// Centralises all Confluent.Kafka config construction so producer and consumer
/// settings are consistent and tuned for production throughput + reliability.
///
/// Key decisions:
///  • EnableIdempotence = true  → exactly-once producer semantics per partition
///  • PartitionAssignmentStrategy = CooperativeSticky → incremental rebalances,
///    no full stop-the-world rebalance storms during rolling deployments
///  • EnableAutoCommit = false  → manual offset commit after successful processing
///  • EnableAutoOffsetStore = false → explicit StoreOffset before Commit to prevent
///    gaps when the poll loop races ahead of async processors
/// </summary>
public static class KafkaConfigFactory
{
    public static ProducerConfig CreateProducerConfig(KafkaTopologyOptions opts)
    {
        var config = new ProducerConfig
        {
            BootstrapServers = opts.BootstrapServers,
            // Idempotent producer: retries never produce duplicates
            EnableIdempotence = true,
            // MaxInFlight must be <= 5 when idempotence is enabled
            MaxInFlight = Math.Min(opts.MaxInFlight, 5),
            Acks = Acks.All,
            // Compression reduces network & broker I/O; lz4 is fastest at the cost of
            // slightly larger payload compared with zstd — good default for large ETL batches
            CompressionType = CompressionType.Lz4,
            // Batch linger: 5ms lets the producer coalesce multiple ProduceAsync calls into
            // one network request without adding meaningful latency for this ETL workload
            LingerMs = 5,
            // Broker-side timeout for a produced message; governs retry window
            MessageTimeoutMs = 60_000,
            RequestTimeoutMs = 30_000,
            MessageMaxBytes = opts.MessageMaxBytes,
            // Retry on transient broker errors (not application retries — Polly handles those)
            MessageSendMaxRetries = 5,
            RetryBackoffMs = 250,
            RetryBackoffMaxMs = 4_000,
            // Queue depth: how many messages can pile up client-side before ProduceAsync blocks
            QueueBufferingMaxMessages = 100_000,
            QueueBufferingMaxKbytes = 1_048_576, // 1 GB client-side buffer
        };

        ApplySecurity(config, opts);
        return config;
    }

    public static ConsumerConfig CreateBatchConsumerConfig(KafkaTopologyOptions opts) =>
        CreateConsumerConfig(opts, opts.BatchConsumerGroup);

    public static ConsumerConfig CreateJobsConsumerConfig(KafkaTopologyOptions opts) =>
        CreateConsumerConfig(opts, opts.JobsConsumerGroup);

    // ── internal ────────────────────────────────────────────────────────────

    private static ConsumerConfig CreateConsumerConfig(KafkaTopologyOptions opts, string groupId)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = opts.BootstrapServers,
            GroupId = groupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,       // manual commit for at-least-once guarantees
            EnableAutoOffsetStore = false,  // explicit StoreOffset before Commit
            // CooperativeSticky: only reassign partitions that actually moved; surviving
            // consumers keep their partitions and never stop processing during rebalance
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
            SessionTimeoutMs = opts.SessionTimeoutMs,
            MaxPollIntervalMs = opts.MaxPollIntervalMs,
            HeartbeatIntervalMs = opts.SessionTimeoutMs / 3,
            FetchMaxBytes = opts.FetchMaxBytes,
            MaxPartitionFetchBytes = opts.MaxPartitionFetchBytes,
            // IsolationLevel.ReadCommitted ensures we only see messages from committed
            // idempotent/transactional producers — eliminates read of aborted transactions
            IsolationLevel = IsolationLevel.ReadCommitted,
            // Fetch small batches eagerly rather than waiting for FetchMaxBytes to fill:
            // better latency at the cost of slightly more fetch round-trips
            FetchWaitMaxMs = 500,
        };

        ApplySecurity(config, opts);
        return config;
    }

    public static void ApplySecurityToAdmin(AdminClientConfig config, KafkaTopologyOptions opts) =>
        ApplySecurity(config, opts);

    private static void ApplySecurity(ClientConfig config, KafkaTopologyOptions opts)
    {
        if (string.IsNullOrWhiteSpace(opts.SecurityProtocol)) return;

        config.SecurityProtocol = Enum.Parse<SecurityProtocol>(opts.SecurityProtocol, ignoreCase: true);

        if (!string.IsNullOrWhiteSpace(opts.SaslMechanism))
        {
            config.SaslMechanism = Enum.Parse<SaslMechanism>(opts.SaslMechanism.Replace("-", ""), ignoreCase: true);
            config.SaslUsername = opts.SaslUsername;
            config.SaslPassword = opts.SaslPassword;
        }

        if (!string.IsNullOrWhiteSpace(opts.SslCaLocation))
            config.SslCaLocation = opts.SslCaLocation;
    }
}
