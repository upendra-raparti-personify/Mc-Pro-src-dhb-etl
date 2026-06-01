using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Infrastructure.BackgroundServices;

/// <summary>
/// Background service that polls active BulkMigrationRuns and advances them
/// to the next phase once all jobs in the current phase reach a terminal status.
///
/// Phase ordering enforced here:
///   Phase 1 entities  (configured via BulkMigration:Phase1Entities in appsettings)
///     → Phase 2 entities  (configured via BulkMigration:Phase2Entities in appsettings)
///       → Phase 3 entities  (configured via BulkMigration:Phase3Entities in appsettings)
///         → Completed
///
/// This guarantees that dependent entities (Invoice needs Person DataHub ID, etc.)
/// are only published after their dependencies are fully loaded in DataHub,
/// eliminating live GraphQL fallback lookups during enrichment.
/// </summary>
public class MigrationPhaseCoordinatorService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IDataDogMetrics _metrics;
    private readonly BulkMigrationOptions _options;
    private readonly ILogger<MigrationPhaseCoordinatorService> _logger;

    public MigrationPhaseCoordinatorService(
        IServiceProvider services,
        IDataDogMetrics metrics,
        IOptions<BulkMigrationOptions> options,
        ILogger<MigrationPhaseCoordinatorService> logger)
    {
        _services = services;
        _metrics  = metrics;
        _options  = options.Value;
        _logger   = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "MigrationPhaseCoordinatorService started. CheckInterval={Interval} min",
            _options.PhaseCheckIntervalMinutes);

        // Give the app time to fully start and flush any in-flight startup work
        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndAdvancePhasesAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in MigrationPhaseCoordinatorService");
            }

            await Task.Delay(
                TimeSpan.FromMinutes(_options.PhaseCheckIntervalMinutes),
                stoppingToken);
        }

        _logger.LogInformation("MigrationPhaseCoordinatorService stopped");
    }

    private async Task CheckAndAdvancePhasesAsync(CancellationToken ct)
    {
        using var scope          = _services.CreateScope();
        var bulkRepo             = scope.ServiceProvider.GetRequiredService<IBulkMigrationRepository>();
        var bulkOrchestrator     = scope.ServiceProvider.GetRequiredService<IBulkMigrationOrchestrator>();

        var activeRuns = await bulkRepo.GetActiveRunsAsync(ct);
        if (activeRuns.Count == 0) return;

        _logger.LogDebug(
            "PhaseCoordinator: {Count} active bulk run(s) to check",
            activeRuns.Count);

        foreach (var run in activeRuns)
        {
            try
            {
                var allComplete = await bulkRepo.AreAllPhaseJobsCompleteAsync(
                    run.BulkRunId, run.CurrentPhase, ct);

                if (!allComplete)
                {
                    _logger.LogDebug(
                        "BulkRun {BulkRunId}: Phase {Phase} still in progress — skipping",
                        run.BulkRunId, run.CurrentPhase);
                    continue;
                }

                _logger.LogInformation(
                    "BulkRun {BulkRunId}: Phase {Phase} complete — advancing to next phase",
                    run.BulkRunId, run.CurrentPhase);

                _metrics.TrackBulkRunPhaseAdvanced(run.BulkRunId, run.CurrentPhase);
                await bulkOrchestrator.AdvancePhaseAsync(run, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "PhaseCoordinator: error processing BulkRun {BulkRunId}",
                    run.BulkRunId);
            }
        }
    }
}
