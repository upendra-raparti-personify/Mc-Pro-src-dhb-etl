namespace MCProHistoryMigration.Infrastructure.Configuration;

public class MigrationOptions
{
    public int BatchSize { get; set; } = 1000;
    public int MaxConcurrency { get; set; } = 10;
    public int RetryAttempts { get; set; } = 3;
    public int RetryDelaySeconds { get; set; } = 5;
    // Feature flag to enable parallel monthly partition extraction
    public bool UseParallelProcessing { get; set; } = false;
    // Partitioning tuning via appsettings
    public int TimePartitionThresholdDays { get; set; } = 180; // ~6 months
    public int LargePayloadBatchMultiplier { get; set; } = 2; // > 2 batches triggers partitioning when threshold met

    /// <summary>
    /// Maximum wall-clock minutes allowed for a single entity extraction loop inside
    /// MigrationJobProcessor. If extraction exceeds this limit the job is cancelled and
    /// marked Failed so its SemaphoreSlim slot is released and the job can be retried.
    /// Default 90 min covers the largest known client datasets; reduce for faster failure detection.
    /// </summary>
    public int ExtractionTimeoutMinutes { get; set; } = 90;

    /// <summary>
    /// Ordered list of entity types that are extracted first within a migration job.
    /// Entities in this list are processed in the order they appear; any entity type
    /// not listed is processed afterwards in its original request order.
    /// This ensures parent entities (e.g. Client, Person, Product) are extracted and
    /// published to Kafka before dependent child entities (e.g. Membership, Invoice).
    /// </summary>
    public string[] EntityPriority { get; set; } = ["Client", "Person", "Product", "Event"];
}
