using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Extraction.Orchestration;

/// <summary>
/// Implements the hybrid tiered bulk migration strategy.
///
/// Phase entity lists are driven entirely from appsettings (BulkMigration section).
/// No entity names are hardcoded here — all phases are configurable per environment.
/// Each job is one Kafka message: one client + one entity type.
/// MigrationPhaseCoordinatorService polls for phase completion and calls AdvancePhaseAsync.
/// </summary>
public class BulkMigrationOrchestrator : IBulkMigrationOrchestrator
{
    private readonly IMigrationOrchestrator _migrationOrchestrator;
    private readonly IBulkMigrationRepository _bulkRepository;
    private readonly BulkMigrationOptions _options;
    private readonly ILogger<BulkMigrationOrchestrator> _logger;

    public BulkMigrationOrchestrator(
        IMigrationOrchestrator migrationOrchestrator,
        IBulkMigrationRepository bulkRepository,
        IOptions<BulkMigrationOptions> options,
        ILogger<BulkMigrationOrchestrator> logger)
    {
        _migrationOrchestrator = migrationOrchestrator;
        _bulkRepository = bulkRepository;
        _options = options.Value;
        _logger = logger;

        if (_options.Phase1Entities.Length == 0)
            throw new InvalidOperationException("BulkMigration:Phase1Entities is not configured in appsettings.");
        if (_options.Phase2Entities.Length == 0)
            throw new InvalidOperationException("BulkMigration:Phase2Entities is not configured in appsettings.");
        if (_options.Phase3Entities.Length == 0)
            throw new InvalidOperationException("BulkMigration:Phase3Entities is not configured in appsettings.");
    }

    public async Task<BulkMigrationRun> BulkInitiateAsync(
        List<string> clientIds,
        DateTime filterStartDate,
        DateTime filterEndDate,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "BulkInitiate: {ClientCount} clients, range {Start:yyyy-MM-dd} → {End:yyyy-MM-dd}. " +
            "Phase 1 entities: [{Entities}]",
            clientIds.Count, filterStartDate, filterEndDate, string.Join(", ", _options.Phase1Entities));

        var run = new BulkMigrationRun
        {
            ClientIds        = clientIds,
            FilterStartDate  = filterStartDate,
            FilterEndDate    = filterEndDate,
            Status           = BulkRunStatus.Phase1Running,
            CurrentPhase     = 1
        };

        await _bulkRepository.CreateBulkRunAsync(run, ct);

        run.Phase1JobCount = await PublishPhaseJobsAsync(run, phase: 1, _options.Phase1Entities, ct);
        await _bulkRepository.UpdateBulkRunAsync(run, ct);

        _logger.LogInformation(
            "BulkRun {BulkRunId}: Phase 1 submitted — {Count} jobs ({Clients} clients × {Entities} entities)",
            run.BulkRunId, run.Phase1JobCount, clientIds.Count, _options.Phase1Entities.Length);

