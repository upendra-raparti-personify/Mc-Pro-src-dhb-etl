using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Extraction.Publisher;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Extraction.Orchestration;

/// <summary>
/// Main orchestrator for managing migration lifecycle with Kafka-based backpressure
/// </summary>
public class MigrationOrchestrator : IMigrationOrchestrator
{
    private readonly IExtractionService _extractionService;
    private readonly IMigrationRepository _repository;
    private readonly IMigrationJobPublisher _jobPublisher;
    private readonly MigrationOptions _options;
    private readonly ILogger<MigrationOrchestrator> _logger;
    private readonly IDataDogMetrics _metrics;

    public MigrationOrchestrator(
        IExtractionService extractionService,
        IMigrationRepository repository,
        IMigrationJobPublisher jobPublisher,
        IOptions<MigrationOptions> options,
        ILogger<MigrationOrchestrator> logger,
        IDataDogMetrics metrics)
    {
        _extractionService = extractionService;
        _repository = repository;
        _jobPublisher = jobPublisher;
        _options = options.Value;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task<Guid> InitiateMigrationAsync(
        string clientId,
        List<string> entities,
        DateTime startDate,
        DateTime endDate,
        Guid? bulkRunId = null,
        int? phase = null,
        CancellationToken cancellationToken = default)
    {
        var migrationId = Guid.NewGuid();

        _logger.LogInformation(
            "Initiating migration {MigrationId} for client {ClientId} with entities: {Entities}{BulkInfo}",
            migrationId, clientId, string.Join(", ", entities),
            bulkRunId.HasValue ? $" [BulkRun={bulkRunId} Phase={phase}]" : string.Empty);

        // Track migration job start (for each entity)
        foreach (var entityType in entities)
        {
            _metrics.TrackMigrationJobStarted(migrationId, entityType);
        }

        // Create migration job in Pending status
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            ClientId = clientId,
            Entities = entities,
            FilterStartDate = startDate,
            FilterEndDate = endDate,
            Status = MigrationStatus.Pending,
            TotalRecords = 0,
            ProcessedCount = 0,
            SuccessCount = 0,
            FailedCount = 0,
            CreatedAt = DateTime.UtcNow,
            BulkRunId = bulkRunId,
            Phase = phase
        };

        await _repository.CreateMigrationJobAsync(job, cancellationToken);

        // Publish job to Kafka for asynchronous processing
        var jobMessage = new MigrationJobMessage
        {
            MigrationId = migrationId,
            ClientId = clientId,
            Entities = entities,
            FilterStartDate = startDate,
            FilterEndDate = endDate,
            RequestedAt = DateTime.UtcNow
        };

        // C1 FIX: If Kafka publish fails, immediately mark the DB record as Failed.
        // Without this, the record stays Pending forever and blocks phase advancement
        // because AreAllPhaseJobsCompleteAsync counts Pending as "active".
        try
        {
            await _jobPublisher.PublishMigrationJobAsync(jobMessage, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to publish migration job {MigrationId} (client={ClientId}, entities={Entities}) " +
                "to Kafka — marking as Failed to prevent phase stall",
                migrationId, clientId, string.Join(",", entities));

            job.Status = MigrationStatus.Failed;
            job.CompletedAt = DateTime.UtcNow;
            try
            {
                await _repository.UpdateMigrationJobAsync(job, cancellationToken);
            }
            catch (Exception dbEx)
            {
                _logger.LogError(dbEx,
                    "Failed to mark migration job {MigrationId} as Failed after Kafka publish error — " +
                    "manual cleanup of Pending record may be required",
                    migrationId);
            }
            throw;
        }

        _logger.LogInformation(
            "Migration job {MigrationId} created and published to Kafka queue",
            migrationId);

        return migrationId;
    }

    public async Task RepublishJobAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        var job = await _repository.GetMigrationJobAsync(migrationId, cancellationToken)
            ?? throw new InvalidOperationException($"Migration job {migrationId} not found for republish");

        // If C1 FIX previously marked the job Failed due to a Kafka error, reset it so
        // the processor will accept it when the message is consumed.
        if (job.Status == MigrationStatus.Failed)
        {
            job.Status = MigrationStatus.Pending;
            await _repository.UpdateMigrationJobAsync(job, cancellationToken);
        }

        var jobMessage = new MigrationJobMessage
        {
            MigrationId     = job.MigrationId,
            ClientId        = job.ClientId,
            Entities        = job.Entities,
            FilterStartDate = job.FilterStartDate,
            FilterEndDate   = job.FilterEndDate,
            RequestedAt     = DateTime.UtcNow
        };

        await _jobPublisher.PublishMigrationJobAsync(jobMessage, cancellationToken);

