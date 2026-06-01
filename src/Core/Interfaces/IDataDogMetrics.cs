namespace MCProHistoryMigration.Core.Interfaces;

/// <summary>
/// Interface for DataDog metrics tracking
/// </summary>
public interface IDataDogMetrics
{
    void TrackMigrationJobStarted(Guid migrationId, string entityType);
    void TrackMigrationJobCompleted(Guid migrationId, string entityType, TimeSpan duration, int recordCount);
    void TrackMigrationJobFailed(Guid migrationId, string entityType, string errorType);
    void TrackMigrationRetryStarted(Guid migrationId, string entityType);
    void TrackBatchProcessed(Guid batchId, string entityType, int recordCount, TimeSpan duration, bool success);
    void TrackBatchRetryStarted(Guid batchId, string entityType);
    void TrackRecordsExtracted(string entityType, int count);
    void TrackRecordsEnriched(string entityType, int count);
    void TrackRecordsPublished(string entityType, int count);
    void TrackRecordsFailed(string entityType, int count, string errorType = "Unknown");
    void TrackRecordRetryAttempted(string entityType, int count, string errorType = "Unknown");
    void TrackDataHubRequest(string operation, TimeSpan duration, bool success, int? statusCode = null);
    void TrackDataHubRequestRetry(string operation, int? statusCode = null);
    void TrackKafkaMessage(string operation, string topic, bool success);
    void TrackKafkaMessageRetry(string operation, string topic);

    /// <summary>
    /// Track the number of stuck jobs recovered in a single recovery scan cycle.
    /// Alert when this fires too frequently — indicates extraction hangs are systemic.
    /// </summary>
    void TrackStuckJobRecovered(int count);

    /// <summary>
    /// Track Kafka consumer lag (messages behind the high watermark) per partition.
    /// Alert when lag is sustained above threshold — indicates consumer is falling behind.
    /// </summary>
    void TrackKafkaConsumerLag(string topic, int partition, long lag);

    /// <summary>
    /// Track connection pool exhaustion events.
    /// Alert when this fires — pool exhaustion stalls all DB operations.
    /// </summary>
    void TrackConnectionPoolExhausted(string poolName);

    /// <summary>
    /// Track the number of enrichment batches recovered in a single scan cycle.
    /// Alert when this fires frequently — indicates consumer pod crashes are systemic.
    /// </summary>
    void TrackStuckBatchRecovered(int count);

    /// <summary>
    /// Track when a bulk migration run advances to the next phase.
    /// Useful for monitoring overall bulk migration progress.
    /// </summary>
    void TrackBulkRunPhaseAdvanced(Guid bulkRunId, int fromPhase);
}