        return run;
    }

    public async Task AdvancePhaseAsync(BulkMigrationRun run, CancellationToken ct = default)
    {
        switch (run.CurrentPhase)
        {
            case 1:
                run.CurrentPhase = 2;
                run.Status       = BulkRunStatus.Phase2Running;
                await _bulkRepository.UpdateBulkRunAsync(run, ct);

                run.Phase2JobCount = await PublishPhaseJobsAsync(run, phase: 2, _options.Phase2Entities, ct);
                await _bulkRepository.UpdateBulkRunAsync(run, ct);

                _logger.LogInformation(
                    "BulkRun {BulkRunId}: Phase 2 submitted — {Count} jobs ({Entities})",
                    run.BulkRunId, run.Phase2JobCount, string.Join(", ", _options.Phase2Entities));
                break;

            case 2:
                run.CurrentPhase = 3;
                run.Status       = BulkRunStatus.Phase3Running;
                await _bulkRepository.UpdateBulkRunAsync(run, ct);

                run.Phase3JobCount = await PublishPhaseJobsAsync(run, phase: 3, _options.Phase3Entities, ct);
                await _bulkRepository.UpdateBulkRunAsync(run, ct);

                _logger.LogInformation(
                    "BulkRun {BulkRunId}: Phase 3 submitted — {Count} jobs ({Entities})",
                    run.BulkRunId, run.Phase3JobCount, string.Join(", ", _options.Phase3Entities));
                break;

            case 3:
                run.Status      = BulkRunStatus.Completed;
                run.CompletedAt = DateTime.UtcNow;
                await _bulkRepository.UpdateBulkRunAsync(run, ct);

                _logger.LogInformation(
                    "BulkRun {BulkRunId}: ALL PHASES COMPLETE. " +
                    "Phase1={P1} Phase2={P2} Phase3={P3} Total={Total} jobs",
                    run.BulkRunId, run.Phase1JobCount, run.Phase2JobCount,
                    run.Phase3JobCount,
                    run.Phase1JobCount + run.Phase2JobCount + run.Phase3JobCount);
                break;

            default:
                _logger.LogWarning(
                    "BulkRun {BulkRunId}: AdvancePhaseAsync called with unexpected phase {Phase}",
                    run.BulkRunId, run.CurrentPhase);
                break;
        }
    }

    public async Task<BulkMigrationRun?> GetBulkRunStatusAsync(Guid bulkRunId, CancellationToken ct = default)
        => await _bulkRepository.GetRunAsync(bulkRunId, ct);

    // ──────────────────────────────────────────────────────────────────────────
    // Private helpers
    // ──────────────────────────────────────────────────────────────────────────

    private async Task<int> PublishPhaseJobsAsync(
        BulkMigrationRun run,
        int phase,
        string[] entities,
        CancellationToken ct)
    {
        using var semaphore = new SemaphoreSlim(_options.PublishConcurrency);
        var publishErrors = new ConcurrentBag<(string ClientId, string Entity, Exception Ex)>();
        int published   = 0;

        const int maxRetries = 3;
        // Base retry delays. Each attempt also adds up to 50 % random jitter so that
        // concurrent jobs do not all retry simultaneously after a transient failure
        // (thundering-herd prevention). Random.Shared is thread-safe — no lock needed.
        var retryDelays = new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) };

        // Fan out: one Kafka job per (client × entity) combination
        var tasks = run.ClientIds
            .SelectMany(clientId => entities.Select(entity => (clientId, entity)))
            .Select(async pair =>
            {
                await semaphore.WaitAsync(ct);
                try
                {
                    Exception? lastEx = null;
                    Guid? createdMigrationId = null;

                    for (int attempt = 1; attempt <= maxRetries; attempt++)
                    {
                        try
                        {
                            if (attempt == 1)
                            {
                                // First attempt: create the DB record and publish to Kafka.
                                createdMigrationId = await _migrationOrchestrator.InitiateMigrationAsync(
                                    pair.clientId,
                                    [pair.entity],
                                    run.FilterStartDate,
                                    run.FilterEndDate,
                                    bulkRunId: run.BulkRunId,
                                    phase: phase,
                                    cancellationToken: ct);
                            }
                            else
                            {
                                // Retry: republish to Kafka only — no new DB record created.
                                await _migrationOrchestrator.RepublishJobAsync(createdMigrationId!.Value, ct);
                            }

                            Interlocked.Increment(ref published);
                            return; // success
                        }
                        catch (Exception ex) when (attempt < maxRetries)
                        {
                            lastEx = ex;
                            var baseDelay = retryDelays[attempt - 1];
                            var jitterMs  = Random.Shared.Next(0, (int)(baseDelay.TotalMilliseconds * 0.5));
                            var delayWithJitter = baseDelay.Add(TimeSpan.FromMilliseconds(jitterMs));
                            _logger.LogWarning(
                                "BulkRun {BulkRunId}: Phase {Phase} publish attempt {Attempt}/{Max} failed for client={Client} entity={Entity} — retrying in {Delay:F1}s",
                                run.BulkRunId, phase, attempt, maxRetries, pair.clientId, pair.entity, delayWithJitter.TotalSeconds);
                            await Task.Delay(delayWithJitter, ct);
                        }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                        }
                    }

                    publishErrors.Add((pair.clientId, pair.entity, lastEx!));
                    _logger.LogError(lastEx,
                        "BulkRun {BulkRunId}: failed to queue Phase {Phase} job after {Max} attempts — client={Client} entity={Entity}",
                        run.BulkRunId, phase, maxRetries, pair.clientId, pair.entity);
                }
                finally
                {
                    semaphore.Release();
                }
            });

        await Task.WhenAll(tasks);

        if (!publishErrors.IsEmpty)
        {
            _logger.LogWarning(
                "BulkRun {BulkRunId}: Phase {Phase} — {Failures}/{Total} publish failures",
                run.BulkRunId, phase, publishErrors.Count,
                run.ClientIds.Count * entities.Length);
        }

        return published;
    }
}