        _logger.LogInformation(
            "Republished existing migration job {MigrationId} to Kafka (no new DB record created)",
            migrationId);
    }

    public async Task StopMigrationAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Stopping migration {MigrationId}", migrationId);

        var job = await _repository.GetMigrationJobAsync(migrationId, cancellationToken);
        if (job == null)
        {
            throw new InvalidOperationException($"Migration {migrationId} not found");
        }

        if (job.Status != MigrationStatus.InProgress)
        {
            throw new InvalidOperationException($"Cannot stop migration {migrationId} with status {job.Status}");
        }

        job.Status = MigrationStatus.Stopped;
        job.CompletedAt = DateTime.UtcNow;
        await _repository.UpdateMigrationJobAsync(job, cancellationToken);

        // Track migration job stopped as a failure (optional, or add a new metric for stopped)
        foreach (var entityType in job.Entities)
        {
            _metrics.TrackMigrationJobFailed(migrationId, entityType, "StoppedByUser");
        }

        _logger.LogInformation("Migration {MigrationId} stopped", migrationId);
    }

    public async Task RetryFailedRecordsAsync(Guid migrationId, List<Guid>? failedRecordIds = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Retrying failed records for migration {MigrationId}", migrationId);
        
        var failedRecords = failedRecordIds is { Count: > 0 }
            ? await _repository.GetFailedRecordsAsync(Guid.Empty, failedRecordIds, cancellationToken)
            : await _repository.GetFailedRecordsAsync(migrationId, null, cancellationToken);

        var failedCount = failedRecords.Count;
        var hasMigrationScope = failedRecordIds is not { Count: > 0 };
        var migrationInfo = hasMigrationScope ? $"for migration {migrationId}" : string.Empty;
        
        _logger.LogInformation("Found {Count} failed records to retry {MigrationInfo}", 
            failedCount, migrationInfo);

        if (failedCount == 0)
        {
            _logger.LogInformation("No records to retry {MigrationInfo}", migrationInfo);
            return;
        }

        var maxRetryAttempts = _options.RetryAttempts;
        // Plain Dictionary is sufficient — this grouping is purely in-memory CPU work with no I/O,
        // so Parallel.ForEach adds overhead (thread-pool pressure) without any throughput benefit.
        var groupedByEntity = new Dictionary<string, List<MigrationRecord>>();
        var skippedCount = 0;

        foreach (var record in failedRecords)
        {
            if (record.RetryCount >= maxRetryAttempts)
            {
                _logger.LogWarning(
                    "Record {RecordId} has exceeded max retry attempts ({MaxRetries}), skipping",
                    record.RecordId, maxRetryAttempts);
                skippedCount++;
                continue;
            }

            record.Status = RecordStatus.Retrying;
            record.RetryCount++;

            if (!groupedByEntity.TryGetValue(record.EntityType, out var entityList))
            {
                entityList = new List<MigrationRecord>();
                groupedByEntity[record.EntityType] = entityList;
            }
            entityList.Add(record);
        }

        if (skippedCount > 0)
        {
            _logger.LogWarning(
                "{SkippedCount} records exceeded max retry attempts ({MaxRetries}) and were skipped",
                skippedCount, maxRetryAttempts);
        }

        if (groupedByEntity.Count == 0)
        {
            _logger.LogInformation("No valid records to retry {MigrationInfo}", migrationInfo);
            return;
        }

        var totalRetryCount = failedCount - skippedCount;
        _logger.LogInformation(
            "Grouped {TotalRecords} records into {EntityCount} entity groups by Entity Type for retry\n",
            totalRetryCount, groupedByEntity.Count);

        var batchSize = _options.BatchSize;
        
        foreach (var (entityType, entityRecords) in groupedByEntity)
        {
            var recordCount = entityRecords.Count;
            var totalBatches = (recordCount + batchSize - 1) / batchSize;

            _logger.LogInformation(
                "Processing entity {Entity} with {RecordCount} records into {TotalBatches} batches",
                entityType, recordCount, totalBatches);

            // Divide records into batches and reassign each
            for (int batchIndex = 0; batchIndex < totalBatches; batchIndex++)
            {
                var startIndex = batchIndex * batchSize;
                // Skip().Take() avoids the intermediate ToList() + GetRange() double allocation
                var filteredFailedRecords = entityRecords.Skip(startIndex).Take(batchSize).ToList();

                // Original Batch is null because records can have different batches
                await _extractionService.ReassignFailedRecordsToNewBatchAsync(filteredFailedRecords, _repository, null, batchIndex + 1, cancellationToken);

                _logger.LogInformation(
                    "Reassigned batch {BatchNumber}/{TotalBatches} with {RecordCount} records for entity {Entity}",
                    batchIndex + 1, totalBatches, filteredFailedRecords.Count, entityType);
            }

            _logger.LogInformation(
                "Completed reassignment of {RecordCount} records for entity {Entity} across {BatchCount} batches",
                recordCount, entityType, totalBatches);
            
            _metrics.TrackMigrationRetryStarted(migrationId, entityType);
        }

        _logger.LogInformation(
            "Initiated retry for {RetryCount} failed records in migration {MigrationId}",
            totalRetryCount, migrationId);
    }

    public async Task<MigrationStatistics> GetMigrationStatusAsync(
        Guid migrationId,
        CancellationToken cancellationToken = default)
    {
        return await _repository.GetMigrationStatisticsAsync(migrationId, cancellationToken);
    }
}