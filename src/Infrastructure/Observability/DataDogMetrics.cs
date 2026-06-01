using Datadog.Trace;
using StatsdClient;
using MCProHistoryMigration.Core.Interfaces;

namespace MCProHistoryMigration.Infrastructure.Observability
{
    public class DataDogMetrics : IDataDogMetrics
    {
        private const string ServiceName = "dhbhistorypub";

        public const string MigrationJobStarted = "migration.job.started";
        public const string MigrationJobCompleted = "migration.job.completed";
        public const string MigrationJobFailed = "migration.job.failed";
        public const string MigrationJobDuration = "migration.job.duration";

        public const string BatchProcessed = "migration.batch.processed";
        public const string BatchFailed = "migration.batch.failed";
        public const string BatchDuration = "migration.batch.duration";
        public const string BatchRecordCount = "migration.batch.record_count";

        public const string RecordsExtracted = "migration.records.extracted";
        public const string RecordsEnriched = "migration.records.enriched";
        public const string RecordsPublished = "migration.records.published";
        public const string RecordsFailed = "migration.records.failed";

        public const string DataHubRequestDuration = "datahub.request.duration";
        public const string DataHubRequestSuccess = "datahub.request.success";
        public const string DataHubRequestFailure = "datahub.request.failure";

        public const string KafkaMessagePublished = "kafka.message.published";
        public const string KafkaMessageConsumed = "kafka.message.consumed";
        public const string KafkaMessageFailed = "kafka.message.failed";

        public const string MigrationJobRetryStarted = "migration.job.retry.started";
        public const string BatchRetryStarted = "migration.batch.retry.started";
        public const string RecordsRetryAttempted = "migration.records.retry.attempted";
        public const string DataHubRequestRetry = "datahub.request.retry";
        public const string KafkaMessageRetry = "kafka.message.retry";

        public const string StuckJobRecovered = "migration.stuck_job.recovered";
        public const string KafkaConsumerLag = "kafka.consumer.lag";
        public const string ConnectionPoolExhausted = "migration.connection_pool.exhausted";

        // ── Routine counters/timers: metrics only, no APM span ──────────────

        public void TrackMigrationJobStarted(Guid migrationId, string entityType)
        {
            DogStatsd.Increment(MigrationJobStarted, tags:
            [
                $"entity_type:{entityType}"
            ]);
        }

        public void TrackMigrationJobCompleted(Guid migrationId, string entityType, TimeSpan duration, int recordCount)
        {
            var tags = new[] { $"entity_type:{entityType}", "status:success" };
            DogStatsd.Increment(MigrationJobCompleted, tags: tags);
            DogStatsd.Distribution(MigrationJobDuration, duration.TotalSeconds, tags: tags);
        }

        public void TrackMigrationRetryStarted(Guid migrationId, string entityType)
        {
            DogStatsd.Increment(MigrationJobRetryStarted, tags:
            [
                $"entity_type:{entityType}"
            ]);
        }

        public void TrackBatchRetryStarted(Guid batchId, string entityType)
        {
            DogStatsd.Increment(BatchRetryStarted, tags:
            [
                $"entity_type:{entityType}",
                "status:retrying"
            ]);
        }

        public void TrackRecordsExtracted(string entityType, int count)
        {
            DogStatsd.Increment(RecordsExtracted, count, tags:
            [
                $"entity_type:{entityType}"
            ]);
        }

        public void TrackRecordsEnriched(string entityType, int count)
        {
            DogStatsd.Increment(RecordsEnriched, count, tags:
            [
                $"entity_type:{entityType}"
            ]);
        }

        public void TrackRecordsPublished(string entityType, int count)
        {
            DogStatsd.Increment(RecordsPublished, count, tags:
            [
                $"entity_type:{entityType}"
            ]);
        }

        public void TrackRecordsFailed(string entityType, int count, string errorType = "Unknown")
        {
            DogStatsd.Increment(RecordsFailed, count, tags:
            [
                $"entity_type:{entityType}",
                $"error_type:{errorType}"
            ]);
        }

        public void TrackRecordRetryAttempted(string entityType, int count, string errorType = "Unknown")
        {
            DogStatsd.Increment(RecordsRetryAttempted, count, tags:
            [
                $"entity_type:{entityType}",
                $"error_type:{errorType}"
            ]);
        }

        public void TrackDataHubRequestRetry(string operation, int? statusCode = null)
        {
            var tags = new List<string> { $"operation:{operation}" };
            if (statusCode.HasValue) tags.Add($"status_code:{statusCode.Value}");
            DogStatsd.Increment(DataHubRequestRetry, tags: tags.ToArray());
        }

