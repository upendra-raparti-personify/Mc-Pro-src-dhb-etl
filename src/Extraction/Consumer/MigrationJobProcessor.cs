using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Core.Interfaces;

namespace MCProHistoryMigration.Extraction.Consumer;

/// <summary>
/// Processes migration jobs consumed from Kafka by executing the actual extraction
/// </summary>
public interface IMigrationJobProcessor
{
    Task ProcessMigrationJobAsync(MigrationJobMessage jobMessage, CancellationToken cancellationToken);
}

public class MigrationJobProcessor : IMigrationJobProcessor
{
    private readonly IExtractionService _extractionService;
    private readonly IMigrationRepository _repository;
    private readonly MigrationOptions _options;
    private readonly ILogger<MigrationJobProcessor> _logger;
    private readonly IDataDogMetrics _metrics;

    public MigrationJobProcessor(
        IExtractionService extractionService,
        IMigrationRepository repository,
        IOptions<MigrationOptions> options,
        ILogger<MigrationJobProcessor> logger,
        IDataDogMetrics metrics)
    {
        _extractionService = extractionService;
        _repository = repository;
        _options = options.Value;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task ProcessMigrationJobAsync(
        MigrationJobMessage jobMessage,
        CancellationToken cancellationToken)
    {
        var migrationId = jobMessage.MigrationId;

        _logger.LogInformation(
            "Processing migration job {MigrationId} for client {ClientId}",
            migrationId, jobMessage.ClientId);

        // Get the job from repository
        var job = await _repository.GetMigrationJobAsync(migrationId, cancellationToken);
        
        if (job == null)
        {
            _logger.LogError(
                "Migration job {MigrationId} not found in repository",
                migrationId);
            return;
        }

        // Check if job is already being processed or completed
        if (job.Status != MigrationStatus.Pending)
        {
            _logger.LogWarning(
                "Migration job {MigrationId} is in {Status} status, skipping processing",
                migrationId, job.Status);
            return;
        }

        try
        {
            // Update status to InProgress
            job.Status = MigrationStatus.InProgress;
            job.UpdatedAt = DateTime.UtcNow;
            await _repository.UpdateMigrationJobAsync(job, cancellationToken);
            
            _metrics.TrackMigrationJobStarted(migrationId, string.Join(",", jobMessage.Entities));

            var timeoutMinutes = _options.ExtractionTimeoutMinutes > 0 ? _options.ExtractionTimeoutMinutes : 90;

            // Safety net: drop any entity type that is not in the EntityType enum.
            // The API validator catches these at request time, but retry/recovery paths
            // can replay jobs that were created before the validator was in place.
            var supportedEntities = jobMessage.Entities
                .Where(e => Enum.TryParse<EntityType>(e, ignoreCase: true, out _))
                .ToList();

            var skipped = jobMessage.Entities.Except(supportedEntities).ToList();
            if (skipped.Count > 0)
            {
                _logger.LogWarning(
                    "Migration job {MigrationId}: skipping unsupported entity type(s) [{Skipped}] — no extractor registered",
                    migrationId, string.Join(", ", skipped));
            }

            // Enforce processing order defined by Migration:EntityPriority in appsettings.
            // Entities in the priority list are extracted first (in list order); any entity
            // type not listed is processed afterwards in its original request order.
            var orderedEntities = supportedEntities
                .OrderBy(e =>
                {
                    var idx = Array.IndexOf(_options.EntityPriority, e);
                    return idx >= 0 ? idx : _options.EntityPriority.Length;
                })
                .ToList();

            _logger.LogInformation(
                "Starting extraction for migration {MigrationId} with entities: {Entities} (timeout={Timeout}min)",
                migrationId, string.Join(", ", orderedEntities), timeoutMinutes);

            // Enforce a wall-clock timeout on the whole extraction loop.
            // Without this, a hung SQL query or slow extractor holds the SemaphoreSlim slot indefinitely.
            using var extractionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            extractionCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));
            var extractionToken = extractionCts.Token;

            // Process each entity type in dependency order
            foreach (var entityType in orderedEntities)
            {
                if (extractionToken.IsCancellationRequested)
                {
                    var timedOut = !cancellationToken.IsCancellationRequested;
                    if (timedOut)
                    {
                        _logger.LogError(
                            "Migration job {MigrationId} extraction timed out after {Timeout}min — marking as Failed",
                            migrationId, timeoutMinutes);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Migration job {MigrationId} cancelled during processing",
                            migrationId);
                    }

                    job.Status = timedOut ? MigrationStatus.Failed : MigrationStatus.Stopped;
                    job.ErrorMessage = timedOut ? $"Extraction timed out after {timeoutMinutes} minutes" : null;
                    job.CompletedAt = DateTime.UtcNow;
                    await _repository.UpdateMigrationJobAsync(job, cancellationToken);
                    return;
                }

                _logger.LogInformation(
                    "Extracting {EntityType} for migration {MigrationId}",
                    entityType, migrationId);

                if (_options.UseParallelProcessing)
                {
                    await _extractionService.ExtractAndBatchParallelByMonthAsync(
                        migrationId,
                        jobMessage.ClientId,
                        entityType,
                        jobMessage.FilterStartDate,
                        jobMessage.FilterEndDate,
                        _options.BatchSize,
                        _options.MaxConcurrency,
                        extractionToken);
                }
                else
                {
                    await _extractionService.ExtractAndBatchAsync(
                        migrationId,
                        jobMessage.ClientId,
                        entityType,
                        jobMessage.FilterStartDate,
                        jobMessage.FilterEndDate,
                        _options.BatchSize,
                        extractionToken);
                }

                _logger.LogInformation(
                    "Completed extraction of {EntityType} for migration {MigrationId}",
                    entityType, migrationId);
            }

            // Update job status to Completed
            job.Status = MigrationStatus.Completed;
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = DateTime.UtcNow;
            await _repository.UpdateMigrationJobAsync(job, cancellationToken);

            var duration = job.CompletedAt.Value - job.CreatedAt;
            _metrics.TrackMigrationJobCompleted(migrationId, string.Join(",", jobMessage.Entities), duration, 0);

            _logger.LogInformation(
                "Migration job {MigrationId} completed successfully. Duration: {Duration}",
                migrationId,
                job.CompletedAt.Value - job.CreatedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Migration job {MigrationId} failed with error: {Error}",
                migrationId, ex.Message);

            _metrics.TrackMigrationJobFailed(migrationId, string.Join(",", jobMessage.Entities), ex.GetType().Name);

            job.Status = MigrationStatus.Failed;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = DateTime.UtcNow;
            job.UpdatedAt = DateTime.UtcNow;
            
            try
            {
                await _repository.UpdateMigrationJobAsync(job, cancellationToken);
            }
            catch (Exception updateEx)
            {
                _logger.LogError(updateEx,
                    "Failed to update migration job {MigrationId} status after failure",
                    migrationId);
            }

            throw; // Re-throw to allow consumer to handle retry logic
        }
    }
}
