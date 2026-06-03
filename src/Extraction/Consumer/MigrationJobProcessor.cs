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

            // Phase groupings match the CLAUDE.md domain invariant:
            //   Phase 1 — no dependencies; can be extracted in parallel with each other
            //   Phase 2 — depends on Phase 1 completion
            //   Phase 3 — depends on Phase 2 completion
            // Within a single-client migration job the phases still apply even though the
            // phase coordinator handles cross-client ordering in bulk runs.
            var phase1 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "Person", "Client", "Event", "Product", "Article", "Engagement", "GLAccount" };
            var phase2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "Invoice", "Order", "Membership", "EventRegistration" };
            // Phase 3 (Payment) depends on Phase 2 — extracted last, alone.

            // Partition the requested entities into phases and preserve priority order within each phase.
            // Use first-occurrence index only — EntityPriority may contain duplicates in some configs.
            var priorityIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _options.EntityPriority.Length; i++)
            {
                priorityIndex.TryAdd(_options.EntityPriority[i], i);
            }

            List<string> GetPhase(HashSet<string> phaseSet) =>
                supportedEntities
                    .Where(e => phaseSet.Contains(e))
                    .OrderBy(e => priorityIndex.TryGetValue(e, out var i) ? i : int.MaxValue)
                    .ToList();

            var p1Entities = GetPhase(phase1);
            var p2Entities = GetPhase(phase2);
            var p3Entities = supportedEntities
                .Except(phase1, StringComparer.OrdinalIgnoreCase)
                .Except(phase2, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _logger.LogInformation(
                "Starting extraction for migration {MigrationId}: Phase1=[{P1}] Phase2=[{P2}] Phase3=[{P3}] (timeout={Timeout}min)",
                migrationId,
                string.Join(", ", p1Entities),
                string.Join(", ", p2Entities),
                string.Join(", ", p3Entities),
                timeoutMinutes);

            // Enforce a wall-clock timeout on the whole extraction loop.
            using var extractionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            extractionCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));
            var extractionToken = extractionCts.Token;

            // Run each phase. Within a phase, entities that share no dependencies are
            // extracted concurrently — the bottleneck was the sequential foreach loop.
            foreach (var phase in new[] { p1Entities, p2Entities, p3Entities })
            {
                if (phase.Count == 0) continue;

                if (extractionToken.IsCancellationRequested)
                {
                    var timedOut = !cancellationToken.IsCancellationRequested;
                    _logger.Log(timedOut ? LogLevel.Error : LogLevel.Warning,
                        "Migration job {MigrationId} {Reason} before phase with [{Entities}]",
                        migrationId, timedOut ? "timed out" : "was cancelled",
                        string.Join(", ", phase));

                    job.Status = timedOut ? MigrationStatus.Failed : MigrationStatus.Stopped;
                    job.ErrorMessage = timedOut ? $"Extraction timed out after {timeoutMinutes} minutes" : null;
                    job.CompletedAt = DateTime.UtcNow;
                    await _repository.UpdateMigrationJobAsync(job, cancellationToken);
                    return;
                }

                _logger.LogInformation(
                    "Extracting phase [{Entities}] in parallel for migration {MigrationId}",
                    string.Join(", ", phase), migrationId);

                // Run all entities in this phase concurrently. Task.WhenAll surfaces the first
                // exception; remaining tasks are abandoned (they hold no resources beyond the
                // extraction API HTTP connection which is pooled and returned on dispose).
                await Task.WhenAll(phase.Select(async entityType =>
                {
                    _logger.LogInformation("Extracting {EntityType} for migration {MigrationId}", entityType, migrationId);
                    try
                    {
                        if (_options.UseParallelProcessing)
                        {
                            await _extractionService.ExtractAndBatchParallelByMonthAsync(
                                migrationId, jobMessage.ClientId, entityType,
                                jobMessage.FilterStartDate, jobMessage.FilterEndDate,
                                _options.BatchSize, _options.MaxConcurrency, extractionToken);
                        }
                        else
                        {
                            await _extractionService.ExtractAndBatchAsync(
                                migrationId, jobMessage.ClientId, entityType,
                                jobMessage.FilterStartDate, jobMessage.FilterEndDate,
                                _options.BatchSize, extractionToken);
                        }
                        _logger.LogInformation("Completed extraction of {EntityType} for migration {MigrationId}", entityType, migrationId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed extracting {EntityType} for migration {MigrationId}", entityType, migrationId);
                        throw;
                    }
                }));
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