        public void TrackKafkaMessage(string operation, string topic, bool success)
        {
            var metricName = operation == "publish" ? KafkaMessagePublished : KafkaMessageConsumed;
            if (!success) metricName = KafkaMessageFailed;

            DogStatsd.Increment(metricName, tags:
            [
                $"topic:{topic}",
                $"operation:{operation}"
            ]);
        }

        public void TrackKafkaMessageRetry(string operation, string topic)
        {
            DogStatsd.Increment(KafkaMessageRetry, tags:
            [
                $"operation:{operation}",
                $"topic:{topic}"
            ]);
        }

        public void TrackKafkaConsumerLag(string topic, int partition, long lag)
        {
            DogStatsd.Gauge(KafkaConsumerLag, lag, tags:
            [
                $"topic:{topic}",
                $"partition:{partition}"
            ]);
        }

        // ── Batch: span only on failure ──────────────────────────────────────

        public void TrackBatchProcessed(Guid batchId, string entityType, int recordCount, TimeSpan duration, bool success)
        {
            if (!success)
            {
                using var scope = Tracer.Instance.StartActive("migration.batch.failed");
                scope.Span.SetTag("batch_id", batchId.ToString());
                scope.Span.SetTag("entity_type", entityType);
                scope.Span.SetTag("error", "true");
            }

            var tags = new[]
            {
                $"entity_type:{entityType}",
                $"status:{(success ? "success" : "failure")}"
            };

            DogStatsd.Increment(success ? BatchProcessed : BatchFailed, tags: tags);
            DogStatsd.Distribution(BatchDuration, duration.TotalSeconds, tags: tags);
            DogStatsd.Distribution(BatchRecordCount, recordCount, tags: tags);
        }

        // ── DataHub: span only on failure ────────────────────────────────────

        public void TrackDataHubRequest(string operation, TimeSpan duration, bool success, int? statusCode = null)
        {
            if (!success)
            {
                using var scope = Tracer.Instance.StartActive("datahub.request.failed");
                scope.Span.SetTag("operation", operation);
                scope.Span.SetTag("error", "true");
                if (statusCode.HasValue) scope.Span.SetTag("status_code", statusCode.Value.ToString());
            }

            var tags = new List<string>
            {
                $"operation:{operation}",
                $"status:{(success ? "success" : "failure")}"
            };
            if (statusCode.HasValue) tags.Add($"status_code:{statusCode.Value}");

            DogStatsd.Increment(success ? DataHubRequestSuccess : DataHubRequestFailure, tags: tags.ToArray());
            DogStatsd.Distribution(DataHubRequestDuration, duration.TotalMilliseconds, tags: tags.ToArray());
        }

        // ── Error / alert paths: span always created ─────────────────────────

        public void TrackMigrationJobFailed(Guid migrationId, string entityType, string errorType)
        {
            using var scope = Tracer.Instance.StartActive("migration.job.failed");
            scope.Span.SetTag("migration_id", migrationId.ToString());
            scope.Span.SetTag("entity_type", entityType);
            scope.Span.SetTag("error_type", errorType);
            scope.Span.SetTag("error", "true");

            DogStatsd.Increment(MigrationJobFailed, tags:
            [
                $"entity_type:{entityType}",
                $"error_type:{errorType}"
            ]);
        }

        public void TrackStuckJobRecovered(int count)
        {
            using var scope = Tracer.Instance.StartActive("migration.stuck_job.recovered");
            scope.Span.SetTag("count", count.ToString());
            scope.Span.SetTag("error", "true");

            DogStatsd.Increment(StuckJobRecovered, count);
        }

        public void TrackConnectionPoolExhausted(string poolName)
        {
            using var scope = Tracer.Instance.StartActive("migration.connection_pool.exhausted");
            scope.Span.SetTag("pool_name", poolName);
            scope.Span.SetTag("error", "true");

            DogStatsd.Increment(ConnectionPoolExhausted, tags:
            [
                $"pool_name:{poolName}"
            ]);
        }

        public void TrackStuckBatchRecovered(int count)
        {
            using var scope = Tracer.Instance.StartActive("migration.stuck_batch.recovered");
            scope.Span.SetTag("count", count.ToString());
            scope.Span.SetTag("error", "true");

            DogStatsd.Increment("migration.stuck_batch.recovered", count);
        }

        public void TrackBulkRunPhaseAdvanced(Guid bulkRunId, int fromPhase)
        {
            DogStatsd.Increment("migration.bulk_run.phase_advanced", tags:
            [
                $"from_phase:{fromPhase}",
                $"to_phase:{fromPhase + 1}"
            ]);
        }
    }
}
