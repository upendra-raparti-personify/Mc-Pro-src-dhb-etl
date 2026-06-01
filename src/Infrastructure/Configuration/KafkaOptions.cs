namespace MCProHistoryMigration.Infrastructure.Configuration;

public class KafkaOptions
{
    public string BootstrapServers { get; set; } = "localhost:9092";
    public string ProducerGroupId { get; set; } = "migration-producer-group";
    public string ConsumerGroupId { get; set; } = "migration-consumer-group";
    public string Topic { get; set; } = "migration-batches";
    public string MigrationJobsTopic { get; set; } = "migration-jobs";
    public string MigrationJobsConsumerGroupId { get; set; } = "migration-jobs-consumer-group";
    public string AutoOffsetReset { get; set; } = "Earliest";
    public bool EnableAutoCommit { get; set; } = false;
    public int MessageMaxBytes { get; set; } = 1048576;

    // Max migration-batches processed concurrently inside one consumer pod.
    // Governs how many in-flight Task.Run handlers EntityMessageConsumer allows before
    // the Kafka poll loop back-pressures on the semaphore. Tune alongside partition
    // count and replicaCount: partitions >= replicaCount * ConcurrentBatchLimit is the
    // theoretical cap on parallel work per topic.
    public int ConcurrentBatchLimit { get; set; } = 3;
}
