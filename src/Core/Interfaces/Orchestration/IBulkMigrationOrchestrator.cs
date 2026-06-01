using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Orchestration;

/// <summary>
/// Orchestrates a phased bulk migration for a batch of clients.
///
/// Phase 1 (independent):   Person, Event, Product, Client, Article
/// Phase 2 (depends on 1):  Invoice, Order, Membership, EventRegistration
/// Phase 3 (depends on 2):  Payment
///
/// Phase 1 starts immediately on BulkInitiateAsync.
/// Phases 2 and 3 are triggered automatically by MigrationPhaseCoordinatorService
/// once the previous phase reaches terminal status.
/// </summary>
public interface IBulkMigrationOrchestrator
{
    /// <summary>
    /// Start a bulk migration for the given list of client IDs.
    /// Publishes Phase 1 jobs to Kafka immediately and returns.
    /// </summary>
    Task<BulkMigrationRun> BulkInitiateAsync(
        List<string> clientIds,
        DateTime filterStartDate,
        DateTime filterEndDate,
        CancellationToken ct = default);

    /// <summary>
    /// Called by MigrationPhaseCoordinatorService when all jobs of the
    /// current phase are complete. Advances the run to the next phase.
    /// </summary>
    Task AdvancePhaseAsync(BulkMigrationRun run, CancellationToken ct = default);

    /// <summary>Returns the current state of a bulk run, or null if not found.</summary>
    Task<BulkMigrationRun?> GetBulkRunStatusAsync(Guid bulkRunId, CancellationToken ct = default);
}
